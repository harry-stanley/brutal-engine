namespace BrutalEngine.Assets;

/// <summary>
/// How an asset loader wants to be called: on which thread, with what content, and whether its objects are loaded again
/// after the graphics device is lost (docs/design/assets.md section 4).
/// </summary>
/// <remarks>
/// <para>
/// The asset database reads and checks these when a loader is registered (<see cref="AssetDatabase.RegisterLoader"/>). It
/// has no worker threads yet: <see cref="AssetDatabase.LoadNow"/> calls every loader on the owner thread, and fails for an
/// asset whose loader takes its content as a stream.
/// </para>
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
    /// (<see cref="AssetLoadContext.Data"/>). With <see cref="AssetContentMode.Stream"/> it gets a source to open streams
    /// from instead (<see cref="AssetLoadContext.Content"/>).
    /// </summary>
    public AssetContentMode Content { get; init; }

    /// <summary>
    /// Whether the loader's objects hold graphics device resources; <see langword="false"/> by default. When it's
    /// <see langword="true"/>, a lost device's objects are released with <see cref="AssetReleaseReason.DeviceLost"/> and
    /// their assets loaded again once the device is recreated, so the asset database needs a graphics device.
    /// </summary>
    public bool RecreateOnDeviceLoss { get; init; }
}
