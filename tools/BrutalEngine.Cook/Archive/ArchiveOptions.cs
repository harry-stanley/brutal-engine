using System.Collections.Generic;

namespace BrutalEngine.Cook.Archive;

/// <summary>A parsed <c>archive</c> command line.</summary>
/// <param name="Format">The archive format.</param>
/// <param name="Root">The top-level folder name every entry is written under.</param>
/// <param name="Output">The archive to write.</param>
/// <param name="Executables">
/// The files written with mode 0755: <c>/</c>-separated paths relative to <paramref name="Directory"/>, as given.
/// </param>
/// <param name="Mtime">The <c>--mtime</c> value in Unix seconds, or null when it wasn't given.</param>
/// <param name="Directory">The folder to archive.</param>
internal sealed record ArchiveOptions(
    ArchiveFormat Format,
    string Root,
    string Output,
    IReadOnlyList<string> Executables,
    long? Mtime,
    string Directory);
