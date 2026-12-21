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

namespace BrutalEngine.Assets.Tests.Packs;

/// <summary>
/// Rows for the path table's checks and the path members (docs/design/assets.md, section 6: the entry table's
/// <c>PathLength</c> and <c>PathOffset</c> rows, the "Path table" bullet, step 3, and "Reading packs").
/// </summary>
public sealed class AssetPackPathTests
{
    private const string PackName = "game.bepack";

    // Field offsets within an entry (docs/design/assets.md, section 6, the entry table).
    private const int StoredLengthOffset = 32;
    private const int LengthOffset = 40;
    private const int DependencyCountOffset = 56;
    private const int FirstDependencyOffset = 52;
    private const int PathLengthOffset = 58;
    private const int PathOffsetOffset = 60;

    private const int AllocationIterations = 1_000;

    // The property tests run these PCG streams of one pinned seed, in order, so every run sees the same samples.
    private const ulong Seed = 0x0744_9A75_0000_0001;
    private const uint MinStreams = 500;
    private const uint MaxStreams = 20_000;

    // Path segments for the property tests: '!', '-' and '.' sort below '/', so a path with one of them after a
    // shorter path's text sorts between that path and its children; the rest add non-ASCII and surrogate pairs.
    private static readonly string[] _segments = ["a", "b", "ab", "a-b", "a.b", "a!", "é", "😀", "\uFF21"];

    private static readonly Gen<string> _path =
        Gen.Int[0, _segments.Length - 1].Array[1, 3].Select(s => string.Join('/', s.Select(i => _segments[i])));

    private static readonly Gen<string?[]> _paths =
        Gen.Frequency((1, Gen.Const((string?)null)), (6, _path.Select(p => (string?)p))).Array[1, 7];

    // Two failed checks in one pack: the earlier check in the documented order is the one reported.
    private static readonly Dictionary<string, (Func<byte[]> Pack, Func<string> Message)> _firstFailures = new()
    {
        ["LimitBeforeOffset"] = (
            () => Patched(Patched(Typical(), 1, PathLengthOffset, Le16(1025)), 1, PathOffsetOffset, Le32(10)),
            () => "game.bepack: entry 1 PathLength 1025 is above the limit 1024"),
        ["OffsetBeforeRange"] = (
            () => Patched(Patched(Typical(), 2, PathLengthOffset, Le16(14)), 2, PathOffsetOffset, Le32(21)),
            () => "game.bepack: entry 2 PathOffset 21, expected 20"),
        ["RangeBeforeUtf8"] = (
            () => Patched(
                PackWriter.Write([Entry(0, "x"), new PackEntry(Id(1), "BLOB", []) { PathBytes = [0x80] }]),
                1,
                PathLengthOffset,
                Le16(2)),
            () => "game.bepack: entry 1 PathLength 2, expected at most 1 (PathTableLength 2 - PathOffset 1)"),
        ["Utf8BeforeNormalised"] = (
            () => PackWriter.Write([Entry(0, "x"), new PackEntry(Id(1), "BLOB", []) { PathBytes = [0x2F, 0x61, 0x80] }]),
            () => "game.bepack: entry 1 Path bytes are not valid UTF-8"),
        ["DependenciesBeforePath"] = (
            () => Patched(Patched(Typical(), 1, FirstDependencyOffset, Le32(1)), 1, PathOffsetOffset, Le32(10)),
            () => "game.bepack: entry 1 FirstDependency 1, expected 0"),
        ["EarlierEntryFirst"] = (
            () => Patched(Write("a//b", "x/y"), 1, PathOffsetOffset, Le32(5)),
            () => "game.bepack: entry 0 Path \"a//b\" is not a normalised res:// path"),
        ["DependencySumBeforePathSum"] = (
            () => Patched(Patched(Typical(), 2, DependencyCountOffset, Le16(1)), 2, PathLengthOffset, Le16(12)),
            () => "game.bepack: the entries' DependencyCount sum 1, expected 2 (the header's DependencyCount)"),
        ["PathSumBeforeDataEnd"] = (
            () => Patched(Patched(Typical(), 2, PathLengthOffset, Le16(12)), 2, StoredLengthOffset, Le64(TypicalStoredLength(2) - 1)),
            () => "game.bepack: the entries' PathLength sum 32, expected 33 (the header's PathTableLength)"),
        ["PathSumBeforeUniqueness"] = (
            () => Patched(Write("a", "a", "b"), 2, PathLengthOffset, Le16(0)),
            () => "game.bepack: the entries' PathLength sum 2, expected 3 (the header's PathTableLength)"),
        ["DataEndBeforeUniqueness"] = (
            () => DuplicateWithShortData().Pack,
            () => DuplicateWithShortData().Message),
        ["DuplicateBeforePrefixOfTheSamePath"] = (
            () => Write("a/b", "a", "a"),
            () => "game.bepack: entry 2 Path \"a\" is also entry 1's Path"),
        ["PrefixBeforeLaterDuplicate"] = (
            () => Write("a", "a/b", "a/b"),
            () => "game.bepack: entry 0 Path \"a\" is a directory prefix of entry 1's Path \"a/b\""),
        ["FirstInPathOrder"] = (
            () => Write("b", "b/c", "a", "a/x"),
            () => "game.bepack: entry 2 Path \"a\" is a directory prefix of entry 3's Path \"a/x\""),
    };

