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
    /// <summary>Reads and checks an entry's content, and turns it into an object.</summary>
    /// <param name="pack">The pack that has the asset.</param>
    /// <param name="index">
    /// The asset's entry in <paramref name="pack"/>. It has no dependencies: the context lists none.
    /// </param>
    /// <param name="loader">The loader of the entry's kind, one that takes its content as bytes.</param>
    /// <param name="log">Gets one <see cref="LogLevel.Error"/> line, with the stack, when the loader throws.</param>
    /// <param name="cancellationToken">Passed on to the loader. Nothing else looks at it.</param>
    /// <returns>
    /// The object, never <see langword="null"/>, which the caller releases through <paramref name="loader"/>. Or the
    /// error of the pack or the loader, as it was given; <see cref="ErrorKind.Unavailable"/> when the pack is disposed;
    /// <see cref="ErrorKind.Unspecified"/> when the loader threw, or returned <see langword="null"/> as its object.
    /// </returns>
    /// <remarks>
    /// Allocates a buffer of the content's size for the call. An exception of the pack's own stream that
    /// <see cref="AssetPack.ReadContent"/> doesn't turn into an error reaches the caller.
    /// </remarks>
    internal static Result<object> Load(
        AssetPack pack, int index, LoaderSlot loader, LogCategory log, CancellationToken cancellationToken)
    {
        AssetPackEntry entry = pack.GetEntry(index);

        // Opening the pack checked that Length is at most Array.MaxLength.
        byte[] data = GC.AllocateUninitializedArray<byte>((int)entry.Length);
        try
        {
            if (pack.ReadContent(index, data).TryGetError(out EngineError unread))
            {
                return unread;
            }
        }
        catch (ObjectDisposedException)
        {
            return new EngineError(
                ErrorKind.Unavailable,
                $"asset {entry.Id}: its content can't be read, because its pack {pack.Name}, or the pack's stream, is disposed");
        }

        AssetLoadContext context = new(
            entry.Id, entry.Kind, entry.Path ?? entry.Id.ToString(), data, null, [], new NoDependencies(), cancellationToken);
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
            log.Error($"Asset {entry.Id} failed to load, because its loader {loader.LoaderType} threw: {exception}");
            return new EngineError(
                ErrorKind.Unspecified, $"asset {entry.Id}: its loader {loader.LoaderType} threw: {exception.Message}");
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
