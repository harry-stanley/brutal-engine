namespace BrutalEngine.Assets;

/// <summary>Why an asset loader is asked to release an object it loaded (docs/design/assets.md section 4).</summary>
public enum AssetReleaseReason
{
    /// <summary>The asset's last reference was released, so it's unloaded (value 0, the default).</summary>
    Unloaded = 0,

    /// <summary>
    /// A newer object took this one's place, after a hot reload or after the graphics device was recreated; or this
    /// object was out of date before it was ever used, because its source or a dependency changed, or a dependency was lost
    /// with the graphics device, while it loaded. In that case there may be no newer object yet.
    /// </summary>
    Replaced = 1,

    /// <summary>
    /// The graphics device was lost. The loader drops the object's GPU handles without calling the device, and leaves its
    /// fields readable, because a worker may still be reading them.
    /// </summary>
    DeviceLost = 2,

    /// <summary>The asset database was disposed.</summary>
    DatabaseDisposed = 3,
}
