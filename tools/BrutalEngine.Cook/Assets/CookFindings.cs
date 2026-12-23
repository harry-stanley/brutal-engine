using System;

namespace BrutalEngine.Cook.Assets;

/// <summary>What a run of an asset verb found. A run can find several; <see cref="CookFindingsRules.ToExitCode"/> picks its exit code.</summary>
[Flags]
internal enum CookFindings
{
    /// <summary>Nothing went wrong.</summary>
    None = 0,

    /// <summary>The folder, a source file, an importer assembly or a reference pack is missing.</summary>
    MissingInput = 1,

    /// <summary>Another run holds the cache.</summary>
    CacheInUse = 2,

    /// <summary>The tool itself failed, or two importers claim the same id or extension.</summary>
    ToolFailure = 4,

    /// <summary>The run was cancelled.</summary>
    Cancelled = 8,

    /// <summary>The pack, its manifest, a sidecar or the cache couldn't be written.</summary>
    OutputFailed = 16,

    /// <summary>An asset has an error, or a warning that counts as one.</summary>
    AssetErrors = 32,

    /// <summary><c>--locked</c> found a sidecar to create, move or change.</summary>
    LockedFindings = 64,
}
