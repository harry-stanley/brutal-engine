using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets;

/// <summary>
/// How an asset loader wants to be called: on which thread, with what content, and whether its objects are gone when the
/// graphics device is lost (docs/design/assets.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// The asset database reads and checks these when a loader is registered (<see cref="AssetDatabase.RegisterLoader"/>).
/// </para>
/// <para>
/// <c>default(AssetLoaderTraits)</c> suits a loader that only decodes bytes: a worker thread, the content as bytes, and
/// nothing that is gone with a lost device.
/// </para>
/// <para>This type is immutable and thread-safe. No member allocates, except <see cref="object.ToString"/>.</para>
/// </remarks>
public readonly record struct AssetLoaderTraits
{
    /// <summary>
    /// The thread the load call runs on; <see cref="AssetLoadThread.Worker"/> by default, which needs a thread-safe
    /// loader.
    /// </summary>
    public AssetLoadThread Thread { get; init; }

    /// <summary>
    /// How the loader gets the asset's content; <see cref="AssetContentMode.Bytes"/> by default
    /// (<see cref="AssetLoadContext.Data"/>). With <see cref="AssetContentMode.Stream"/> it gets a source to open streams
    /// from instead (<see cref="AssetLoadContext.Content"/>).
    /// </summary>
    public AssetContentMode Content { get; init; }

    /// <summary>
    /// Whether the loader's objects hold graphics device resources, which are gone when the device is lost;
    /// <see langword="false"/> by default. When it's <see langword="true"/>, the loader can be registered only with a
    /// database that has a graphics device (<see cref="AssetDatabaseOptions.Graphics"/>). After a loss, its objects are
    /// released with <see cref="AssetReleaseReason.DeviceLost"/>, and their assets have failed with
    /// <see cref="ErrorKind.Unavailable"/>. Nothing is loaded again by itself.
    /// </summary>
    /// <remarks>
    /// A device call that a loader makes can find the loss, and the device can be recovered inside that call, by a handler of
    /// <see cref="GraphicsDevice.DeviceLost"/>. What the loader made on the device before is gone then. So when such a call
    /// fails with <see cref="ErrorKind.Unavailable"/>, the loader returns the error, or an object that holds nothing from
    /// before that call.
    /// </remarks>
    public bool RecreateOnDeviceLoss { get; init; }
}
