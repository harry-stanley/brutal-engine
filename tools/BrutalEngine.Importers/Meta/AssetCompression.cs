namespace BrutalEngine.Importers.Meta;

/// <summary>
/// How a source's cooked assets are compressed in a pack: the <c>compression</c> property of its <c>.meta</c> sidecar
/// (docs/design/asset-pipeline.md, section 1).
/// </summary>
public enum AssetCompression
{
    /// <summary>The cook command's own <c>--compression</c> mode applies. The default, which a canonical sidecar leaves out.</summary>
    Auto = 0,

    /// <summary>Stored uncompressed (<c>none</c>).</summary>
    None = 1,

    /// <summary>Raw Deflate (<c>deflate</c>).</summary>
    Deflate = 2,

    /// <summary>Brotli (<c>brotli</c>).</summary>
    Brotli = 3,
}
