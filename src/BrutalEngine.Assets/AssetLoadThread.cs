namespace BrutalEngine.Assets;

/// <summary>The thread an asset loader's load call runs on (docs/design/assets.md section 4).</summary>
public enum AssetLoadThread
{
    /// <summary>
    /// A worker thread of the asset database (value 0, the default). Several workers may call the loader at once, so it
    /// must be thread-safe.
    /// </summary>
    Worker = 0,

    /// <summary>
    /// The thread that owns the asset database, once a worker has read the asset's bytes: for loaders that call the
    /// graphics device.
    /// </summary>
    OwnerThread = 1,
}
