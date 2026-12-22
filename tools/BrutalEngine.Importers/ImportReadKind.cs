namespace BrutalEngine.Importers;

/// <summary>What an <see cref="ImportRead"/> found at its path (docs/design/asset-pipeline.md, section 2).</summary>
public enum ImportReadKind
{
    /// <summary>A file.</summary>
    File = 0,

    /// <summary>
    /// No file: nothing, or a directory. It is recorded because the import may give something else once a file is there.
    /// </summary>
    Absent,

    /// <summary>The entries of a directory. Reserved: an import can't list directories yet.</summary>
    Listing,
}
