namespace BrutalEngine.Cook;

/// <summary>
/// The process exit codes of brutal-cook, one per failure class (docs/design/cook.md). Scripts and CI rely on these
/// exact values. 1 is never used, so a crash can't pass for a known failure; the asset verbs' own codes are 7 to 9, and no
/// verb of the tool gives those yet. A later verb adds codes from 10 up.
/// </summary>
internal enum CookExitCode
{
    /// <summary>Every requested output was written, or help was printed.</summary>
    Success = 0,

    /// <summary>Slang reported errors. Its diagnostics went to standard error unchanged, and no output was written.</summary>
    CompileFailed = 2,

    /// <summary>
    /// An input doesn't exist or can't be read: a shader source or manifest; the folder to archive, a file in it, or a link,
    /// which an archive can't hold; or a folder or file that an asset verb is given.
    /// </summary>
    InputNotFound = 3,

    /// <summary>
    /// The output directory couldn't be created, or an output file couldn't be written. For an asset verb: the pack, its
    /// manifest, a <c>.meta</c> file or the cache.
    /// </summary>
    OutputFailed = 4,

    /// <summary>
    /// The Slang runtime failed to load, a Slang global session or compile request couldn't be created, Slang has no
    /// <c>spirv_1_6</c> profile, or it produced no code for an entry point. For an asset verb: an internal error, or two
    /// importers that claim the same id or extension.
    /// </summary>
    ToolFailure = 5,

    /// <summary>
    /// <c>shader --check</c> found a cooked output that is missing, unreadable or differs by a byte from the file on
    /// disk. Each such file was named on standard error, and nothing was written. For an asset verb: <c>--locked</c> found a
    /// <c>.meta</c> file to create, move or change, and nothing was written.
    /// </summary>
    CheckFailed = 6,

    /// <summary>A source couldn't be cooked, or it has a warning and warnings count as errors. No pack was written.</summary>
    AssetErrors = 7,

    /// <summary>Another run is using the cache.</summary>
    CacheInUse = 8,

    /// <summary>The run was cancelled before it was done.</summary>
    Cancelled = 9,

    /// <summary>
    /// A bad command line (no verb, an unknown verb, or invalid arguments; usage went to standard error), or an invalid
    /// shader manifest (the error names the manifest and the JSON path).
    /// </summary>
    Usage = 64,
}
