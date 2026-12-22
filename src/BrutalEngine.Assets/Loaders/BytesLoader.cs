using System;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Loaders;

/// <summary>
/// The engine's loader for raw bytes: it turns any <c>BLOB</c> asset into a <see cref="BytesAsset"/>
/// (docs/design/assets.md section 4).
/// </summary>
/// <remarks>It has no state, so it's thread-safe.</remarks>
public sealed class BytesLoader : IAssetLoader<BytesAsset>
{
    /// <summary><see cref="AssetKind.Bytes"/>, code <c>BLOB</c>.</summary>
    public AssetKind Kind => AssetKind.Bytes;

    /// <summary>The default traits: a worker thread, the content as bytes, nothing to load again after a device loss.</summary>
    public AssetLoaderTraits Traits => default;

    /// <summary>Copies the asset's content into a new asset. It never fails: any bytes will do, and none at all.</summary>
    /// <param name="context">The asset and its content. Nothing of it is kept.</param>
    /// <returns>The new asset. Allocates it and an array of the content's size.</returns>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="context"/> is <c>default(AssetLoadContext)</c>.
    /// </exception>
    public Result<BytesAsset> Load(in AssetLoadContext context) => new BytesAsset(context.Data.ToArray());

    /// <summary>Does nothing: the asset owns nothing to free, and its bytes stay readable.</summary>
    /// <param name="asset">Not used.</param>
    /// <param name="reason">Not used.</param>
    public void Release(BytesAsset asset, AssetReleaseReason reason)
    {
    }
}
