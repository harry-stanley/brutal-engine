using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using CsCheck;
using Xunit;

namespace BrutalEngine.Assets.Tests.Packs;

public sealed class AssetPackTocTests
{
    private const string PackName = "game.bepack";

    // The typical pack's table of contents ends at 321 and its data starts at 336, after 15 padding bytes.
    private const int TocEnd = TestPacks.TypicalTocEnd;
    private const int DataStart = TestPacks.TypicalDataStart;

    private const string KindCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";

    // Content lengths at and around the 16-byte data alignment, beside random ones.
    private static readonly int[] _boundaryLengths = [0, 1, 15, 16, 17, 31, 32, 33, 255, 256, 257];

    // Every table-of-contents failure Open reports: the pack and the expected message, by name.
    private static readonly Dictionary<string, (Func<byte[]> Pack, Func<string> Message)> _failures = new()
    {
        ["FileLength-1"] = (
            () => Typical(h => h with { FileLength = h.FileLength - 1 }),
            () => Text($"game.bepack: FileLength {TypicalLength - 1}, expected {TypicalLength} (the stream's length)")),
        ["FileLength+1"] = (
            () => Typical(h => h with { FileLength = h.FileLength + 1 }),
            () => Text($"game.bepack: FileLength {TypicalLength + 1}, expected {TypicalLength} (the stream's length)")),
        ["EntryCount"] = (
            () => Typical(h => h with { EntryCount = 1_048_577 }),
            () => "game.bepack: EntryCount 1048577 is above the limit 1048576"),
        ["DependencyCount"] = (
            () => Typical(h => h with { DependencyCount = 16_777_217 }),
            () => "game.bepack: DependencyCount 16777217 is above the limit 16777216"),
        ["PathTableLength"] = (
            () => Typical(h => h with { PathTableLength = 67_108_865 }),
            () => "game.bepack: PathTableLength 67108865 is above the limit 67108864"),
        ["TocEnd"] = (
            () => Typical(h => h with { PathTableLength = h.PathTableLength + (uint)(TypicalLength - TocEnd) + 1 }),
            () => Text($"game.bepack: TocEnd {TypicalLength + 1} is past FileLength {TypicalLength}")),
        ["DataStartNotRounded"] = (
            () => Typical(h => h with { DataStart = TocEnd }),
            () => "game.bepack: DataStart 321, expected 336 (TocEnd 321 rounded up to 16)"),
        ["DataStartPastFile"] = (
            () => Typical(h => h with { FileLength = TocEnd })[..TocEnd],
            () => "game.bepack: DataStart 336 is past FileLength 321"),
        ["TocCrc"] = (
            () => Typical(h => h with { TocCrc32 = h.TocCrc32 ^ 1 }),
            () => Text($"game.bepack: TocCrc32 0x{TypicalTocCrc ^ 1:x8}, expected 0x{TypicalTocCrc:x8}")),
        ["PaddingFirst"] = (
            () => WithByte(Typical(), TocEnd, 0x01),
            () => "game.bepack: padding byte 321 is 0x01, expected 0"),
        ["PaddingLast"] = (
            () => WithByte(Typical(), DataStart - 1, 0x80),
            () => "game.bepack: padding byte 335 is 0x80, expected 0"),
        ["EntryIdAllZero"] = (
            () => PackWriter.WithEntryBytes(Typical(), 0, 0, new byte[16]),
            () => "game.bepack: entry 0 Id is all zero"),
        ["EntryIdNotAscending"] = (
            () => PackWriter.WithEntryBytes(Typical(), 2, 0, PackWriter.IdBytes(TestPacks.SecondId)),
            () => Text($"game.bepack: entry 2 Id {TestPacks.SecondId}, expected above entry 1's Id {TestPacks.SecondId}")),
        ["EntryKind"] = (
            () => PackWriter.WithEntryBytes(Typical(), 1, 16, "BLO{"u8),
            () => "game.bepack: entry 1 Kind bytes 0x42 0x4c 0x4f 0x7b, expected four ASCII letters or digits"),
        ["EntryCompression"] = (
            () => PackWriter.WithEntryBytes(Typical(), 1, 20, [3]),
            () => "game.bepack: entry 1 Compression 3, expected 0, 1 or 2"),
        ["EntryReserved"] = (
            () => PackWriter.WithEntryBytes(Typical(), 1, 22, [1]),
            () => "game.bepack: entry 1 reserved byte 22 is 0x01, expected 0"),
        ["EntryLength"] = (
            () => PackWriter.WithEntryBytes(Typical(), 1, 40, [0x00, 0x00, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00]),
            () => "game.bepack: entry 1 Length 2147483648 is above the limit 2147483591"),
        ["EntryStoredLength"] = (
            () => PackWriter.WithEntryBytes(Typical(), 1, 32, [0x00, 0x00, 0x00, 0x80, 0x00, 0x00, 0x00, 0x00]),
            () => "game.bepack: entry 1 StoredLength 2147483648 is above the limit 2147483591"),
    };

