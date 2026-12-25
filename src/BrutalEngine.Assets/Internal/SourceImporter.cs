using System;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets.Internal;

/// <summary>What an import made of one asset, checked. It never changes.</summary>
/// <param name="Data">
/// The content, as a pack's entry would hold it uncompressed. The array may belong to the importer, so nobody writes to it.
/// </param>
/// <param name="Dependencies">What the asset depends on, each once and in ascending order.</param>
internal sealed record ImportedContent(ArraySegment<byte> Data, AssetId[] Dependencies);

/// <summary>What a load needs of an asset that comes from a source.</summary>
/// <param name="Id">The asset's id.</param>
/// <param name="Asset">Its source.</param>
/// <param name="Importer">Imports it.</param>
/// <param name="Imported">What its import made of it, or <see langword="null"/> for a load that is the import.</param>
internal sealed record SourceLoad(AssetId Id, SourceAsset Asset, SourceImporter Importer, ImportedContent? Imported);

/// <summary>Calls the importer of a database in development mode, and takes nothing it does on trust.</summary>
/// <remarks>Any thread may import, and several at once.</remarks>
/// <param name="importer">The importer.</param>
/// <param name="files">Where it reads.</param>
/// <param name="maxAssetBytes"><see cref="AssetDatabaseOptions.MaxAssetBytes"/>.</param>
/// <param name="log">Gets one error, with the stack, when the importer throws.</param>
internal sealed class SourceImporter(IAssetImporter importer, VirtualFileSystem files, long maxAssetBytes, LogCategory log)
{
    /// <summary>Imports one asset.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="source">Its source.</param>
    /// <param name="token">Says that nobody wants the result any more.</param>
    /// <returns>
    /// What came of it; or the importer's error, as it was given; <see cref="ErrorKind.Unsupported"/> when the content is
    /// longer than allowed; <see cref="ErrorKind.Unspecified"/> when the importer threw, or what it returned did when it was
    /// read, or it returned <see langword="null"/>; <see cref="ErrorKind.Cancelled"/> when it threw because the import was
    /// cancelled.
    /// </returns>
    /// <remarks>Only an exception from the log call gets out.</remarks>
    internal Result<ImportedContent> Import(AssetId id, SourceAsset source, CancellationToken token)
    {
        AssetImportRequest request = new()
        {
            Source = new AssetSource(id, source.Kind, source.Path),
            MetaPath = VfsPath.Parse($"{source.Path}.meta"),
            Files = files,
            CancellationToken = token,
        };
        string full = "returned null";
        string brief = full;
        try
        {
            Result<ImportedAsset> made = importer.Import(request, out _);
            if (!made.IsSuccess)
            {
                return made.Error;
            }

            if (made.Value?.Dependencies is not null)
            {
                ReadOnlyMemory<byte> data = made.Value.Data;
                if (data.Length > maxAssetBytes)
                {
                    return new EngineError(ErrorKind.Unsupported, string.Create(
                        CultureInfo.InvariantCulture,
                        $"asset {id}: its content is {data.Length} bytes, but AssetDatabaseOptions.MaxAssetBytes is {maxAssetBytes}"));
                }

                // Memory that isn't an array's and the list are the importer's code too, so they are read here, and once: a pool
                // can have such memory back already, which then throws.
                return new ImportedContent(
                    MemoryMarshal.TryGetArray(data, out ArraySegment<byte> bytes) ? bytes : data.ToArray(),
                    [.. made.Value.Dependencies.Distinct().Order()]);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Whichever token it names: an importer can have linked its own to this one.
            return new EngineError(ErrorKind.Cancelled, $"asset {id}: its import was cancelled");
        }
#pragma warning disable CA1031 // An importer that throws is a bug in it, and fails one asset, as a loader that throws does.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            full = $"threw: {ExceptionText.Full(exception)}";
            brief = $"threw: {ExceptionText.Message(exception)}";
        }

        log.Error($"Asset {id} failed to load, because its importer {importer.GetType()} {full}");
        return new EngineError(ErrorKind.Unspecified, $"asset {id}: its importer {importer.GetType()} {brief}");
    }
}
