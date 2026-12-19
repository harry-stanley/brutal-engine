using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace BrutalEngine.Cook.Archive;

/// <summary>Writes the entries as a gzip-compressed ustar archive.</summary>
internal static class ArchiveTarWriter
{
    private const int NameLength = 100;
    private const int PrefixLength = 155;

    /// <summary>
    /// Whether ustar can hold a name: in its 100-byte name field, or split at a <c>/</c> into its 155-byte prefix and
    /// the name, the split <see cref="TarWriter"/> makes (at the last <c>/</c> within the first 156 bytes). Lengths are
    /// UTF-8 bytes.
    /// </summary>
    /// <param name="name">The entry name.</param>
    /// <returns>True when the name fits.</returns>
    public static bool Fits(string name)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(name);
        int slash = bytes.AsSpan(0, Math.Min(bytes.Length, PrefixLength + 1)).LastIndexOf((byte)'/');
        return bytes.Length <= NameLength || (slash >= 0 && bytes.Length - slash - 1 <= NameLength);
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
