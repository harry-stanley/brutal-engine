namespace BrutalEngine.Cook.Assets;

/// <summary>The values of <c>--compression</c>: how an entry of the pack is stored when its sidecar doesn't say.</summary>
internal enum AssetsCompression
{
    /// <summary><c>auto</c>: compressed when that saves enough. The default.</summary>
    Auto = 0,

    /// <summary><c>none</c>: stored as it is.</summary>
    None,

    /// <summary><c>deflate</c>: raw Deflate.</summary>
    Deflate,

    /// <summary><c>brotli</c>: Brotli.</summary>
    Brotli,
}
