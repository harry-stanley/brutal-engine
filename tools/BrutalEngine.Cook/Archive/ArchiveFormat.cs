namespace BrutalEngine.Cook.Archive;

/// <summary>The archive formats the <c>archive</c> verb writes.</summary>
internal enum ArchiveFormat
{
    /// <summary><c>zip</c>: Deflate at <c>CompressionLevel.SmallestSize</c>, with Unix modes in the external attributes.</summary>
    Zip,

    /// <summary><c>tar.gz</c>: a ustar archive, gzip-compressed with no file name and a header time of 0.</summary>
    TarGz,
}
