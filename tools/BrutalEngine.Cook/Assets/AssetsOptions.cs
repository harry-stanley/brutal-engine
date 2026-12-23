using System.Collections.Generic;

namespace BrutalEngine.Cook.Assets;

/// <summary>A parsed <c>assets</c> command line. Paths are as they were given.</summary>
/// <param name="Directory">The folder with the sources.</param>
/// <param name="Output">The pack to write.</param>
/// <param name="CacheDirectory">
/// The incremental cache: by default <paramref name="Output"/> with <c>.cache</c> behind it, and null without a cache.
/// </param>
/// <param name="UseCache">Whether a cache is read and written.</param>
/// <param name="Jobs">How many imports run at once, from 1 to 64.</param>
/// <param name="Locked">Whether a sidecar that would be created, moved or changed is an error.</param>
/// <param name="Importers">The assemblies with user importers, in the order given. One can be there twice.</param>
/// <param name="ReferencePacks">The packs whose ids the assets may depend on, in the order given. One can be there twice.</param>
/// <param name="Compression">How entries are compressed whose sidecar doesn't say.</param>
/// <param name="Manifest">The manifest to write as well, or null.</param>
/// <param name="Diagnostics">How problems are printed.</param>
/// <param name="WarningsAsErrors">Whether a warning fails the run.</param>
/// <param name="Verbose">Whether infos, timings and exception stacks are printed too.</param>
internal sealed record AssetsOptions(
    string Directory,
    string Output,
    string? CacheDirectory,
    bool UseCache,
    int Jobs,
    bool Locked,
    IReadOnlyList<string> Importers,
    IReadOnlyList<string> ReferencePacks,
    AssetsCompression Compression,
    string? Manifest,
    DiagnosticsFormat Diagnostics,
    bool WarningsAsErrors,
    bool Verbose);
