using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Importers;

/// <summary>
/// Tells whether what an import read is still what it was, and so whether its outputs are still up to date
/// (docs/design/asset-pipeline.md, section 2).
/// </summary>
/// <remarks>Stateless and thread-safe.</remarks>
public static class ImportReads
{
    // The most bytes that are asked for at once, and all that is ever held of a file.
    private const int StepBytes = 64 * 1024;

    /// <summary>Tells whether reading a path again would give what an import recorded.</summary>
    /// <param name="files">Where to look. The path's scheme has to be mounted as it was for the import.</param>
    /// <param name="read">What the import recorded.</param>
    /// <returns>
    /// <para>
    /// Whether it still holds; or the failure to find out: the file system's own, or <see cref="ErrorKind.Io"/> when
    /// reading or closing a file fails. That there is no such file or directory any more isn't a failure but
    /// <see langword="false"/>.
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <see cref="ImportReadKind.File"/>: the file has the recorded length, which is looked at first, and the recorded hash.
    /// </description></item>
    /// <item><description>
    /// A file recorded without a hash was too long for the import. It holds while the file would be refused in the same
    /// way. A stream that claims a length has to claim the recorded one. For a stream that claims none, the record is only
    /// the least the file has, so the file has to be that long or longer. Which bytes it has doesn't matter.
    /// </description></item>
    /// <item><description>
    /// <see cref="ImportReadKind.Absent"/>: there is nothing at the path, neither a file nor a directory. So a path where
    /// the import found the wrong one of the two never matches, and that import runs again.
    /// </description></item>
    /// <item><description>
    /// <see cref="ImportReadKind.Listing"/>: the directory has as many entries as recorded, with the same names and kinds.
    /// What its files hold doesn't matter.
    /// </description></item>
    /// </list>
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="files"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="read"/> isn't something an import records: its path is <c>default(VfsPath)</c>, its kind is
    /// undefined, or its hash is neither empty nor 32 bytes long.
    /// </exception>
    /// <remarks>
    /// <para>
    /// No limit applies: a file of any length is read in steps of 64 KiB and never held. A file whose stream claims
    /// another length than the recorded one isn't read at all, even if the claim is wrong.
    /// </para>
    /// <para>
    /// An exception that the file system or a stream throws reaches the caller, except an <see cref="IOException"/> or an
    /// <see cref="UnauthorizedAccessException"/> of a stream, which is a failure. A stream that was opened is closed.
    /// </para>
    /// <para>Allocates a buffer of 64 KiB for a file that it reads, a copy of the entries for a listing, and a hash.</para>
    /// </remarks>
    public static Result<bool> Matches(VirtualFileSystem files, ImportRead read)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (read.Path.IsDefault)
        {
            throw new ArgumentException("The read's path is default(VfsPath), which is not a path.", nameof(read));
        }

        if (read.Sha256.Length is not (0 or SHA256.HashSizeInBytes))
        {
            throw new ArgumentException($"The read's hash has {read.Sha256.Length} bytes; a SHA-256 has {SHA256.HashSizeInBytes}.", nameof(read));
        }

        return read.Kind switch
        {
            ImportReadKind.File => FileMatches(files, read),
            ImportReadKind.Absent => AbsentMatches(files, read),
            ImportReadKind.Listing => ListingMatches(files, read),
            _ => throw new ArgumentException($"The read's kind is {(int)read.Kind}, which is not an ImportReadKind.", nameof(read)),
        };
    }

    private static Result<bool> FileMatches(VirtualFileSystem files, ImportRead read)
    {
        Result<Stream> opened = files.OpenRead(read.Path);
        if (!opened.TryGetValue(out Stream? stream))
        {
            return IfNotFound(false, opened.Error);
        }

        try
        {
            using (stream)
            {
                long claimed = ImportContext.ClaimedLength(stream);
                return claimed >= 0 && (claimed != read.Length || read.Sha256.IsEmpty)
                    ? claimed == read.Length
                    : ContentMatches(stream, read);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new EngineError(ErrorKind.Io, $"'{read.Path}' can't be read: {exception.Message}", exception.HResult);
        }
    }

    /// <summary>Compares the bytes a stream gives with a record: with its length and hash, or with its least length.</summary>
    private static bool ContentMatches(Stream stream, ImportRead read)
    {
        using IncrementalHash? hash = read.Sha256.IsEmpty ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[StepBytes];
        long length = 0;

        // Without a hash, the recorded length is enough. With one, the end has to come right after it.
        while (hash is null ? length < read.Length : length <= read.Length)
        {
            int count = stream.Read(buffer, 0, buffer.Length);
            if (count == 0)
            {
                break;
            }

            hash?.AppendData(buffer, 0, count);
            length += count;
        }

        return hash is null
            ? length >= read.Length
            : length == read.Length && read.Sha256.Span.SequenceEqual(hash.GetHashAndReset());
    }

    private static Result<bool> AbsentMatches(VirtualFileSystem files, ImportRead read)
    {
        Result<VfsEntryKind> found = files.GetEntryKind(read.Path);
        return found.TryGetValue(out VfsEntryKind kind) ? kind == VfsEntryKind.None : IfNotFound(true, found.Error);
    }

    private static Result<bool> ListingMatches(VirtualFileSystem files, ImportRead read)
    {
        Result<IReadOnlyList<VfsEntry>> listed = files.List(read.Path);
        return listed.TryGetValue(out IReadOnlyList<VfsEntry>? entries)
            ? entries.Count == read.Length && read.Sha256.Span.SequenceEqual(DirectoryListing.Hash(DirectoryListing.Sort(entries)))
            : IfNotFound(false, listed.Error);
    }

    /// <summary>Gives the answer when nothing is there, which a file system reports as a failure, or any other failure.</summary>
    private static Result<bool> IfNotFound(bool answer, EngineError error) => error.Kind == ErrorKind.NotFound ? answer : error;
}
