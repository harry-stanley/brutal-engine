namespace BrutalEngine.Assets;

/// <summary>
/// How an asset loader wants to be called: on which thread, with what content, and whether its objects are loaded again
/// after the graphics device is lost (docs/design/assets.md section 4).
/// </summary>
/// <remarks>
/// <para>The asset database that will read these doesn't exist yet; they say how it will call a loader.</para>
/// <para>
/// <c>default(AssetLoaderTraits)</c> suits a loader that only decodes bytes: a worker thread, the content as bytes, and
/// nothing to load again after a device loss.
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
    /// (<see cref="AssetLoadContext.Data"/>). <see cref="AssetContentMode.Stream"/> is reserved for now:
    /// <see cref="AssetLoadContext"/> has no content source yet, so a loader that asks for it gets no content.
    /// </summary>
    public AssetContentMode Content { get; init; }

    /// <summary>
    /// Whether the loader's objects hold graphics device resources; <see langword="false"/> by default. When it's
    /// <see langword="true"/>, a lost device's objects are released with <see cref="AssetReleaseReason.DeviceLost"/> and
    /// their assets loaded again once the device is recreated, so the asset database needs a graphics device.
    /// </summary>
    public bool RecreateOnDeviceLoss { get; init; }
}