    public static TheoryData<string> FirstFailures => [.. _firstFailures.Keys];

    [Theory]
    [InlineData(1, null)]
    [InlineData(1018, null)] // The longest that opens: "res://" and 1,018 bytes is VfsPath's 1,024-byte limit.
    [InlineData(1019, "normalised")]
    [InlineData(1024, "normalised")] // At the limit: passes the PathLength check, then fails normalisation.
    [InlineData(1025, "limit")]
    [InlineData(65_535, "limit")] // The largest u16.
    public void Open_PathLengthLimit(int length, string? failure)
    {
        string path = LongPath(length);
        byte[] pack = Write("x", path);
        Assert.Equal(length, BinaryPrimitives.ReadUInt16LittleEndian(pack.AsSpan(64 + 64 + PathLengthOffset)));

        Result<AssetPack> result = Open(pack);

        switch (failure)
        {
            case null:
                using (AssetPack opened = result.Value)
                {
                    Assert.Equal(path, opened.GetEntry(1).Path);
                }

                break;
            case "normalised":
                AssertFailure(result, Text($"game.bepack: entry 1 Path \"{path}\" is not a normalised res:// path"));
                break;
            default:
                AssertFailure(result, Text($"game.bepack: entry 1 PathLength {length} is above the limit 1024"));
                break;
        }
    }

    [Fact]
    public void Open_NoPath_NullPath()
    {
        using AssetPack pack = Open(Write("a", null, "b/c", null)).Value;

        Assert.Equal(["a", null, "b/c", null], Enumerable.Range(0, 4).Select(i => pack.GetEntry(i).Path));
    }