    // Two failed checks in one pack: the earlier check in the documented order is the one reported.
    private static readonly Dictionary<string, (Func<byte[]> Pack, string Message)> _firstFailures = new()
    {
        ["FlagsBeforeFileLength"] = (
            () => Typical(h => h with { Flags = 1, FileLength = h.FileLength + 1 }),
            "game.bepack: Flags 0x00000001, expected 0"),
        ["FileLengthBeforeEntryCount"] = (
            () => Typical(h => h with { FileLength = 7, EntryCount = 1_048_577 }),
            Text($"game.bepack: FileLength 7, expected {TypicalLength} (the stream's length)")),
        ["EntryCountBeforeDependencyCount"] = (
            () => Typical(h => h with { EntryCount = 1_048_577, DependencyCount = 16_777_217 }),
            "game.bepack: EntryCount 1048577 is above the limit 1048576"),
        ["DependencyCountBeforePathTableLength"] = (
            () => Typical(h => h with { DependencyCount = 16_777_217, PathTableLength = 67_108_865 }),
            "game.bepack: DependencyCount 16777217 is above the limit 16777216"),
        ["TocEndBeforeDataStart"] = (
            () => Typical(h => h with { PathTableLength = 10_000, DataStart = 5 }),
            Text($"game.bepack: TocEnd 10288 is past FileLength {TypicalLength}")),
        ["DataStartNotRoundedBeforePastFile"] = (
            () => Typical(h => h with { FileLength = 330, DataStart = 352 })[..330],
            "game.bepack: DataStart 352, expected 336 (TocEnd 321 rounded up to 16)"),
        ["DataStartBeforeTocCrc"] = (
            () => Typical(h => h with { DataStart = 352, TocCrc32 = h.TocCrc32 ^ 1 }),
            "game.bepack: DataStart 352, expected 336 (TocEnd 321 rounded up to 16)"),
        ["TocCrcBeforePadding"] = (
            () => WithByte(Typical(h => h with { TocCrc32 = h.TocCrc32 ^ 1 }), TocEnd, 0x01),
            Text($"game.bepack: TocCrc32 0x{TypicalTocCrc ^ 1:x8}, expected 0x{TypicalTocCrc:x8}")),
    };

    public static TheoryData<string> Failures => [.. _failures.Keys];

    public static TheoryData<string> FirstFailures => [.. _firstFailures.Keys];

    public static TheoryData<string, uint> CountsAboveLimit => new()
    {
        { "EntryCount", 1_048_577 },
        { "EntryCount", 0x8000_0000 },
        { "EntryCount", uint.MaxValue },
        { "DependencyCount", 16_777_217 },
        { "DependencyCount", 0x8000_0000 },
        { "PathTableLength", 67_108_865 },
        { "PathTableLength", 0x8000_0000 },
    };

    private static int TypicalLength => Typical().Length;

    private static uint TypicalTocCrc => PackWriter.BitwiseCrc32(Typical().AsSpan(64, TocEnd - 64));

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void Open_FileLengthMismatch_InvalidData(int delta)
    {
        byte[] pack = Typical(h => h with { FileLength = (ulong)((long)h.FileLength + delta) });

        AssertFailure(
            Open(pack),
            Text($"game.bepack: FileLength {pack.Length + delta}, expected {pack.Length} (the stream's length)"));
    }

    [Theory]
    [InlineData("EntryCount", 67_108_993u)] // 64 + 64 x 1,048,576 + 16 x 2 + 33.
    [InlineData("DependencyCount", 268_435_745u)] // 64 + 64 x 3 + 16 x 16,777,216 + 33.
    [InlineData("PathTableLength", 67_109_152u)] // 64 + 64 x 3 + 16 x 2 + 67,108,864.
    public void Open_CountAtLimit_PassesCountCheck(string field, uint tocEnd)
    {
        // A pack this large is too big for a test: the count check passes, then the TocEnd check fails.
        byte[] pack = Typical(h => WithCount(h, field, Limit(field)));

        AssertFailure(Open(pack), Text($"game.bepack: TocEnd {tocEnd} is past FileLength {pack.Length}"));
    }

