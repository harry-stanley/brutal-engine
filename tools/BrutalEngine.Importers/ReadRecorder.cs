using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// The files one import read, the directories it listed, and what it looked for in vain. Whoever runs the import creates
/// it and reads it afterwards. What an import reads is hashed here and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// A path can be recorded several times, and stays one record. What was found the later times has to agree with what was
/// found before, as far as both are known: the kinds, the lengths, and the hashes when both have one. If it doesn't, what
/// is at the path changed during the import: recording it fails with <see cref="ErrorKind.Unavailable"/> and changes
/// nothing. Otherwise the record keeps the most that is known.
/// </para>
/// <para>Not thread-safe: it belongs to one import, on one thread.</para>
/// </remarks>
internal sealed class ReadRecorder
{
    // With each record, the most bytes or entries there can be: the record's own length when that is exact.
    private readonly Dictionary<VfsPath, (ImportRead Read, long MaxLength)> _reads = [];

    /// <summary>Records a file that was read: its length and the SHA-256 of its bytes.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="contents">All its bytes. Not kept.</param>
    /// <returns>Success, or <see cref="ErrorKind.Unavailable"/> when the file changed.</returns>
    public Result AddFile(VfsPath path, ReadOnlySpan<byte> contents) =>
        Add(new ImportRead(path, ImportReadKind.File, contents.Length, SHA256.HashData(contents)), contents.Length);

    /// <summary>Records a file that was too long to read, without a hash.</summary>
    /// <param name="path">The file's path.</param>
    /// <param name="length">Its length, or how many bytes it has at least.</param>
    /// <param name="isExact">Whether <paramref name="length"/> is its length.</param>
    /// <returns>Success, or <see cref="ErrorKind.Unavailable"/> when the file changed.</returns>
    public Result AddTooLong(VfsPath path, long length, bool isExact) =>
        Add(new ImportRead(path, ImportReadKind.File, length, default), isExact ? length : long.MaxValue);

    /// <summary>Records a directory that was listed: how many entries it has and their hash.</summary>
    /// <param name="directory">The directory's path.</param>
    /// <param name="sorted">Its entries as <see cref="DirectoryListing.Sort"/> gives them. Not kept.</param>
    /// <returns>Success, or <see cref="ErrorKind.Unavailable"/> when the entries changed.</returns>
    public Result AddListing(VfsPath directory, ReadOnlySpan<VfsEntry> sorted) =>
        Add(new ImportRead(directory, ImportReadKind.Listing, sorted.Length, DirectoryListing.Hash(sorted)), sorted.Length);

    /// <summary>Records that what was looked for isn't at a path.</summary>
    /// <param name="path">The path.</param>
    /// <returns>Success, or <see cref="ErrorKind.Unavailable"/> when it was there before.</returns>
    public Result AddAbsent(VfsPath path) => Add(new ImportRead(path, ImportReadKind.Absent, 0, default), 0);

    /// <summary>Gives what is recorded for one path so far.</summary>
    /// <param name="path">The path.</param>
    /// <returns>Its record, or <see langword="null"/>.</returns>
    public ImportRead? Find(VfsPath path) => _reads.TryGetValue(path, out (ImportRead Read, long MaxLength) found) ? found.Read : null;

    /// <summary>Gives everything recorded so far.</summary>
    /// <returns>
    /// A new list in ordinal order of the paths' text, whatever the order of the reads. Each path is in it once.
    /// </returns>
    public IReadOnlyList<ImportRead> ToList() =>
        [.. _reads.Values.Select(r => r.Read).OrderBy(r => r.Path.ToString(), StringComparer.Ordinal)];

    private Result Add(ImportRead read, long maxLength)
    {
        if (_reads.TryGetValue(read.Path, out (ImportRead Read, long MaxLength) earlier))
        {
            if (read.Kind != earlier.Read.Kind
                || read.Length > earlier.MaxLength
                || earlier.Read.Length > maxLength
                || (!read.Sha256.IsEmpty && !earlier.Read.Sha256.IsEmpty && !read.Sha256.Span.SequenceEqual(earlier.Read.Sha256.Span)))
            {
                return new EngineError(ErrorKind.Unavailable, $"'{read.Path}' changed during the import");
            }

            maxLength = Math.Min(maxLength, earlier.MaxLength);
            if (read.Sha256.IsEmpty && read.Length <= earlier.Read.Length)
            {
                read = earlier.Read;
            }
        }

        _reads[read.Path] = (read, maxLength);
        return Result.Success;
    }
}
