using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace BrutalEngine.Cook.Archive;

/// <summary>Zip output for the <c>archive</c> verb.</summary>
internal static class ArchiveZipWriter
{
    private const int EndRecordLength = 22;
    private const int Zip64LocatorLength = 20;
    private const int CentralHeaderLength = 46;
    private const uint CentralHeaderSignature = 0x02014B50;
    private const byte UnixPlatform = 3;

    /// <summary>
    /// Sets the platform byte of every central directory header's "version made by" to Unix. <see cref="ZipArchive"/>
    /// writes the host's platform there, and on Windows unzip then ignores the Unix mode in the external attributes.
    /// </summary>
    /// <param name="zip">A finished zip with no archive comment, as <see cref="ZipArchive"/> writes it; left open.</param>
    /// <exception cref="InvalidDataException">A central directory header isn't where the end record says.</exception>
    internal static void SetUnixVersionMadeBy(Stream zip)
    {
        Span<byte> buffer = stackalloc byte[CentralHeaderLength];
        Span<byte> end = buffer[..EndRecordLength];
        zip.Position = zip.Length - EndRecordLength;
        zip.ReadExactly(end);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
        if (count == ushort.MaxValue || offset == uint.MaxValue)
        {
            // Zip64: the locator before the end record points at the Zip64 end record, which holds the real values.
            zip.Position = zip.Length - EndRecordLength - Zip64LocatorLength + 8;
            zip.ReadExactly(buffer[..8]);
            zip.Position = BinaryPrimitives.ReadInt64LittleEndian(buffer) + 32;
            zip.ReadExactly(buffer[..24]);
            count = BinaryPrimitives.ReadInt64LittleEndian(buffer);
            offset = BinaryPrimitives.ReadInt64LittleEndian(buffer[16..]);
        }

        for (long i = 0; i < count; i++)
        {
            zip.Position = offset;
            zip.ReadExactly(buffer);
            if (BinaryPrimitives.ReadUInt32LittleEndian(buffer) != CentralHeaderSignature)
            {
                throw new InvalidDataException($"No central directory header at offset {offset}.");
            }

            zip.Position = offset + 5;
            zip.WriteByte(UnixPlatform);
            offset += CentralHeaderLength + BinaryPrimitives.ReadUInt16LittleEndian(buffer[28..])
                + BinaryPrimitives.ReadUInt16LittleEndian(buffer[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(buffer[32..]);
        }
    }
}
