namespace BrutalEngine.Assets.Packs;

/// <summary>
/// How an entry's bytes are stored in a pack: the entry table's one-byte <c>Compression</c> field
/// (docs/design/assets.md, section 6).
/// </summary>
public enum PackCompression : byte
{
    /// <summary>Stored as is: the stored bytes are the asset's bytes.</summary>
    None = 0,

    /// <summary>Raw Deflate (RFC 1951, no zlib or gzip wrapper), as <c>System.IO.Compression.DeflateStream</c> reads it.</summary>
    Deflate = 1,

    /// <summary>Brotli (RFC 7932), as <c>System.IO.Compression.BrotliDecoder</c> reads it.</summary>
    Brotli = 2,
}
