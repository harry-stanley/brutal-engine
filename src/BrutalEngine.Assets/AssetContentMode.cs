namespace BrutalEngine.Assets;

/// <summary>How an asset loader gets an asset's cooked content (docs/design/assets.md section 4).</summary>
public enum AssetContentMode
{
    /// <summary>
    /// All at once, as uncompressed bytes in memory that are valid only during the load call
    /// (<see cref="AssetLoadContext.Data"/>; value 0, the default).
    /// </summary>
    Bytes = 0,

    /// <summary>
    /// As a source the loader keeps and opens streams from while the asset is loaded, for content such as long audio.
    /// Nothing is read up front, and a pack must store the asset uncompressed. Reserved for now:
    /// <see cref="AssetLoadContext"/> has no member for that source yet.
    /// </summary>
    Stream = 1,
}
