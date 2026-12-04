namespace BrutalEngine.Runtime.Imaging;

/// <summary>
/// The fixed limits the PNG decoder applies to untrusted input (docs/design/runtime.md section 5, "Decoding").
/// </summary>
internal static class PngLimits
{
    /// <summary>The largest input accepted, in bytes: 64 MiB. Larger input fails as <c>Unsupported</c>.</summary>
    public const int MaxInputBytes = 64 * 1024 * 1024;

    /// <summary>The largest chunk length the PNG specification allows: 2^31 - 1 bytes.</summary>
    public const uint MaxChunkLength = int.MaxValue;

    /// <summary>The largest width and the largest height accepted, in pixels.</summary>
    public const int MaxDimension = 8192;

    /// <summary>The largest <c>width x height</c> accepted, in pixels: 64 MiB of RGBA.</summary>
    public const int MaxPixels = 16_777_216;
}