    [Fact]
    public void Open_NoPaths_NullPaths()
    {
        byte[] bytes = Write(null, null);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(32)));

        using AssetPack pack = Open(bytes).Value;

        Assert.Null(pack.GetEntry(0).Path);
        Assert.Null(pack.GetEntry(1).Path);
    }

    [Theory]
    [InlineData(0, 1u, 0u)]
    [InlineData(1, 8u, 9u)] // One below the sum of the previous entries' PathLength.
    [InlineData(1, 10u, 9u)] // One above.
    [InlineData(2, 19u, 20u)]
    [InlineData(2, 21u, 20u)]
    [InlineData(2, uint.MaxValue, 20u)]
    public void Open_PathOffsetWrong_InvalidData(int entry, uint offset, uint expected)
    {
        byte[] pack = Patched(Typical(), entry, PathOffsetOffset, Le32(offset));

        AssertFailure(Open(pack), Text($"game.bepack: entry {entry} PathOffset {offset}, expected {expected}"));
    }

    [Theory]
    [InlineData(0, 34, 0)] // The whole 33-byte table and one more.
    [InlineData(1, 25, 9)]
    [InlineData(2, 14, 20)] // The last entry, one byte past the table's end.
    public void Open_PathRangePastTable_InvalidData(int entry, int length, int offset)
    {
        byte[] pack = Patched(Typical(), entry, PathLengthOffset, Le16(length));

        AssertFailure(
            Open(pack),
            Text($"game.bepack: entry {entry} PathLength {length}, expected at most {33 - offset} (PathTableLength 33 - PathOffset {offset})"));
    }

    [Theory]
    [InlineData("618062")] // A lone continuation byte between "a" and "b".
    [InlineData("61C0AF62")] // An overlong "/" (2 bytes for U+002F).
    [InlineData("E080AF")] // An overlong "/" in 3 bytes.
    [InlineData("61E282")] // A truncated sequence: the first 2 of the 3 bytes of U+20AC at the end.
    [InlineData("E282612F62")] // A truncated sequence followed by more text.
    [InlineData("EDA080")] // An encoded surrogate, U+D800.
    [InlineData("F4908080")] // Above U+10FFFF.
    [InlineData("FF")]
    public void Open_InvalidUtf8_InvalidData(string hex)
    {
        byte[] pack = PackWriter.Write([Entry(0, "x"), new PackEntry(Id(1), "BLOB", []) { PathBytes = Convert.FromHexString(hex) }]);

        AssertFailure(Open(pack), "game.bepack: entry 1 Path bytes are not valid UTF-8");
    }

    [Theory]
    [InlineData("./a")]
    [InlineData("a/./b")]
    [InlineData("a/.")]
    [InlineData(".")]
    [InlineData("a/../b")]
    [InlineData("..")]
    [InlineData("a//b")]
    [InlineData("a/")] // A trailing "/".
    [InlineData("/a")] // A leading "/".
    [InlineData("/")] // One empty segment either side.
    [InlineData("a\\b")]
    [InlineData("res://a")]
    [InlineData("a:b")]
    [InlineData("a/con")]
    [InlineData("a.")]
    [InlineData("a ")]
    [InlineData("a\tb")]
    public void Open_NotNormalised_InvalidData(string path)
    {
        AssertFailure(Open(Write("x", path)), Text($"game.bepack: entry 1 Path \"{path}\" is not a normalised res:// path"));
    }

    [Fact]
    public void Open_NonAsciiNormalised_Opens()
    {
        string?[] paths = ["textures/héros/épée.png", "日本/語.txt", "emoji/😀.bin", "\uFF21/b"];

        using AssetPack pack = Open(Write(paths)).Value;

        Assert.Equal(paths, Enumerable.Range(0, paths.Length).Select(i => pack.GetEntry(i).Path));
    }

    [Fact]
    public void Open_DuplicatePath_InvalidData()
    {
        AssertFailure(Open(Write("a/b", "c", "a/b")), "game.bepack: entry 2 Path \"a/b\" is also entry 0's Path");
    }

    [Theory]
    [InlineData("a|a/b", 0, 1)]
    [InlineData("a/b|a", 1, 0)] // The other entry order.
    [InlineData("a|a-b|a/b", 0, 2)] // "a-b" sorts between "a" and "a/b".
    [InlineData("a/b|a-b|a", 2, 0)]
    [InlineData("a.b|a|a!|a/b/c", 1, 3)] // Two paths between, and a grandchild.
    [InlineData("x/y|x/y/z", 0, 1)]
    public void Open_DirectoryPrefix_InvalidData(string paths, int prefix, int child)
    {
        string[] split = paths.Split('|');

        AssertFailure(
            Open(Write(split)),
            Text($"game.bepack: entry {prefix} Path \"{split[prefix]}\" is a directory prefix of entry {child}'s Path \"{split[child]}\""));
    }

    [Theory]
    [InlineData("ab|a/b")]
    [InlineData("a-b|a/b|a.b")]
    [InlineData("a/b|a/bc|a/b-c")]
    [InlineData("a/b|a/c")]
    [InlineData("A|a")] // Paths are case-sensitive: these two aren't duplicates.
    [InlineData("A|a/b")] // Nor is "A" a directory prefix of "a/b".
    public void Open_SiblingNotPrefix_Opens(string paths)
    {
        string[] split = paths.Split('|');

        using AssetPack pack = Open(Write(split)).Value;

        Assert.Equal(split, Enumerable.Range(0, split.Length).Select(i => pack.GetEntry(i).Path));
    }

    [Theory]
    [InlineData(12, 32)]
    [InlineData(0, 20)] // The last entry with no path at all.
    public void Open_PathTableUnused_InvalidData(int lastLength, int sum)
    {
        byte[] pack = Patched(Typical(), 2, PathLengthOffset, Le16(lastLength));

        AssertFailure(
            Open(pack),
            Text($"game.bepack: the entries' PathLength sum {sum}, expected 33 (the header's PathTableLength)"));
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Open_TwoPathChecksFail_ReportsTheFirst(string failure)
    {
        AssertFailure(Open(_firstFailures[failure].Pack()), _firstFailures[failure].Message());
    }

    [Fact]
    public void GetEntry_Path_WorkedExample()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture()).Value;

        Assert.Equal("hello.txt", pack.GetEntry(0).Path);
        Assert.Equal("greet/b.bin", pack.GetEntry(1).Path);
    }

    [Fact]
    public void PrefixRule_MatchesQuadraticModel()
    {
        int opened = 0;
        int duplicates = 0;
        int prefixes = 0;
        int prefixesWithPathsBetween = 0;
        uint stream = 0;
        for (; stream < MaxStreams && (stream < MinStreams || Math.Min(Math.Min(opened, duplicates), Math.Min(prefixes, prefixesWithPathsBetween)) < 50); stream++)
        {
            string?[] paths = _paths.Generate(new PCG(stream, Seed), null, out _);
            string? expected = ModelFailure(paths, out bool between);

            Result<AssetPack> result = Open(Write(paths));

            if (expected is null)
            {
                using AssetPack pack = result.Value;
                opened++;
            }
            else
            {
                AssertFailure(result, expected);
                if (expected.Contains("is also", StringComparison.Ordinal))
                {
                    duplicates++;
                }
                else
                {
                    prefixes++;
                    prefixesWithPathsBetween += between ? 1 : 0;
                }
            }
        }

        Assert.True(
            stream < MaxStreams,
            Text($"Reached {opened} opened, {duplicates} duplicate, {prefixes} prefix and {prefixesWithPathsBetween} prefix-with-paths-between samples in {stream} streams."));
    }

    [Fact]
    public void TryFindPath_FindsAndMisses()
    {
        // In ordinal order the typical pack's paths are entries 1, 0 and 2, so an index by position fails these.
        using AssetPack pack = Open(Typical()).Value;

        AssertFinds(pack, "hello.txt", 0);
        AssertFinds(pack, "greet/b.bin", 1);
        AssertFinds(pack, "levels/01.map", 2);
        string[] misses =
        [
            "absent.txt", "a", "zzz", string.Empty,
            "greet", "greet/", "levels", // Directories: prefixes of paths only.
            "Hello.txt", "HELLO.TXT", "Greet/b.bin", // Case.
            "hello.tx", "hello.txt/", "hello.txt/a", "greet/b.bin ", "/hello.txt",
        ];
        foreach (string miss in misses)
        {
            AssertMisses(pack, miss);
        }
    }

    [Theory]
    [InlineData("only", 0)]
    [InlineData("|only|", 1)] // Between two entries with no path.
    public void TryFindPath_OnePath_Finds(string paths, int index)
    {
        using AssetPack pack = Open(Write([.. paths.Split('|').Select(p => p.Length == 0 ? null : p)])).Value;

        AssertFinds(pack, "only", index);
        AssertMisses(pack, string.Empty);
        AssertMisses(pack, "onl");
        AssertMisses(pack, "only2");
    }

    [Fact]
    public void TryFindPath_EmptyPack_Misses()
    {
        using AssetPack pack = Open(PackWriter.Write([])).Value;

        AssertMisses(pack, "a");
        AssertMisses(pack, string.Empty);
    }

    [Fact]
    public void TryFindPath_WorkedExample_Finds()
    {
        using AssetPack pack = Open(TestPacks.WorkedExampleFixture()).Value;

        AssertFinds(pack, "hello.txt", 0);
        AssertFinds(pack, "greet/b.bin", 1);
        AssertMisses(pack, "greet");
    }

    [Fact]
    public void TryFindPath_Null_Throws()
    {
        using AssetPack pack = Open(Typical()).Value;

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => pack.TryFindPath(null!, out _));

        Assert.Equal("path", exception.ParamName);
    }

    [Fact]
    public void TryFindPath_AfterDispose_KeepsAnswering()
    {
        AssetPack pack = Open(Typical()).Value;

        pack.Dispose();

        AssertFinds(pack, "greet/b.bin", 1);
        AssertMisses(pack, "greet");
        Assert.Equal("greet/b.bin", pack.GetEntry(1).Path);
    }

    [Fact]
    public void TryFindPath_DoesNotAllocate()
    {
        using AssetPack pack = Open(Typical()).Value;
        string[] lookups = ["hello.txt", "greet/b.bin", "levels/01.map", "greet", "Hello.txt", "zzz", string.Empty];

        // Warm up the measured call, so first-use runtime work stays out of the window.
        long checksum = Exercise(pack, lookups);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < AllocationIterations; i++)
        {
            checksum += Exercise(pack, lookups);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Per pass: indexes 0, 1 and 2 found (1 + 2 + 3), four misses (-4), and 9 + 11 + 13 path characters.
        Assert.Equal(35L * (AllocationIterations + 1), checksum);
    }

    [Fact]
    public void RandomPacks_PathsRoundTrip()
    {
        int found = 0;
        int directories = 0;
        uint stream = 0;
        for (; stream < MaxStreams && (stream < MinStreams || directories < 500); stream++)
        {
            string?[] paths = Valid(_paths.Generate(new PCG(stream, Seed + 1), null, out _));

            using AssetPack pack = Open(Write(paths)).Value;

            Assert.Equal(paths.Length, pack.EntryCount);
            for (int i = 0; i < paths.Length; i++)
            {
                string? path = paths[i];
                Assert.Equal(path, pack.GetEntry(i).Path);
                if (path is null)
                {
                    continue;
                }

                AssertFinds(pack, path, i);
                AssertMisses(pack, path + "/a");
                found++;
                for (int slash = path.IndexOf('/', StringComparison.Ordinal); slash >= 0; slash = path.IndexOf('/', slash + 1))
                {
                    AssertMisses(pack, path[..slash]);
                    directories++;
                }
            }
        }

        Assert.True(stream < MaxStreams, Text($"Reached {found} paths and {directories} directories in {stream} streams."));
    }

    // Reads every path, finding or missing each lookup, and folds the results into a checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(AssetPack pack, string[] lookups)
    {
        long checksum = 0;
        foreach (string path in lookups)
        {
            checksum += pack.TryFindPath(path, out int index) ? index + 1 : -1;
        }

        for (int i = 0; i < pack.EntryCount; i++)
        {
            checksum += pack.GetEntry(i).Path?.Length ?? 0;
        }

        return checksum;
    }

    // Keeps each path that isn't equal to, a directory prefix of, or inside a path kept before it; the rest become null.
    private static string?[] Valid(string?[] paths)
    {
        var kept = new List<string>();
        string?[] valid = new string?[paths.Length];
        for (int i = 0; i < paths.Length; i++)
        {
            string? path = paths[i];
            if (path is null || kept.Any(k => k == path || k.StartsWith(path + "/", StringComparison.Ordinal) || path.StartsWith(k + "/", StringComparison.Ordinal)))
            {
                continue;
            }

            kept.Add(path);
            valid[i] = path;
        }

        return valid;
    }

    private static void AssertFinds(AssetPack pack, string path, int expected)
    {
        Assert.True(pack.TryFindPath(path, out int index), Text($"Expected to find \"{path}\"."));
        Assert.Equal(expected, index);
    }

    private static void AssertMisses(AssetPack pack, string path)
    {
        Assert.False(pack.TryFindPath(path, out int index), Text($"Expected not to find \"{path}\"."));
        Assert.Equal(-1, index);
    }

    // The tests' model of the uniqueness and directory-prefix rules, over every pair of entries: null when the paths
    // pass, else the message for the first failure in the documented order (paths in ordinal order, ties by entry
    // index; for each, a duplicate with a later index first, then the first path in that order below it).
    // between: whether paths sort between the reported prefix and its child.
    private static string? ModelFailure(string?[] paths, out bool between)
    {
        between = false;
        (string Path, int Index)[] sorted =
        [
            .. paths.Select((p, i) => (Path: p!, Index: i)).Where(x => x.Path is not null)
                .OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Index),
        ];
        foreach ((string path, int index) in sorted)
        {
            int[] duplicates = [.. Enumerable.Range(0, paths.Length).Where(j => j > index && paths[j] == path)];
            if (duplicates.Length > 0)
            {
                return Text($"game.bepack: entry {duplicates.Min()} Path \"{path}\" is also entry {index}'s Path");
            }

            (string Path, int Index)[] children = [.. sorted.Where(x => x.Path.StartsWith(path + "/", StringComparison.Ordinal))];
            if (children.Length > 0)
            {
                (string child, int childIndex) = children[0];
                between = sorted.Any(x => string.CompareOrdinal(x.Path, path) > 0 && string.CompareOrdinal(x.Path, child) < 0);
                return Text($"game.bepack: entry {index} Path \"{path}\" is a directory prefix of entry {childIndex}'s Path \"{child}\"");
            }
        }

        return null;
    }

    // A pack of two entries with the same path whose last data ends one byte before FileLength, and its expected
    // message: the data-end total is checked before uniqueness.
    private static (byte[] Pack, string Message) DuplicateWithShortData()
    {
        byte[] pack = PackWriter.Write([Entry(0, "a"), new PackEntry(Id(1), "BLOB", [1, 2, 3]) { Path = "a" }]);
        ulong dataStart = BinaryPrimitives.ReadUInt64LittleEndian(pack.AsSpan(40));
        pack = Patched(Patched(pack, 1, LengthOffset, Le64(2)), 1, StoredLengthOffset, Le64(2));
        return (pack, Text($"game.bepack: entry 1 data ends at {dataStart + 2}, expected FileLength {dataStart + 3}"));
    }

    // A path of length ASCII bytes: "a" segments of 99 bytes, each followed by "/", ending in "a".
    private static string LongPath(int length) =>
        string.Create(length, 0, static (chars, _) =>
        {
            for (int i = 0; i < chars.Length; i++)
            {
                chars[i] = i % 100 == 99 && i != chars.Length - 1 ? '/' : 'a';
            }
        });

    // The typical pack: entry 0 "hello.txt" (9 bytes at 0), entry 1 "greet/b.bin" (11 at 9), entry 2 "levels/01.map"
    // (13 at 20); 33 path bytes.
    private static byte[] Typical() => PackWriter.Write(TestPacks.Typical);

    private static ulong TypicalStoredLength(int entry) =>
        BinaryPrimitives.ReadUInt64LittleEndian(Typical().AsSpan(64 + (64 * entry) + StoredLengthOffset));

    // A pack of empty entries with these paths, in this order: the ids ascend with the index.
    private static byte[] Write(params IReadOnlyList<string?> paths) =>
        PackWriter.Write([.. paths.Select((p, i) => Entry(i, p))]);

    private static PackEntry Entry(int index, string? path) => new(Id(index), "BLOB", []) { Path = path };

    private static string Id(int index) => Text($"{index + 1:x8}-0000-4000-8000-000000000000");

    private static byte[] Patched(byte[] pack, int entry, int offset, byte[] bytes) =>
        PackWriter.WithEntryBytes(pack, entry, offset, bytes);

    private static byte[] Le16(int value)
    {
        byte[] bytes = new byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);
        return bytes;
    }

    private static byte[] Le32(uint value)
    {
        byte[] bytes = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
        return bytes;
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
        if (result.TryGetValue(out AssetPack? pack))
        {
            pack.Dispose();
        }

        Assert.True(result.IsFailure, "Expected the pack to fail to open.");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(message, result.Error.Message);
    }

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
