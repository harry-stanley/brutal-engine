using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;

namespace BrutalEngine.Cook.Archive;

/// <summary>Writes the entries as a gzip-compressed ustar archive.</summary>
internal static class ArchiveTarWriter
{
    /// <summary>
    /// Whether <see cref="TarWriter"/> can write a name in a ustar header: at most 100 UTF-8 bytes, or split at a
    /// <c>/</c> into a prefix of at most 155 bytes and a name of at most 100. It writes such a header to
    /// <see cref="Stream.Null"/>, so the answer is <see cref="TarWriter"/>'s own choice of split, which doesn't try every
    /// <c>/</c>: on .NET 11 it can refuse a file path whose last <c>/</c> is past byte 155 even when an earlier
    /// <c>/</c> would give a valid split.
    /// </summary>
    /// <param name="name">The entry name; one that ends in <c>/</c> is checked as a directory.</param>
    /// <returns>True when the name fits.</returns>
    public static bool Fits(string name)
    {
        using var probe = new TarWriter(Stream.Null, TarEntryFormat.Ustar, leaveOpen: true);
        try
        {
            probe.WriteEntry(new UstarTarEntry(name.EndsWith('/') ? TarEntryType.Directory : TarEntryType.RegularFile, name));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Writes the archive. Every name must <see cref="Fits"/>.</summary>
    /// <param name="stream">The stream to write; left open.</param>
    /// <param name="entries">The entries in archive order.</param>
    /// <param name="root">The top-level folder name.</param>
    /// <param name="time">Every entry's time, in whole seconds.</param>
    /// <exception cref="ArchiveInputException">A file can't be read.</exception>
    /// <exception cref="IOException">The stream can't be written.</exception>
    public static void Write(Stream stream, IReadOnlyList<ArchiveEntry> entries, string root, DateTimeOffset time)
    {
        // GZipStream writes no file name and a header time of 0.
        using var gzip = new GZipStream(stream, CompressionLevel.SmallestSize, leaveOpen: true);
        using var tar = new TarWriter(gzip, TarEntryFormat.Ustar, leaveOpen: true);
        foreach (ArchiveEntry entry in entries)
        {
            using FileStream? source = entry.IsDirectory ? null : entry.OpenSource();
            var tarEntry = new UstarTarEntry(entry.IsDirectory ? TarEntryType.Directory : TarEntryType.RegularFile, entry.Name(root))
            {
                Mode = entry.Mode,
                ModificationTime = time,

                // TarWriter's defaults today; set so the builder's ids and names can never reach the archive.
                Uid = 0,
                Gid = 0,
                UserName = string.Empty,
                GroupName = string.Empty,
            };
            if (source is not null)
            {
                tarEntry.DataStream = source;
            }

            tar.WriteEntry(tarEntry);
        }
    }
}
