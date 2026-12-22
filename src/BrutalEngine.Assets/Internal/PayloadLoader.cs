using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// The part of a load that needs nothing of the asset database: it reads an entry's content and calls the loader. It has
/// no state, so any thread may call it, several at once too when the loader is thread-safe.
/// </summary>
internal static class PayloadLoader
{
    /// <summary>
    /// Turns an entry's content into an object: reads and checks it for a loader that takes bytes, or makes the source of
    /// it for one that takes a stream.
    /// </summary>
    /// <param name="pack">The pack that has the asset.</param>
    /// <param name="index">
    /// The asset's entry in <paramref name="pack"/>. It has no dependencies: the context lists none. It is uncompressed when
    /// <paramref name="loader"/> takes its content as a stream.
    /// </param>
    /// <param name="loader">The loader of the entry's kind.</param>
    /// <param name="log">Gets one <see cref="LogLevel.Error"/> line, with the stack, when the loader throws.</param>
    /// <param name="cancellationToken">Passed on to the loader. Nothing else looks at it.</param>
    /// <param name="content">
    /// The source the loader was given, which the caller ends once it has released the object; <see langword="null"/> for a
    /// loader that takes bytes. When this fails, also with an exception, the source has ended already.
    /// </param>
    /// <returns>
    /// The object, never <see langword="null"/>, which the caller releases through <paramref name="loader"/>. Or the
    /// error of the pack or the loader, as it was given; <see cref="ErrorKind.Unavailable"/> when the pack is disposed;
    /// <see cref="ErrorKind.Unspecified"/> when the loader threw, or returned <see langword="null"/> as its object.
    /// </returns>
    /// <remarks>
    /// Allocates a buffer of the content's size for the call, for a loader that takes bytes. An exception of the pack's own
    /// stream that <see cref="AssetPack.ReadContent"/> doesn't turn into an error reaches the caller.
    /// </remarks>
    internal static Result<object> Load(
        AssetPack pack,
        int index,
        LoaderSlot loader,
        LogCategory log,
        CancellationToken cancellationToken,
        out AssetContentSource? content)
    {
        AssetPackEntry entry = pack.GetEntry(index);
        content = loader.Traits.Content == AssetContentMode.Stream ? new AssetContentSource(pack, index) : null;

        // Opening the pack checked that Length is at most Array.MaxLength.
        byte[] data = content is null ? GC.AllocateUninitializedArray<byte>((int)entry.Length) : [];
        bool succeeded = false;
        try
        {
            Result<object> loaded = Read(pack, index, content is not null, data).TryGetError(out EngineError unread)
                ? unread
                : Call(entry, data, content, loader, log, cancellationToken);
            succeeded = loaded.IsSuccess;
            return loaded;
        }
        finally
        {
            if (!succeeded)
            {
                // The loader may have kept it.
                content?.Release();
            }
        }
    }

    private static Result Read(AssetPack pack, int index, bool streams, byte[] data)
    {
        try
        {
            if (!streams)
            {
                return pack.ReadContent(index, data);
            }

            // Reads nothing: this only checks that the pack isn't disposed.
            pack.ReadView(0, []);
            return Result.Success;
        }
        catch (ObjectDisposedException)
        {
            return new EngineError(
                ErrorKind.Unavailable,
                $"asset {pack.GetEntry(index).Id}: its content can't be read, because its pack {pack.Name}, or the pack's stream, is disposed");
        }
    }

    private static Result<object> Call(
        in AssetPackEntry entry,
        byte[] data,
        AssetContentSource? content,
        LoaderSlot loader,
        LogCategory log,
        CancellationToken cancellationToken)
    {
        AssetLoadContext context = new(
            entry.Id, entry.Kind, entry.Path ?? entry.Id.ToString(), data, content, [], new NoDependencies(), cancellationToken);
        try
        {
            Result<object> loaded = loader.Load(in context);
            return loaded.TryGetValue(out object? asset) && asset is null
                ? new EngineError(
                    ErrorKind.Unspecified,
                    $"asset {entry.Id}: its loader {loader.LoaderType} returned null as the loaded object")
                : loaded;
        }
#pragma warning disable CA1031 // A loader is the game's code, and its bugs fail one asset (docs/design/assets.md section 4): any exception becomes the asset's error, and is logged.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            log.Error($"Asset {entry.Id} failed to load, because its loader {loader.LoaderType} threw: {ExceptionText.Full(exception)}");
            return new EngineError(
                ErrorKind.Unspecified, $"asset {entry.Id}: its loader {loader.LoaderType} threw: {ExceptionText.Message(exception)}");
        }
    }

    // For a context that lists no dependencies, which therefore never asks.
    private sealed class NoDependencies : AssetLoadContext.IDependencyResolver
    {
        public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle)
        {
            asset = null;
            handle = default;
            return false;
        }
    }
}
