using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using ReaderCompression = BrutalEngine.Assets.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackEntryTests
{
    private const string PackName = "game.bepack";

    // Array.MaxLength, written out from the design note (section 6, "What the reader checks, in order").
    private const ulong LengthLimit = 2_147_483_591;

    // Field offsets within an entry (section 6, the entry table).
    private const int KindOffset = 16;
    private const int CompressionOffset = 20;
    private const int StoredLengthOffset = 32;
    private const int LengthOffset = 40;

    private const string KindCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    private const int AllocationIterations = 1_000;

    // Each edge of the three character ranges ('0'-'9', 'A'-'Z', 'a'-'z'), and the byte just outside it.
    private const string KindEdges = "09AZaz";
    private static readonly byte[] _outsideKindRanges = [(byte)'/', (byte)':', (byte)'@', (byte)'[', (byte)'`', (byte)'{'];

    // Bytes no 7-bit or masked reading may accept: NUL, 'A' with the high bit set, and 0xFF.
    private static readonly byte[] _otherBadKindBytes = [0x00, 0xC1, 0xFF];

    // Two checks failing in one pack: the one reported comes first in the documented order.
    private static readonly Dictionary<string, (Func<byte[]> Pack, string Message)> _firstFailures = new()
    {
        ["TocCrcBeforeEntries"] = (
            () => WithTocCrcFlipped(Patched(1, KindOffset, "BL@B"u8.ToArray())),
            TocCrcFlippedMessage(Patched(1, KindOffset, "BL@B"u8.ToArray()))),
        ["PaddingBeforeEntries"] = (
            () => WithPadding(Patched(1, KindOffset, "BL@B"u8.ToArray())),
            "game.bepack: padding byte 321 is 0x01, expected 0"),
        ["AllZeroBeforeAscending"] = (
            () => Patched(1, 0, new byte[16]),
            "game.bepack: entry 1 Id is all zero"),
        ["IdBeforeKind"] = (
            () => PackWriter.WithEntryBytes(Patched(1, 0, PackWriter.IdBytes(TestPacks.FirstId)), 1, KindOffset, "BL@B"u8),
            Text($"game.bepack: entry 1 Id {TestPacks.FirstId}, expected above entry 0's Id {TestPacks.FirstId}")),
        ["KindBeforeCompression"] = (
            () => PackWriter.WithEntryBytes(Patched(1, KindOffset, "BL@B"u8.ToArray()), 1, CompressionOffset, [3]),
            "game.bepack: entry 1 Kind bytes 0x42 0x4c 0x40 0x42, expected four ASCII letters or digits"),
        ["CompressionBeforeReserved"] = (
            () => Patched(1, CompressionOffset, 3, 1),
            "game.bepack: entry 1 Compression 3, expected 0, 1 or 2"),
        ["ReservedBeforeLength"] = (
            () => PackWriter.WithEntryBytes(Patched(1, 23, 1), 1, LengthOffset, Le64(LengthLimit + 1)),
            "game.bepack: entry 1 reserved byte 23 is 0x01, expected 0"),
        ["LengthBeforeStoredLength"] = (
            () => PackWriter.WithEntryBytes(Patched(1, LengthOffset, Le64(LengthLimit + 1)), 1, StoredLengthOffset, Le64(ulong.MaxValue)),
            "game.bepack: entry 1 Length 2147483592 is above the limit 2147483591"),
        ["EarlierEntryFirst"] = (
            () => PackWriter.WithEntryBytes(Patched(1, StoredLengthOffset, Le64(ulong.MaxValue)), 2, KindOffset, "T@XT"u8),
            "game.bepack: entry 1 StoredLength 18446744073709551615 is above the limit 2147483591"),
    };

    public static TheoryData<int, byte> KindBytesOutsideRange
    {
        get
        {
            TheoryData<int, byte> rows = [];
            foreach (int position in Enumerable.Range(0, 4))
            {
                foreach (byte value in _outsideKindRanges.Concat(_otherBadKindBytes))
                {
                    rows.Add(position, value);
                }
            }

            return rows;
        }
    }

    public static TheoryData<string> FirstFailures => [.. _firstFailures.Keys];

    [Theory]
    [InlineData(1, TestPacks.FirstId, TestPacks.FirstId)] // Equal, second entry.
    [InlineData(1, "00000000-0000-0000-0000-000000000001", TestPacks.FirstId)] // Lower, second entry.
    [InlineData(1, "11111111-2222-4333-8444-555555555554", TestPacks.FirstId)] // Lower in the last byte only.
    [InlineData(1, "11111110-2222-4333-8444-555555555555", TestPacks.FirstId)] // Lower in the first half only.
    [InlineData(2, TestPacks.SecondId, TestPacks.SecondId)] // Equal, last entry.
    [InlineData(2, TestPacks.FirstId, TestPacks.SecondId)] // Lower, last entry.
    public void Open_IdsNotAscending_InvalidData(int entry, string id, string previous)
    {
        byte[] pack = Patched(entry, 0, PackWriter.IdBytes(id));

        AssertFailure(Open(pack), Text($"game.bepack: entry {entry} Id {id}, expected above entry {entry - 1}'s Id {previous}"));
    }

    [Theory]
    [InlineData("11111111-2222-4333-8444-555555555554", "11111111-2222-4333-8444-555555555555")] // Last byte.
    [InlineData("11111111-2222-4333-8444-555555555555", "11111112-0000-0000-0000-000000000000")] // First half.
    public void Open_IdsAscendingByOneDifference_Open(string first, string second)
    {
        using AssetPack pack = Open(PackWriter.Write([new(second, "BLOB", []), new(first, "BLOB", [])])).Value;

        Assert.Equal(AssetId.Parse(first), pack.GetEntry(0).Id);
        Assert.Equal(AssetId.Parse(second), pack.GetEntry(1).Id);
    }

    [Theory]
    [InlineData(0)] // The writer sorts the all-zero id first.
    [InlineData(1)] // Lower than entry 0 too: the all-zero check comes first.
    public void Open_AllZeroId_InvalidData(int entry)
    {
        byte[] pack = Patched(entry, 0, new byte[16]);

        AssertFailure(Open(pack), Text($"game.bepack: entry {entry} Id is all zero"));
    }

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000001")] // Only the lowest bit set.
    [InlineData("00000000-0000-0001-0000-000000000000")] // Only the first half's lowest bit set.
    [InlineData("80000000-0000-0000-0000-000000000000")] // Only the highest bit set.
    public void Open_OneBitId_Opens(string id)
    {
        using AssetPack pack = Open(PackWriter.Write([new(id, "BLOB", [])])).Value;

        Assert.Equal(AssetId.Parse(id), pack.GetEntry(0).Id);
    }

    [Theory]
    [MemberData(nameof(KindBytesOutsideRange))]
    public void Open_KindByteOutsideRange_InvalidData(int position, byte value)
    {
        byte[] kind = "BLOB"u8.ToArray();
        kind[position] = value;
        byte[] pack = Patched(1, KindOffset, kind);

        AssertFailure(
            Open(pack),
            Text($"game.bepack: entry 1 Kind bytes 0x{kind[0]:x2} 0x{kind[1]:x2} 0x{kind[2]:x2} 0x{kind[3]:x2}, expected four ASCII letters or digits"));
    }

    [Fact]
    public void Open_KindRangeEdges_Open()
    {
        // Six entries whose kinds rotate through the six range edges, so every position holds every edge once.
        string[] kinds = [.. Enumerable.Range(0, 6).Select(e => string.Concat(Enumerable.Range(0, 4).Select(p => KindEdges[(e + p) % 6])))];
        PackEntry[] entries = [.. kinds.Select((kind, e) => new PackEntry(Text($"00000000-0000-0000-0000-00000000000{e + 1}"), kind, []))];

        using AssetPack pack = Open(PackWriter.Write(entries)).Value;

        Assert.Equal(kinds, Enumerable.Range(0, pack.EntryCount).Select(e => pack.GetEntry(e).Kind.ToString()));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(128)]
    [InlineData(255)]
    public void Open_CompressionUndefined_InvalidData(byte compression)
    {
        byte[] pack = Patched(1, CompressionOffset, compression);

        AssertFailure(Open(pack), Text($"game.bepack: entry 1 Compression {compression}, expected 0, 1 or 2"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Open_CompressionDefined_Opens(byte compression)
    {
        // Entry 0 stores 12 bytes uncompressed, so its lengths pass the length rules of every code, and opening doesn't
        // read the data.
        using AssetPack pack = Open(Patched(0, CompressionOffset, compression)).Value;

        Assert.Equal((ReaderCompression)compression, pack.GetEntry(0).Compression);
    }

    [Theory]
    [InlineData(21, 0x01)]
    [InlineData(22, 0x80)]
    [InlineData(23, 0xFF)]
    public void Open_ReservedByteNonZero_InvalidData(int offset, byte value)
    {
        byte[] pack = Patched(1, offset, value);

        AssertFailure(Open(pack), Text($"game.bepack: entry 1 reserved byte {offset} is 0x{value:x2}, expected 0"));
    }

    [Theory]
    [InlineData("Length", LengthLimit, true)]
    [InlineData("Length", LengthLimit + 1, false)]
    [InlineData("Length", 2_147_483_647ul, false)] // int.MaxValue.
    [InlineData("Length", 0x1_0000_0000ul, false)] // 0 in its low 32 bits.
    [InlineData("Length", 0x8000_0000_0000_0000ul, false)] // Negative as a long.
    [InlineData("Length", ulong.MaxValue, false)]
    [InlineData("StoredLength", LengthLimit, true)]
    [InlineData("StoredLength", LengthLimit + 1, false)]
    [InlineData("StoredLength", 2_147_483_647ul, false)]
    [InlineData("StoredLength", 0x1_0000_0000ul, false)]
    [InlineData("StoredLength", 0x8000_0000_0000_0000ul, false)]
    [InlineData("StoredLength", ulong.MaxValue, false)]
    public void Open_LengthLimits(string field, ulong value, bool passes)
    {
        byte[] pack = Patched(1, field == "Length" ? LengthOffset : StoredLengthOffset, Le64(value));

        Result<AssetPack> result = Open(pack);

        if (passes && field == "Length")
        {
            // Entry 1 is Deflate, so its Length isn't bounded by the file.
            using AssetPack opened = result.Value;
            Assert.Equal((long)value, opened.GetEntry(1).Length);
        }
        else if (passes)
        {
            // A StoredLength at the limit passes the limit check, then fails the data range: entry 1's data starts at
            // 352 and no test file holds 2 GiB.
            AssertFailure(
                result,
                Text($"game.bepack: entry 1 StoredLength {value}, expected at most {pack.Length - 352} (FileLength {pack.Length} - DataOffset 352)"));
        }
        else
        {
            AssertFailure(result, Text($"game.bepack: entry 1 {field} {value} is above the limit 2147483591"));
        }
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Open_TwoEntryChecksFail_ReportsTheFirst(string failure)
    {
        AssertFailure(Open(_firstFailures[failure].Pack()), _firstFailures[failure].Message);
    }

    [Fact]
    public void GetEntry_WorkedExample_Fields()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture()).Value;

        Assert.Equal(
            new AssetPackEntry
            {
                Id = AssetId.Parse(TestPacks.FirstId),
                Kind = AssetKind.Bytes,
                Compression = ReaderCompression.None,
                Length = 12,
                StoredLength = 12,
                Path = "hello.txt",
            },
            pack.GetEntry(0));
        Assert.Equal(
            new AssetPackEntry
            {
                Id = AssetId.Parse(TestPacks.SecondId),
                Kind = AssetKind.Bytes,
                Compression = ReaderCompression.Deflate,
                Length = 32,
                StoredLength = 5,
                Path = "greet/b.bin",
            },
            pack.GetEntry(1));
    }

    [Fact]
    public void GetEntry_TypicalPack_EveryCompression()
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        Assert.Equal(
            [ReaderCompression.None, ReaderCompression.Deflate, ReaderCompression.Brotli],
            Enumerable.Range(0, 3).Select(e => pack.GetEntry(e).Compression));
        Assert.Equal(AssetKind.FromCode("TEXT"), pack.GetEntry(2).Kind);
    }

    [Fact]
    public void GetEntry_RandomPacks_MatchWriter()
    {
        Gen<string> kind = Gen.Int[0, KindCharacters.Length - 1].Array[4].Select(i => string.Concat(i.Select(c => KindCharacters[c])));
        Gen<PackEntry> entry =
            from id in Gen.Guid
            from k in kind
            from bytes in Gen.Byte.Array[0, 300]
            from compression in Gen.Int[0, 2]
            select new PackEntry(id.ToString(), k, bytes)
            {
                // Compressed entries can't be empty (section 6, Length).
                Compression = bytes.Length == 0 ? PackCompression.None : (PackCompression)compression,
            };

        entry.Array[0, 8].Sample(entries =>
        {
            using AssetPack pack = Open(PackWriter.Write(entries)).Value;

            PackEntry[] sorted = [.. entries.OrderBy(e => AssetId.Parse(e.Id))];
            Assert.Equal(sorted.Length, pack.EntryCount);
            for (int i = 0; i < sorted.Length; i++)
            {
                PackEntry e = sorted[i];
                Assert.Equal(
                    new AssetPackEntry
                    {
                        Id = AssetId.Parse(e.Id),
                        Kind = AssetKind.FromCode(e.Kind),
                        Compression = (ReaderCompression)e.Compression,
                        Length = e.Content.Length,
                        StoredLength = PackWriter.Compress(e.Content, e.Compression).Length,
                    },
                    pack.GetEntry(i));
            }
        });
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(3)] // EntryCount.
    [InlineData(4)]
    [InlineData(int.MaxValue)]
    public void GetEntry_OutOfRange_Throws(int index)
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetEntry(index));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void GetEntry_EmptyPack_Throws()
    {
        using AssetPack pack = Open(PackWriter.Write([])).Value;

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => pack.GetEntry(0));

        Assert.Equal("index", exception.ParamName);
    }

    [Fact]
    public void GetEntry_DoesNotAllocate()
    {
        using AssetPack pack = Open(PackWriter.Write(TestPacks.Typical)).Value;

        // Warm up the measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(pack);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(pack);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Reads every entry and folds each field into a checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(AssetPack pack)
    {
        long checksum = 0;
        for (int i = 0; i < pack.EntryCount; i++)
        {
            AssetPackEntry entry = pack.GetEntry(i);
            checksum += entry.Id.GetHashCode() + entry.Kind.Value + (byte)entry.Compression + entry.Length + entry.StoredLength
                + (entry.Path?.Length ?? 0);
        }

        return checksum;
    }

    // The typical pack with bytes written into one entry, its CRCs rewritten to match.
    private static byte[] Patched(int entry, int offset, params byte[] bytes) =>
        PackWriter.WithEntryBytes(PackWriter.Write(TestPacks.Typical), entry, offset, bytes);

    private static byte[] WithTocCrcFlipped(byte[] pack)
    {
        pack[36] ^= 0x01;
        PackWriter.UpdateHeaderCrc(pack);
        return pack;
    }

    // The message for a pack whose TocCrc32 had its lowest bit flipped.
    private static string TocCrcFlippedMessage(byte[] pack)
    {
        uint crc = BinaryPrimitives.ReadUInt32LittleEndian(pack.AsSpan(36));
        return Text($"game.bepack: TocCrc32 0x{crc ^ 1:x8}, expected 0x{crc:x8}");
    }

    // Padding byte 321, the typical pack's first, set to 1. The padding isn't covered by TocCrc32.
    private static byte[] WithPadding(byte[] pack)
    {
        pack[TestPacks.TypicalTocEnd] = 0x01;
        return pack;
    }

    private static byte[] Le64(ulong value)
    {
        byte[] bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    private static Result<AssetPack> Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName);

    private static void AssertFailure(Result<AssetPack> result, string message)
    {
        Assert.True(result.IsFailure, "Expected the pack to fail to open.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
