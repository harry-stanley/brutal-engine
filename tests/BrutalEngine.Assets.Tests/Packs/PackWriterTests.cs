using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class PackWriterTests
{
    // The design note's worked example (docs/design/assets.md, section 6, "A worked example"), its whole dump.
    private const string WorkedExampleDump =
        "894245504b0d0a1a0100000000000000" +
        "05010000000000000200000001000000" +
        "14000000638c66b7f000000000000000" +
        "000000000000000000000000d7753464" +
        "11111111222243338444555555555555" +
        "424c4f4200000000f000000000000000" +
        "0c000000000000000c00000000000000" +
        "7ee876e1000000000000090000000000" +
        "aaaaaaaabbbb4ccc8dddeeeeeeeeeeee" +
        "424c4f42010000000001000000000000" +
        "05000000000000002000000000000000" +
        "9a78338d0000000001000b0009000000" +
        "11111111222243338444555555555555" +
        "68656c6c6f2e74787467726565742f62" +
        "2e62696e000000000000000000000000" +
        "48656c6c6f2c207061636b2100000000" +
        "7374c40f00";

    [Fact]
    public void WorkedExample_FixtureMatchesNoteDump()
    {
        Assert.Equal(Convert.FromHexString(WorkedExampleDump), TestPacks.WorkedExampleFixture());
    }

    [Fact]
    public void WorkedExample_WriterReproducesFixture()
    {
        byte[] written = PackWriter.Write(TestPacks.WorkedExample);

        Assert.Equal(TestPacks.WorkedExampleFixture(), written);
    }

    [Fact]
    public void Header_WorkedExampleFields_MatchesNoteBytes()
    {
        byte[] header = PackWriter.Header(new PackHeaderFields
        {
            FileLength = 261,
            EntryCount = 2,
            DependencyCount = 1,
            PathTableLength = 20,
            TocCrc32 = 0xB766_8C63,
            DataStart = 240,
        });

        Assert.Equal(Convert.FromHexString(WorkedExampleDump)[..64], header);
    }

    [Fact]
    public void Write_Typical_LaysOutSortedEntriesPaddingAndData()
    {
        byte[] pack = PackWriter.Write(TestPacks.Typical);

        // The entries in id order, then the third entry's dependency ids ascending, then the paths in entry order.
        int[] at = [64, 128, 192, 256, 272];
        string[] ids = [TestPacks.FirstId, TestPacks.SecondId, TestPacks.ThirdId, TestPacks.FirstId, TestPacks.SecondId];
        for (int i = 0; i < at.Length; i++)
        {
            Assert.Equal(PackWriter.IdBytes(ids[i]), pack[at[i]..(at[i] + 16)]);
        }

        Assert.Equal("hello.txtgreet/b.binlevels/01.map"u8.ToArray(), pack[288..TestPacks.TypicalTocEnd]);
        Assert.Equal((ulong)TestPacks.TypicalDataStart, BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(40)));

        // Each entry's data at the next multiple of 16 after the previous end, zeros between, decoding to its content.
        int end = TestPacks.TypicalTocEnd;
        for (int i = 0; i < 3; i++)
        {
            ReadOnlySpan<byte> entry = pack.AsSpan(64 + (64 * i), 64);
            PackEntry expected = Array.Find(TestPacks.Typical, e => e.Id == ids[i])!;
            int offset = (int)BinaryPrimitives.ReadUInt64LittleEndian(entry[24..]);
            byte[] stored = pack[offset..(offset + (int)BinaryPrimitives.ReadUInt64LittleEndian(entry[32..]))];
            Assert.Equal((end + 15) / 16 * 16, offset);
            Assert.All(pack[end..offset], b => Assert.Equal(0, b));
            Assert.Equal((byte)expected.Compression, entry[20]);
            Assert.Equal(BinaryPrimitives.ReadUInt32LittleEndian(entry[48..]), PackWriter.BitwiseCrc32(stored));
            Assert.Equal(expected.Content, Decode(expected.Compression, stored));
            end = offset + stored.Length;
        }

        Assert.Equal(pack.Length, end);
        Assert.Equal((ulong)end, BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(16)));
    }

    private static byte[] Decode(PackCompression compression, byte[] stored)
    {
        using Stream decoded = compression switch
        {
            PackCompression.None => new MemoryStream(stored),
            PackCompression.Deflate => new DeflateStream(new MemoryStream(stored), CompressionMode.Decompress),
            _ => new BrotliStream(new MemoryStream(stored), CompressionMode.Decompress),
        };
        using var output = new MemoryStream();
        decoded.CopyTo(output);
        return output.ToArray();
    }
}
