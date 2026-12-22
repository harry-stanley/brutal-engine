namespace BrutalEngine.Importers;

/// <summary>What an <see cref="ImportRead"/> found at its path (docs/design/asset-pipeline.md, section 2).</summary>
public enum ImportReadKind
{
    /// <summary>A file.</summary>
    File = 0,

    /// <summary>
    /// Not what was looked for: no file where one was to be read, or no directory where one was to be listed. There is
    /// nothing, or the other of the two. It is recorded because the import may give something else once it is there.
    /// </summary>
    Absent,

    /// <summary>The entries of a directory: their names and kinds.</summary>
    Listing,
}
