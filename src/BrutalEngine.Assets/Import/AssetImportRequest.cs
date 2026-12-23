using System.Threading;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <summary>What <see cref="IAssetImporter.Import"/> is asked for: one asset of one source.</summary>
/// <remarks>
/// An immutable record, safe to use from any thread. Setting a property checks nothing. Equality is compiler-generated:
/// <see cref="Files"/> compares by reference.
/// </remarks>
public sealed record AssetImportRequest
{
    /// <summary>Gets the asset, as <see cref="IAssetImporter.ReadMeta"/> or <see cref="IAssetImporter.CreateMeta"/> gave it.</summary>
    /// <value>Required. Each asset of a source with several is asked for on its own.</value>
    public required AssetSource Source { get; init; }

    /// <summary>Gets the path of the source's sidecar.</summary>
    /// <value>Required: the <see cref="AssetSource.SourcePath"/> of <see cref="Source"/> with <c>.meta</c> behind it.</value>
    public required VfsPath MetaPath { get; init; }

    /// <summary>Gets where the import reads the source, its sidecar and everything else.</summary>
    /// <value>Required; must not be <see langword="null"/>. It belongs to the caller.</value>
    public required VirtualFileSystem Files { get; init; }

    /// <summary>Gets the token that says that the result isn't wanted any more.</summary>
    /// <value>
    /// <see cref="CancellationToken.None"/> by default. Once it is cancelled, an import stops as soon as it can and fails
    /// with <see cref="Core.ErrorKind.Cancelled"/>. One that is nearly done may still succeed.
    /// </value>
    public CancellationToken CancellationToken { get; init; }

    /// <summary>Gives the request as text for a message: its source and its sidecar's path, without the files and the token.</summary>
    /// <returns>
    /// For example <c>AssetImportRequest { Source = AssetSource { Id = 0f8fad5b-d9cb-469f-a165-70867728950e, Kind = TXTR,
    /// SourcePath = res://hero.png }, MetaPath = res://hero.png.meta }</c>. Allocates.
    /// </returns>
    public override string ToString() => $"{nameof(AssetImportRequest)} {{ {nameof(Source)} = {Source}, {nameof(MetaPath)} = {MetaPath} }}";
}