    [Theory]
    [MemberData(nameof(CountsAboveLimit))]
    public void Open_CountAboveLimit_InvalidData(string field, uint value)
    {
        byte[] pack = Typical(h => WithCount(h, field, value));

        AssertFailure(Open(pack), Text($"game.bepack: {field} {value} is above the limit {Limit(field)}"));
    }

    [Fact]
    public void Open_TocEndPastFile_FailsBeforeAllocating()
    {
        // A 64-byte stream whose header claims every count at its limit, with the DataStart those counts give:
        // TocEnd = 64 + 64 x 1,048,576 + 16 x 16,777,216 + 67,108,864 = 402,653,248, a multiple of 16.
        byte[] header = PackWriter.Header(new PackHeaderFields
        {
            EntryCount = 1_048_576,
            DependencyCount = 16_777_216,
            PathTableLength = 67_108_864,
            DataStart = 402_653_248,
        });
        const string Message = "game.bepack: TocEnd 402653248 is past FileLength 64";
        AssertFailure(AssetPack.Open(new TrackingStream(header), PackName), Message); // Warms the path up.
        var stream = new TrackingStream(header);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Result<AssetPack> result = AssetPack.Open(stream, PackName);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        AssertFailure(result, Message);
        Assert.True(allocated < 4096, Text($"Open allocated {allocated} bytes."));
    }

    [Theory]
    [InlineData(DataStart - 1)]
    [InlineData(DataStart + 1)]
    [InlineData(DataStart - 16)]
    [InlineData(DataStart + 16)]
    [InlineData(TocEnd)] // TocEnd itself, not rounded up.
    [InlineData(0)]
    public void Open_DataStartWrong_InvalidData(int dataStart)
    {
        byte[] pack = Typical(h => h with { DataStart = (ulong)dataStart });

        AssertFailure(Open(pack), Text($"game.bepack: DataStart {dataStart}, expected 336 (TocEnd 321 rounded up to 16)"));
    }

