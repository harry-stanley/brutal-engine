namespace BrutalEngine.Cook.Archive;

/// <summary>The archive formats the <c>archive</c> verb writes.</summary>
internal enum ArchiveFormat
{
    /// <summary><c>zip</c>: Deflate at <c>CompressionLevel.SmallestSize</c>, with Unix modes in the external attributes.</summary>
    Zip,
}
