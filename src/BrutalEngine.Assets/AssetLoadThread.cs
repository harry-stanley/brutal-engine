namespace BrutalEngine.Assets;

/// <summary>The thread an asset loader's load call runs on (docs/design/assets.md section 4).</summary>
public enum AssetLoadThread
{
    /// <summary>
    /// A worker thread of the asset database (value 0, the default). The thread that owns the database calls the loader
    /// instead when the asset is loaded with <c>LoadNow</c>, when the database has no workers, and when the asset is
    /// loaded again while the graphics device recovers from a loss. Several threads may call the loader at once, so it
    /// must be thread-safe.
    /// </summary>
    Worker = 0,

    /// <summary>
    /// Always the thread that owns the asset database: for loaders that call the graphics device. The asset's bytes are
    /// read on a worker first only when the database has one.
    /// </summary>
    OwnerThread = 1,
}
