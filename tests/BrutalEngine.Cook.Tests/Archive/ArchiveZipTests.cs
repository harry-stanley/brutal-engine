using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using BrutalEngine.Cook.Archive;
using Xunit;

namespace BrutalEngine.Cook.Tests.Archive;

public sealed class ArchiveZipTests : IDisposable
{
    private const string EndRecord = "end of central directory record";
    private const string Zip64Locator = "Zip64 end of central directory locator";
    private const string Zip64EndRecord = "Zip64 end of central directory record";
    private const string CentralHeader = "central directory header";

    private readonly ArchiveScratch _scratch = new();

    public void Dispose() => _scratch.Dispose();

    [Fact]
    public void ExternalAttributes_UnixVersionMadeBy()
    {
        _scratch.AddFile("bin/game");
        _scratch.AddFile("data.txt");
        string output = _scratch.Combine("out.zip");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("zip", output, "--executable", "bin/game"));

        byte[] zip = File.ReadAllBytes(output);
        List<int> headers = ArchiveReader.CentralHeaderOffsets(zip);
        Assert.Equal(4, headers.Count);
        Assert.All(headers, offset => Assert.Equal(3, zip[offset + 5]));

        // S_IFDIR|0755 with the MS-DOS directory bit, S_IFREG|0755 and S_IFREG|0644, in entry order.
        Assert.Equal(
            [0x41ED0010u, 0x41ED0010u, 0x81ED0000u, 0x81A40000u],
            headers.Select(offset => BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(offset + 38))));

        // Files are Deflate (method 8) with the maximum-compression flag that CompressionLevel.SmallestSize sets.
        foreach (int offset in headers.Skip(2))
        {
            Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 10)));
            Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 8)) & 6);
        }
    }

    [Theory]
    [InlineData(4)]
    [InlineData(65536)]
    public void SetUnixVersionMadeBy_FatPlatform_BecomesUnixOnly(int count)
    {
        byte[] zip = Zip(count, comments: false);

        // Past 65534 entries the end record's count saturates at 65535, and the Zip64 end record holds the real one.
        Assert.Equal(count > 65534, zip.AsSpan(zip.Length - 42).StartsWith("PK\u0006\u0007"u8));
        AssertEveryHeaderBecomesUnix(zip, count);
    }

    [Fact]
    public void SetUnixVersionMadeBy_ExtraFieldsAndComments_SteppedOver()
    {
        // Every header but the last is followed by another, so a walk that skipped the wrong number of bytes after a
        // name, extra field or comment would miss the next header's signature.
        byte[] zip = WithExtraFields(Zip(3, comments: true));
        List<int> headers = ArchiveReader.CentralHeaderOffsets(zip);
        Assert.All(headers, offset => Assert.Equal(8, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 30))));
        Assert.All(headers, offset => Assert.Equal(9, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 32))));
        using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
        {
            Assert.Equal(["comment 0", "comment 1", "comment 2"], archive.Entries.Select(entry => entry.Comment));
        }

        AssertEveryHeaderBecomesUnix(zip, 3);
    }

    [Theory]
    [InlineData(4, EndRecord)]
    [InlineData(4, CentralHeader)]
    [InlineData(65536, Zip64Locator)]
    [InlineData(65536, Zip64EndRecord)]
    public void SetUnixVersionMadeBy_RecordNotWhereTheZipSays_ThrowsNamingIt(int count, string record)
    {
        byte[] zip = Zip(count, comments: false);
        int offset = record switch
        {
            EndRecord => zip.Length - 22,
            Zip64Locator => zip.Length - 42,
            Zip64EndRecord => (int)BinaryPrimitives.ReadInt64LittleEndian(zip.AsSpan(zip.Length - 42 + 8)),

            // The second header: the first is patched before the walk reaches it.
            _ => ArchiveReader.CentralHeaderOffsets(zip)[1],
        };
        zip[offset] ^= 0xFF;
        using var stream = new MemoryStream();
        stream.Write(zip);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => ArchiveZipWriter.SetUnixVersionMadeBy(stream));

        Assert.Equal($"No {record} at offset {offset}.", error.Message);
    }

    [Fact]
    public void Write_HostPlatformFat_EveryHeaderBecomesUnix()
    {
        // ZipArchive writes the host's platform. This stream makes every host look like Windows (FAT, 0), so the row
        // fails on Linux too when Write skips the fix-up.
        string file = _scratch.AddFile("bin/game");
        ArchiveEntry[] entries =
        [
            new(string.Empty, null, ArchiveEntry.ExecutableMode),
            new("bin", null, ArchiveEntry.ExecutableMode),
            new("bin/game", file, ArchiveEntry.RegularMode),
        ];
        using var inner = new MemoryStream();
        using var stream = new FatPlatformStream(inner);

        ArchiveZipWriter.Write(stream, entries, "r", DateTimeOffset.FromUnixTimeSeconds(ArchiveTime.Earliest));

        byte[] zip = inner.ToArray();
        List<int> headers = ArchiveReader.CentralHeaderOffsets(zip);
        Assert.Equal(3, headers.Count);
        Assert.Equal(3, stream.HeadersMadeFat);
        Assert.All(headers, offset => Assert.Equal(3, zip[offset + 5]));
    }

    [Fact]
    public void Mtime_OddSecond_RecordsTheEvenSecondBelow()
    {
        _scratch.AddFile("game");
        string output = _scratch.Combine("out.zip");

        Assert.Equal(CookExitCode.Success, _scratch.Archive("zip", output, "--mtime", "1700000001"));

        Assert.All(
            ArchiveReader.Read(output, "zip"),
            entry => Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).UtcDateTime, entry.Time));
    }

    private static byte[] Zip(int count, bool comments)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (int i = 0; i < count; i++)
            {
                ZipArchiveEntry entry = zip.CreateEntry($"e{i}");
                if (comments)
                {
                    entry.Comment = $"comment {i}";
                }
            }
        }

        return stream.ToArray();
    }

    // Gives every central directory header an 8-byte extra field after its name: an unknown id, which readers skip.
    private static byte[] WithExtraFields(byte[] zip)
    {
        List<int> headers = ArchiveReader.CentralHeaderOffsets(zip);
        var bytes = new List<byte>(zip);
        for (int i = headers.Count - 1; i >= 0; i--)
        {
            int offset = headers[i];
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 30)));
            bytes.InsertRange(offset + 46 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(offset + 28)), [0xFE, 0xCA, 4, 0, 1, 2, 3, 4]);
            bytes[offset + 30] = 8;
        }

        // The end record's central directory size grows by the inserted bytes.
        byte[] result = [.. bytes];
        Span<byte> size = result.AsSpan(result.Length - 22 + 12, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(size, BinaryPrimitives.ReadUInt32LittleEndian(size) + (uint)(8 * headers.Count));
        return result;
    }

    // Sets each header's platform byte to 0 (FAT, as on Windows), runs the fix-up, and expects exactly those bytes at 3.
    private static void AssertEveryHeaderBecomesUnix(byte[] zip, int count)
    {
        List<int> headers = ArchiveReader.CentralHeaderOffsets(zip);
        Assert.Equal(count, headers.Count);
        byte[] expected = (byte[])zip.Clone();
        using var stream = new MemoryStream();
        stream.Write(zip);
        foreach (int offset in headers)
        {
            expected[offset + 5] = 3;
            stream.GetBuffer()[offset + 5] = 0;
        }

        ArchiveZipWriter.SetUnixVersionMadeBy(stream);

        Assert.True(expected.AsSpan().SequenceEqual(stream.ToArray()));
    }

    // Sets the platform byte ("version made by", byte 5) of every central directory header written through it to 0, as
    // ZipArchive does on Windows. HeadersMadeFat counts them, so a header written in pieces can't pass unnoticed.
    private sealed class FatPlatformStream(MemoryStream inner) : Stream
    {
        public int HeadersMadeFat { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => true;

        public override long Length => inner.Length;

        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

        public override void SetLength(long value) => inner.SetLength(value);

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            byte[] copy = buffer.ToArray();
            foreach (int header in ArchiveReader.CentralHeaderOffsets(copy))
            {
                if (header + 5 < copy.Length)
                {
                    copy[header + 5] = 0;
                    HeadersMadeFat++;
                }
            }

            inner.Write(copy);
        }
    }
}
