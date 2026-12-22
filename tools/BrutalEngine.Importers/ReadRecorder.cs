using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// The files one import read, or looked for in vain. Whoever runs the import creates it and reads it afterwards. Files
/// are hashed here and nowhere else.
/// </summary>
/// <remarks>Not thread-safe: it belongs to one import, on one thread.</remarks>
internal sealed class ReadRecorder
{
    private readonly Dictionary<VfsPath, ImportRead> _reads = [];

    /// <summary>Records a file that was read: its length and the SHA-256 of its bytes.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="contents">All its bytes. Not kept.</param>
    public void AddFile(VfsPath path, ReadOnlySpan<byte> contents) =>
        _reads[path] = new ImportRead(path, ImportReadKind.File, contents.Length, SHA256.HashData(contents));

    /// <summary>Records that there is no file at a path.</summary>
    /// <param name="path">The path.</param>
    public void AddAbsent(VfsPath path) => _reads[path] = new ImportRead(path, ImportReadKind.Absent, 0, default);

    /// <summary>Gives everything recorded so far.</summary>
    /// <returns>
    /// A new list in ordinal order of the paths' text, whatever the order of the reads. Each path is in it once, as it
    /// was found last.
    /// </returns>
    public IReadOnlyList<ImportRead> ToList() =>
        [.. _reads.Values.OrderBy(r => r.Path.ToString(), StringComparer.Ordinal)];
}
