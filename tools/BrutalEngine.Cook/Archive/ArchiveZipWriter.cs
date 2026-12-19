using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace BrutalEngine.Cook.Archive;

/// <summary>Writes the entries as a zip: Deflate at <see cref="CompressionLevel.SmallestSize"/>, Unix modes.</summary>
internal static class ArchiveZipWriter
{
    private const int EndRecordLength = 22;
    private const int Zip64LocatorLength = 20;
    private const int Zip64EndRecordLength = 56;
    private const int CentralHeaderLength = 46;
    private const uint EndRecordSignature = 0x06054B50;
    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint Zip64EndRecordSignature = 0x06064B50;
    private const uint CentralHeaderSignature = 0x02014B50;
    private const byte UnixPlatform = 3;
    private const int UnixDirectory = 0x4000;
    private const int UnixRegularFile = 0x8000;
    private const int DosDirectory = 0x10;

    /// <summary>Writes the archive.</summary>
    /// <param name="stream">A seekable, readable stream at position 0; left open.</param>
    /// <param name="entries">The entries in archive order.</param>
    /// <param name="root">The top-level folder name.</param>
    /// <param name="time">
    /// Every entry's time. A zip entry holds it as an MS-DOS time: the UTC date and time, in even seconds (rounded down).
    /// </param>
    /// <exception cref="ArchiveInputException">A file can't be read.</exception>
    /// <exception cref="IOException">The stream can't be written.</exception>
    public static void Write(Stream stream, IReadOnlyList<ArchiveEntry> entries, string root, DateTimeOffset time)
    {
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (ArchiveEntry entry in entries)
            {
                ZipArchiveEntry zipEntry = zip.CreateEntry(entry.Name(root), CompressionLevel.SmallestSize);
                zipEntry.LastWriteTime = time;
                zipEntry.ExternalAttributes = entry.IsDirectory
                    ? ((UnixDirectory | (int)entry.Mode) << 16) | DosDirectory
                    : (UnixRegularFile | (int)entry.Mode) << 16;
                if (!entry.IsDirectory)
                {
                    using FileStream source = entry.OpenSource();
                    using Stream target = zipEntry.Open();
                    source.CopyTo(target);
                }
            }
        }

        SetUnixVersionMadeBy(stream);
    }

    /// <summary>
    /// Sets the platform byte of every central directory header's "version made by" to Unix. <see cref="ZipArchive"/>
    /// writes the host's platform there, and on Windows unzip then ignores the Unix mode in the external attributes.
    /// Each header's name, extra field and comment are stepped over, so Zip64 extra fields and entry comments are kept.
    /// </summary>
    /// <param name="zip">A finished zip with no archive comment, as <see cref="ZipArchive"/> writes it; left open.</param>
    /// <exception cref="InvalidDataException">
    /// The end record (the stream's last 22 bytes), the Zip64 locator before it, the Zip64 end record it points at, or a
    /// central directory header isn't where the zip's own offsets say; the message names the record and the offset.
    /// </exception>
    internal static void SetUnixVersionMadeBy(Stream zip)
    {
        Span<byte> buffer = stackalloc byte[Zip64EndRecordLength];
        long position = zip.Length - EndRecordLength;
        Read(zip, position, buffer[..EndRecordLength], EndRecordSignature, "end of central directory record");
        long count = BinaryPrimitives.ReadUInt16LittleEndian(buffer[10..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]);
        if (count == ushort.MaxValue || offset == uint.MaxValue)
        {
            // Zip64: the locator before the end record points at the Zip64 end record, which holds the real values.
            position -= Zip64LocatorLength;
            Read(zip, position, buffer[..Zip64LocatorLength], Zip64LocatorSignature, "Zip64 end of central directory locator");
            position = BinaryPrimitives.ReadInt64LittleEndian(buffer[8..]);
            Read(zip, position, buffer, Zip64EndRecordSignature, "Zip64 end of central directory record");
            count = BinaryPrimitives.ReadInt64LittleEndian(buffer[32..]);
            offset = BinaryPrimitives.ReadInt64LittleEndian(buffer[48..]);
        }

        Span<byte> header = buffer[..CentralHeaderLength];
        for (long i = 0; i < count; i++)
        {
            Read(zip, offset, header, CentralHeaderSignature, "central directory header");
            zip.Position = offset + 5;
            zip.WriteByte(UnixPlatform);
            offset += CentralHeaderLength + BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                + BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
        }
    }

    // Reads the record at `position` into `record` and checks that it starts with `signature`.
    private static void Read(Stream zip, long position, Span<byte> record, uint signature, string what)
    {
        zip.Position = position;
        zip.ReadExactly(record);
        if (BinaryPrimitives.ReadUInt32LittleEndian(record) != signature)
        {
            throw new InvalidDataException($"No {what} at offset {position}.");
        }
    }
}