    [Theory]
    [InlineData(TocEnd)] // TocEnd equal to FileLength passes; the rounded-up DataStart doesn't.
    [InlineData(DataStart - 1)]
    public void Open_DataStartPastFile_InvalidData(int fileLength)
    {
        byte[] pack = Typical(h => h with { FileLength = (ulong)fileLength })[..fileLength];

        AssertFailure(Open(pack), Text($"game.bepack: DataStart 336 is past FileLength {fileLength}"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Open_TocEndAligned_DataStartEqual(int contentLength)
    {
        // One entry with no dependencies or path: TocEnd = 64 + 64 = 128, already a multiple of 16. With no content,
        // TocEnd, DataStart and FileLength are all 128.
        byte[] pack = PackWriter.Write([new PackEntry(TestPacks.FirstId, "BLOB", new byte[contentLength])]);
        Assert.Equal(128ul, BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(40)));
        Assert.Equal(128 + contentLength, pack.Length);

        using AssetPack opened = Open(pack).Value;

        Assert.Equal(1, opened.EntryCount);
        Assert.Equal(pack[64..128], opened.TableOfContents.ToArray());
    }

    [Fact]
    public void Open_TocCrcWrong_InvalidData()
    {
        AssertFailure(Open(_failures["TocCrc"].Pack()), _failures["TocCrc"].Message());
    }

    [Theory]
    [InlineData(64)] // The first byte the CRC covers: entry 0's id.
    [InlineData(200)]
    [InlineData(TocEnd - 1)] // The last: the path table's last byte.
    public void Open_TocByteChanged_TocCrcFails(int index)
    {
        byte[] pack = Typical();
        uint stored = PackWriter.BitwiseCrc32(pack.AsSpan(64, TocEnd - 64));
        pack[index] ^= 0x01;
        uint computed = PackWriter.BitwiseCrc32(pack.AsSpan(64, TocEnd - 64));

        AssertFailure(Open(pack), Text($"game.bepack: TocCrc32 0x{stored:x8}, expected 0x{computed:x8}"));
    }

    [Theory]
    [InlineData(321)]
    [InlineData(322)]
    [InlineData(323)]
    [InlineData(324)]
    [InlineData(325)]
    [InlineData(326)]
    [InlineData(327)]
    [InlineData(328)]
    [InlineData(329)]
    [InlineData(330)]
    [InlineData(331)]
    [InlineData(332)]
    [InlineData(333)]
    [InlineData(334)]
    [InlineData(335)]
    public void Open_PaddingByteNonZero_InvalidData(int index)
    {
        byte[] pack = WithByte(Typical(), index, 0xFF);

        AssertFailure(Open(pack), Text($"game.bepack: padding byte {index} is 0xff, expected 0"));
    }

    [Fact]
    public void Open_EmptyPack_Opens()
    {
        byte[] bytes = PackWriter.Write([]);
        Assert.Equal(64, bytes.Length);
        Assert.Equal(64ul, BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(40)));

        using AssetPack pack = Open(bytes).Value;

        Assert.Equal(0, pack.EntryCount);
        Assert.True(pack.TableOfContents.IsEmpty);
    }

    [Fact]
    public void Open_WorkedExample_Opens()
    {
        byte[] bytes = TestPacks.WorkedExampleFixture();

        using AssetPack pack = Open(bytes).Value;

        Assert.Equal(2, pack.EntryCount);
        Assert.Equal(bytes[64..228], pack.TableOfContents.ToArray());
    }

    [Fact]
    public void Open_RandomValidPacks_Open()
    {
        Gen<byte[]> content = Gen.OneOf(
            Gen.Int[0, _boundaryLengths.Length - 1].Select(i => _boundaryLengths[i]),
            Gen.Int[0, 600]).SelectMany(length => Gen.Byte.Array[length]);
        Gen<string> kind = Gen.Int[0, KindCharacters.Length - 1].Array[4].Select(i => string.Concat(i.Select(c => KindCharacters[c])));
        Gen<PackEntry> entry =
            from id in Gen.Guid
            from k in kind
            from bytes in content
            from compression in Gen.Int[0, 2]
            from dependencies in Gen.Guid.Array[0, 3]
            from hasPath in Gen.Bool
            select new PackEntry(id.ToString(), k, bytes)
            {
                // Compressed entries can't be empty (section 6, Length).
                Compression = bytes.Length == 0 ? PackCompression.None : (PackCompression)compression,
                Dependencies = [.. dependencies.Select(d => d.ToString())],
                Path = hasPath ? string.Empty : null,
            };

        // Nested, unique paths, none a directory prefix of another.
        Gen<PackEntry[]> packs = entry.Array[0, 8].Select(entries =>
            entries.Select((e, i) => e.Path is null ? e : e with { Path = Text($"d{i % 3}/s{i % 2}/e{i}.bin") }).ToArray());

        packs.Sample(entries =>
        {
            byte[] bytes = PackWriter.Write(entries);
            int tocEnd = 64 + (64 * entries.Length) + (16 * entries.Sum(e => e.Dependencies.Count))
                + entries.Sum(e => e.Path?.Length ?? 0);
            var stream = new TrackingStream(bytes);

            using AssetPack pack = AssetPack.Open(stream, PackName).Value;

            Assert.Equal(entries.Length, pack.EntryCount);
            Assert.Equal(bytes[64..tocEnd], pack.TableOfContents.ToArray());
        });
    }

    [Theory]
    [MemberData(nameof(Failures))]
    public void Open_AnyTocFailure_DisposesStream(string failure)
    {
        var stream = new TrackingStream(_failures[failure].Pack());

        Result<AssetPack> result = AssetPack.Open(stream, PackName);

        AssertFailure(result, _failures[failure].Message());
        Assert.Equal(1, stream.DisposeCount);
    }

    [Fact]
    public void Open_TocReadThrows_RethrowsAndDisposesStream()
    {
        // The header reads; the table of contents, from byte 64 on, doesn't.
        var stream = new TrackingStream(Typical(), failReadsFrom: 64);

        IOException exception = Assert.Throws<IOException>(() => AssetPack.Open(stream, PackName));

        Assert.Equal("Injected read failure.", exception.Message);
        Assert.Equal(1, stream.DisposeCount);
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Open_TwoChecksFail_ReportsTheFirst(string failure)
    {
        AssertFailure(Open(_firstFailures[failure].Pack()), _firstFailures[failure].Message);
    }

    private static byte[] Typical(Func<PackHeaderFields, PackHeaderFields>? header = null) =>
        PackWriter.Write(TestPacks.Typical, header);

    private static byte[] WithByte(byte[] pack, int index, byte value)
    {
        pack[index] = value;
        return pack;
    }

    private static uint Limit(string field) => field switch
    {
        "EntryCount" => 1_048_576,
        "DependencyCount" => 16_777_216,
        "PathTableLength" => 67_108_864,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown count."),
    };

    private static PackHeaderFields WithCount(PackHeaderFields fields, string field, uint value) => field switch
    {
        "EntryCount" => fields with { EntryCount = value },
        "DependencyCount" => fields with { DependencyCount = value },
        "PathTableLength" => fields with { PathTableLength = value },
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown count."),
    };

    private static Result<AssetPack> Open(byte[] pack) => AssetPack.Open(new TrackingStream(pack), PackName);

    private static void AssertFailure(Result<AssetPack> result, string message)
    {
        Assert.True(result.IsFailure, "Expected the pack to fail to open.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
