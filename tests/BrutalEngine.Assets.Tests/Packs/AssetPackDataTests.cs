using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackDataTests
{
    private const string PackName = "game.bepack";

    // Field offsets within an entry (docs/design/assets.md, section 6, the entry table).
    private const int CompressionOffset = 20;
    private const int DataOffsetOffset = 24;
    private const int StoredLengthOffset = 32;
    private const int LengthOffset = 40;
    private const int FirstDependencyOffset = 52;

    // The data pack's layout, worked out from section 6 and asserted by Open_DataPack_Layout: the table of contents
    // ends at 64 + 3 x 64 + 5 = 261, so data starts at 272. Entry 0's 17 bytes end at 289, so entry 1 starts at 304
    // (a multiple of 8 would be 296). Entry 1's Deflate bytes end before 320, so entry 2 starts at 320 and its 7 bytes
    // end the file at 327, which isn't a multiple of 16.
    private const int DataStart = 272;
    private const int SecondOffset = 304;
    private const int ThirdOffset = 320;
    private const int FileLength = 327;

    // Two checks failing in one pack: the one reported comes first in the documented order.
    private static readonly Dictionary<string, (Func<byte[]> Pack, string Message)> _firstFailures = new()
    {
        ["LengthLimitBeforeDataOffset"] = (
            () => PackWriter.WithEntryBytes(Patched(2, LengthOffset, Le64(2_147_483_592)), 2, DataOffsetOffset, Le64(ThirdOffset + 1)),
            "game.bepack: entry 2 Length 2147483592 is above the limit 2147483591"),
        ["DataOffsetBeforeStoredLength"] = (
            () => PackWriter.WithEntryBytes(Patched(2, DataOffsetOffset, Le64(ThirdOffset + 1)), 2, StoredLengthOffset, Le64(8)),
            "game.bepack: entry 2 DataOffset 321, expected 320"),
        ["StoredLengthBeforeLengthRule"] = (
            () => Patched(2, StoredLengthOffset, Le64(8)), // Length stays 7, so StoredLength == Length fails too.
            "game.bepack: entry 2 StoredLength 8, expected at most 7 (FileLength 327 - DataOffset 320)"),
        ["LengthRuleBeforeDependencies"] = (
            () => PackWriter.WithEntryBytes(Patched(0, LengthOffset, Le64(18)), 0, FirstDependencyOffset, [1]),
            "game.bepack: entry 0 Length 18, expected 17 (StoredLength, with Compression 0)"),
        ["EarlierEntryFirst"] = (
            () => PackWriter.WithEntryBytes(Patched(0, LengthOffset, Le64(18)), 1, DataOffsetOffset, Le64(SecondOffset + 16)),
            "game.bepack: entry 0 Length 18, expected 17 (StoredLength, with Compression 0)"),
        ["EntriesBeforeDataEnd"] = (
            () => LastShort(Patched(1, LengthOffset, Le64(0))),
            "game.bepack: entry 1 Length 0, expected above 0 with Compression 1"),
    };

    public static TheoryData<string> FirstFailures => [.. _firstFailures.Keys];

    // Entry 0 uncompressed with 17 bytes, entry 1 Deflate, entry 2 uncompressed with 7 bytes; no dependencies.
    private static PackEntry[] DataEntries =>
    [
        new(TestPacks.FirstId, "BLOB", Enumerable.Range(1, 17).Select(b => (byte)b).ToArray()) { Path = "a.bin" },
        new(TestPacks.SecondId, "BLOB", Enumerable.Repeat((byte)'B', 40).ToArray()) { Compression = PackCompression.Deflate },
        new(TestPacks.ThirdId, "TEXT", "seven!!"u8.ToArray()),
    ];

    [Fact]
    public void Open_DataPack_Layout()
    {
        byte[] bytes = DataPack();

        Assert.Equal(FileLength, bytes.Length);
        Assert.Equal([DataStart, SecondOffset, ThirdOffset], Enumerable.Range(0, 3).Select(e => (int)Field(bytes, e, DataOffsetOffset)));
        Assert.InRange(SecondOffset + Field(bytes, 1, StoredLengthOffset), SecondOffset + 1ul, (ulong)ThirdOffset);
        using AssetPack pack = Open(bytes).Value;
        Assert.Equal(3, pack.EntryCount);
    }

    [Theory]
    [InlineData(0, DataStart - 1, DataStart)] // The first entry: DataStart.
    [InlineData(0, DataStart + 1, DataStart)]
    [InlineData(0, DataStart + 16, DataStart)]
    [InlineData(2, ThirdOffset - 1, ThirdOffset)] // A later entry: the previous entry's end rounded up to 16.
    [InlineData(2, ThirdOffset + 1, ThirdOffset)]
    [InlineData(2, ThirdOffset - 8, ThirdOffset)] // The end rounded up to 8 only.
    [InlineData(2, 0, ThirdOffset)]
    public void Open_DataOffsetWrong_InvalidData(int entry, ulong dataOffset, int expected)
    {
        byte[] pack = Patched(entry, DataOffsetOffset, Le64(dataOffset));

        AssertFailure(Open(pack), Text($"game.bepack: entry {entry} DataOffset {dataOffset}, expected {expected}"));
    }

    [Fact]
    public void Open_DataOffsetPastFile_InvalidData()
    {
        // Entry 1 now ends exactly at FileLength, 327, so entry 2's DataOffset must be 327 rounded up to 16: 336, which
        // is past the file.
        byte[] pack = PackWriter.WithEntryBytes(Patched(1, StoredLengthOffset, Le64(FileLength - SecondOffset)), 2, DataOffsetOffset, Le64(336));

        AssertFailure(Open(pack), "game.bepack: entry 2 DataOffset 336 is past FileLength 327");
    }

    [Theory]
    [InlineData(1, SecondOffset)] // A compressed entry that isn't the last.
    [InlineData(2, ThirdOffset)] // The last entry, uncompressed.
    public void Open_StoredLengthPastEnd_InvalidData(int entry, int dataOffset)
    {
        ulong storedLength = (ulong)(FileLength - dataOffset + 1);
        byte[] pack = Patched(entry, StoredLengthOffset, Le64(storedLength));

        AssertFailure(
            Open(pack),
            Text($"game.bepack: entry {entry} StoredLength {storedLength}, expected at most {FileLength - dataOffset} (FileLength 327 - DataOffset {dataOffset})"));
    }

    [Theory]
    [InlineData(ulong.MaxValue - SecondOffset + 1)] // DataOffset + StoredLength wraps to 0.
    [InlineData(ulong.MaxValue - SecondOffset + 10)] // Wraps to 9, inside the file.
    [InlineData(ulong.MaxValue)]
    public void Open_StoredLengthNearUlongMax_InvalidData(ulong storedLength)
    {
        // Rejected without any wrapped sum being accepted: the Array.MaxLength limit, which runs before the data range,
        // reports it.
        byte[] pack = Patched(1, StoredLengthOffset, Le64(storedLength));

        AssertFailure(Open(pack), Text($"game.bepack: entry 1 StoredLength {storedLength} is above the limit 2147483591"));
    }

    [Fact]
    public void Open_StoredLengthToEnd_Opens()
    {
        byte[] bytes = DataPack();
        Assert.Equal((ulong)FileLength, Field(bytes, 2, DataOffsetOffset) + Field(bytes, 2, StoredLengthOffset));

        using AssetPack pack = Open(bytes).Value;

        Assert.Equal(FileLength - ThirdOffset, pack.GetEntry(2).StoredLength);
    }

    [Theory]
    [InlineData(0, LengthOffset, 18ul, "entry 0 Length 18, expected 17 (StoredLength, with Compression 0)")]
    [InlineData(0, LengthOffset, 16ul, "entry 0 Length 16, expected 17 (StoredLength, with Compression 0)")]
    [InlineData(0, LengthOffset, 0ul, "entry 0 Length 0, expected 17 (StoredLength, with Compression 0)")]
    [InlineData(2, LengthOffset, 8ul, "entry 2 Length 8, expected 7 (StoredLength, with Compression 0)")]
    [InlineData(1, LengthOffset, 0ul, "entry 1 Length 0, expected above 0 with Compression 1")]
    [InlineData(1, CompressionOffset, 2ul, "entry 1 Length 0, expected above 0 with Compression 2")]
    public void Open_LengthRules_InvalidData(int entry, int offset, ulong value, string message)
    {
        // The Brotli row sets entry 1's Compression to 2 and its Length to 0.
        byte[] pack = offset == CompressionOffset
            ? PackWriter.WithEntryBytes(Patched(entry, CompressionOffset, (byte)value), entry, LengthOffset, Le64(0))
            : Patched(entry, offset, Le64(value));

        AssertFailure(Open(pack), "game.bepack: " + message);
    }

    [Theory]
    [InlineData(1)] // An empty entry between two others.
    [InlineData(2)] // The last entry empty, at DataOffset == FileLength.
    public void Open_EmptyUncompressedEntry_Opens(int emptyEntry)
    {
        // Entry 0's 16 bytes end on a multiple of 16, so an empty last entry starts exactly at the file's end.
        PackEntry[] entries =
        [
            new(TestPacks.FirstId, "BLOB", new byte[16]),
            new(TestPacks.SecondId, "BLOB", emptyEntry == 1 ? [] : [1, 2, 3]),
            new(TestPacks.ThirdId, "BLOB", emptyEntry == 2 ? [] : [4]),
        ];
        byte[] bytes = PackWriter.Write(entries);
        Assert.Equal(emptyEntry == 2 ? (ulong)bytes.Length : 272ul, Field(bytes, emptyEntry, DataOffsetOffset));

        using AssetPack pack = Open(bytes).Value;

        Assert.Equal(0, pack.GetEntry(emptyEntry).Length);
        Assert.Equal(0, pack.GetEntry(emptyEntry).StoredLength);
    }

    [Fact]
    public void Open_LastEntryShort_InvalidData()
    {
        AssertFailure(Open(LastShort(DataPack())), "game.bepack: entry 2 data ends at 326, expected FileLength 327");
    }

    [Fact]
    public void Open_LastCompressedEntryShort_InvalidData()
    {
        byte[] bytes = PackWriter.Write(TestPacks.Typical);
        ulong storedLength = Field(bytes, 2, StoredLengthOffset) - 1;
        byte[] pack = PackWriter.WithEntryBytes(bytes, 2, StoredLengthOffset, Le64(storedLength));

        AssertFailure(
            Open(pack),
            Text($"game.bepack: entry 2 data ends at {bytes.Length - 1}, expected FileLength {bytes.Length}"));
    }

    [Fact]
    public void Open_EmptyPackWithTrailingBytes_InvalidData()
    {
        byte[] pack = new byte[80];
        PackWriter.Write([], h => h with { FileLength = 80 }).CopyTo(pack, 0);

        AssertFailure(Open(pack), "game.bepack: DataStart 64 with no entries, expected FileLength 80");
    }

    [Fact]
    public void Open_EmptyPack_Opens()
    {
        using AssetPack pack = Open(PackWriter.Write([])).Value;

        Assert.Equal(0, pack.EntryCount);
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Open_TwoDataChecksFail_ReportsTheFirst(string failure)
    {
        AssertFailure(Open(_firstFailures[failure].Pack()), _firstFailures[failure].Message);
    }

    private static byte[] DataPack() => PackWriter.Write(DataEntries);

    // Entry 2 of a data pack stores 6 bytes of the 7 it had, so its data ends one byte before the file does.
    private static byte[] LastShort(byte[] pack) =>
        PackWriter.WithEntryBytes(PackWriter.WithEntryBytes(pack, 2, StoredLengthOffset, Le64(6)), 2, LengthOffset, Le64(6));

    // The data pack with bytes written into one entry, its CRCs rewritten to match.
    private static byte[] Patched(int entry, int offset, params byte[] bytes) =>
        PackWriter.WithEntryBytes(DataPack(), entry, offset, bytes);

    private static ulong Field(byte[] pack, int entry, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(PackWriter.HeaderSize + (PackWriter.EntrySize * entry) + offset));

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
