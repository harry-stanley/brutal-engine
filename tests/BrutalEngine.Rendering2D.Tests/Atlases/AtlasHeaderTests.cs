using System;
using System.Linq;
using System.Numerics;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D.Atlases.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Atlases;

/// <summary>The header of a cooked atlas (docs/design/rendering2d.md, section 5), and the reference writer.</summary>
public sealed class AtlasHeaderTests
{
    private const string PageA = "0f8fad5b-d9cb-469f-a165-70867728950e";
    private const string PageB = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";
    private const string PageC = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5e";
    private const ErrorKind Invalid = ErrorKind.InvalidData;
    private const ulong Seed = 0x5EED_0996;

    // The worked example's 124 bytes, copied from the note.
    private const string NoteExample =
        "01 00 00 00 01 00 00 00 01 00 00 00 00 00 00 00" +
        "04 00 00 00 00 00 00 00 00 00 00 00 00 00 00 00" +
        "0f 8f ad 5b d9 cb 46 9f a1 65 70 86 77 28 95 0e" +
        "10 00 00 00 10 00 00 00 59 5c 3b 1b 00 00 00 00" +
        "04 00 00 00 02 00 01 00 0c 00 0e 00 02 00 01 00" +
        "10 00 10 00 00 00 00 41 00 00 80 41 00 00 00 00" +
        "00 00 00 00 00 00 00 00 3e 2a 91 c4 7b 0d 4f 52" +
        "8a 61 b0 93 d4 17 e8 25 68 65 72 6f";

    // The checks of the header and then of the pages, in their order, from 1 on: the error's kind and what its message
    // has in it.
    private static readonly (ErrorKind Kind, string Part)[] _checks =
    [
        default,
        (Invalid, "atlas payload: length "),
        (Invalid, "atlas payload: Version "),
        (ErrorKind.Unsupported, "atlas payload: Version "),
        (Invalid, "atlas payload: Flags "),
        (Invalid, "atlas payload: PageCount "),
        (Invalid, "atlas payload: RegionCount "),
        (Invalid, "atlas payload: TagCount "),
        (Invalid, "atlas payload: length "),
        (Invalid, "atlas payload: Reserved at "),
        (Invalid, "): Texture is none"),
        (Invalid, "): Texture isn't one of "),
        (Invalid, "): Texture is page "),
        (Invalid, "): Width "),
        (Invalid, "): Height "),
    ];

    /// <summary>A length of the example, a number of string bytes or null to keep it, and the message.</summary>
    public static TheoryData<int, uint?, string> WrongLengths
    {
        get
        {
            TheoryData<int, uint?, string> rows = new()
            {
                { 32, null, "length 32, expected 124 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4 string bytes)" },
                { 123, null, "length 123, expected 124 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4 string bytes)" },
                { 125, null, "length 125, expected 124 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4 string bytes)" },

                // In 32 bits the second sum is 119, the payload's length.
                { 124, 0xFFFF_FFFF, "length 124, expected 4294967415 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4294967295 string bytes)" },
                { 119, 0xFFFF_FFFF, "length 119, expected 4294967415 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4294967295 string bytes)" },
            };
            for (int length = 0; length < 32; length++)
            {
                rows.Add(length, null, $"length {length}, shorter than the 32-byte header");
            }

            return rows;
        }
    }

    [Fact]
    public void WorkedExample_IsRead()
    {
        byte[] payload = new AtlasPayloadBuilder().Build();
        Assert.Equal(NoteExample.Replace(" ", "", StringComparison.Ordinal), Convert.ToHexStringLower(payload));

        AtlasHeader header = AtlasHeader.Read(payload).Value;

        Assert.Equal(new AtlasHeader(PageCount: 1, RegionCount: 1, TagCount: 0, StringBytes: 4), header);
        Assert.Equal((56, 120, 120), (header.RegionOffset, header.TagOffset, header.StringOffset));
    }

    // What the example doesn't have, from the note's tables by hand.
    [Theory]
    [InlineData(0, "0100 0000 03000000 02000000 02000000 0f000000 000000000000000000000000")]
    [InlineData(56, "a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d 00010000 00400000")]
    [InlineData(104, "c1e89d1e 00000000 02 01 0100 0100 0200 0300 0400 0500 0600 1400 1700 0000c03f 000000c0 0900 0a00 0b00 0c00 fa000000 00000000000000000000000000000000")]
    [InlineData(168, "c97c3a71 02000000 04 02 0000")]
    [InlineData(232, "06000000 0400 03 00 0000 0100 0302 0000")]
    [InlineData(248, "0a000000 0500 00 00 0100 0100 0000 0000")]
    [InlineData(264, "c3a9 7469 6c65 77 61 6c6b 73 6c 65 65 70")]
    public void Builder_WritesTheNotesTables(int offset, string bytes)
    {
        string expected = bytes.Replace(" ", "", StringComparison.Ordinal);

        Assert.Equal(expected, Convert.ToHexStringLower(Rich().Build().AsSpan(offset, expected.Length / 2)));
    }

    [Fact]
    public void Builder_ThrowsForWhatItCantWrite()
    {
        Assert.Throws<OverflowException>(() => new AtlasPayloadBuilder { Regions = [new(new string('a', 256))] }.Build());
        Assert.Throws<OverflowException>(() => new AtlasPayloadBuilder { Tags = [new(new string('a', 65_536), 0, 0)] }.Build());
        Assert.Throws<EncoderFallbackException>(() => new AtlasPayloadBuilder { Regions = [new("\uD800")] }.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => AtlasPayloadBuilder.Replace(new byte[4], 0, 1, 256));
    }

    // Counts at both ends of their ranges, and past 16 bits; the tables themselves aren't read. The numbers are by hand.
    [Theory]
    [InlineData(1, 1, 0, 0, 56, 120, 120, 120)]
    [InlineData(3, 2, 2, 15, 104, 232, 264, 279)]
    [InlineData(64, 65_535, 4_096, 70_000, 1_568, 4_195_808, 4_261_344, 4_331_344)]
    public void Counts_AreRead(int pages, int regions, int tags, int stringBytes, int regionOffset, int tagOffset, int stringOffset, int length)
    {
        AtlasHeader header = AtlasHeader.Read(Sized((uint)pages, (uint)regions, (uint)tags, (uint)stringBytes, length)).Value;

        Assert.Equal(new AtlasHeader(pages, regions, tags, stringBytes), header);
        Assert.Equal((regionOffset, tagOffset, stringOffset), (header.RegionOffset, header.TagOffset, header.StringOffset));
    }

    // Each row changes one field of the example: its offset, its size and its new value.
    [Theory]
    [InlineData(0, 2, 0, Invalid, "Version 0, expected 1")]
    [InlineData(0, 2, 2, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData(0, 2, 65_535, ErrorKind.Unsupported, "Version 65535, newer than this engine reads (1)")]
    [InlineData(2, 2, 1, Invalid, "Flags 0x0001, expected 0")]
    [InlineData(2, 2, 0x8000, Invalid, "Flags 0x8000, expected 0")]
    [InlineData(4, 4, 0, Invalid, "PageCount 0, expected 1 to 64")]
    [InlineData(4, 4, 65, Invalid, "PageCount 65, expected 1 to 64")]
    [InlineData(4, 4, 0x0100_0001, Invalid, "PageCount 16777217, expected 1 to 64")]
    [InlineData(4, 4, 0xFFFF_FFFF, Invalid, "PageCount 4294967295, expected 1 to 64")]
    [InlineData(8, 4, 0, Invalid, "RegionCount 0, expected 1 to 65535")]
    [InlineData(8, 4, 65_536, Invalid, "RegionCount 65536, expected 1 to 65535")]
    [InlineData(8, 4, 0xFFFF_FFFF, Invalid, "RegionCount 4294967295, expected 1 to 65535")]
    [InlineData(12, 4, 4_097, Invalid, "TagCount 4097, expected 0 to 4096")]
    [InlineData(12, 4, 0xFFFF_FFFF, Invalid, "TagCount 4294967295, expected 0 to 4096")]
    [InlineData(20, 1, 1, Invalid, "Reserved at 20 is 0x01, expected 0")]
    [InlineData(25, 1, 0x80, Invalid, "Reserved at 25 is 0x80, expected 0")]
    [InlineData(31, 1, 0xFF, Invalid, "Reserved at 31 is 0xff, expected 0")]
    public void BrokenField_NamesIt(uint offset, uint size, uint value, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken([offset, size, value]));

    // Each check with the one after it, both broken; -1 keeps the length.
    [Theory]
    [InlineData(31, new uint[] { 0, 2, 0 }, Invalid, "length 31, shorter than the 32-byte header")]
    [InlineData(-1, new uint[] { 0, 2, 0, 2, 2, 1 }, Invalid, "Version 0, expected 1")]
    [InlineData(-1, new uint[] { 0, 2, 2, 2, 2, 1 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData(-1, new uint[] { 2, 2, 1, 4, 4, 0 }, Invalid, "Flags 0x0001, expected 0")]
    [InlineData(-1, new uint[] { 4, 4, 0, 8, 4, 0 }, Invalid, "PageCount 0, expected 1 to 64")]
    [InlineData(-1, new uint[] { 8, 4, 0, 12, 4, 4_097 }, Invalid, "RegionCount 0, expected 1 to 65535")]
    [InlineData(123, new uint[] { 12, 4, 4_097 }, Invalid, "TagCount 4097, expected 0 to 4096")]
    [InlineData(123, new uint[] { 20, 1, 1 }, Invalid, "length 123, expected 124 (32 + 24 x 1 pages + 64 x 1 regions + 16 x 0 tags + 4 string bytes)")]
    [InlineData(-1, new uint[] { 22, 1, 2, 30, 1, 3 }, Invalid, "Reserved at 22 is 0x02, expected 0")]
    public void TwoBrokenFields_NameTheFirst(int length, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(changes, length));

    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void WrongLength_Fails(int length, uint? stringBytes, string message) =>
        AssertFails(Invalid, message, Broken(stringBytes is { } value ? [16, 4, value] : [], length));

    [Fact]
    public void LargestCounts_FailByLength() =>
        AssertFails(
            Invalid,
            "length 32, expected 4299228639 (32 + 24 x 64 pages + 64 x 65535 regions + 16 x 4096 tags + 4294967295 string bytes)",
            Sized(64, 65_535, 4_096, 0xFFFF_FFFF, 32));

    // Both readers, the pages' behind every header that is accepted.
    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid = [new AtlasPayloadBuilder().Build(), Rich().Build()];
        AssetId[] dependencies = [.. new[] { PageA, PageB, PageC }.Select(AssetId.Parse)];
        int[] reached = new int[_checks.Length];
        for (uint stream = 0; stream < 40_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = stream % 10 == 0 ? Random(pcg) : Damaged(valid[Next(pcg, valid.Length)], pcg);
            int check = FirstFailure(payload);
            reached[check]++;

            Result<AtlasHeader> header = AtlasHeader.Read(payload);
            Result<AtlasPage[]> read = header.IsSuccess ? AtlasPage.ReadAll(payload, header.Value, dependencies) : header.Error;

            bool same = check == 0
                ? read.TryGetValue(out AtlasPage[]? pages) && PagesFit(pages, header.Value, payload)
                : read.TryGetError(out EngineError error) && error.Kind == _checks[check].Kind && error.Message.Contains(_checks[check].Part, StringComparison.Ordinal);
            if (!same)
            {
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): expected check {check}, got {header}, {read} for {Convert.ToHexStringLower(payload)}");
            }
        }

        // Valid payloads and every check, each a number of times.
        string reach = string.Join(", ", reached);
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached[0] >= 1_000 && reached.Min() >= 20, reach);

        static bool PagesFit(AtlasPage[] pages, in AtlasHeader header, byte[] payload) =>
            header.StringBytes >= 0
            && header.StringOffset + header.StringBytes == payload.Length
            && pages.Length == payload[4]
            && pages.Index().All(page =>
                page.Item.Texture.ToString().Replace("-", "", StringComparison.Ordinal) == Convert.ToHexStringLower(payload.AsSpan(32 + (24 * page.Index), 16))
                && page.Item.Width == U32(payload, 48 + (24 * page.Index))
                && page.Item.Height == U32(payload, 52 + (24 * page.Index)));
    }

    [Fact]
    public void Read_DoesNotAllocate()
    {
        byte[][] payloads = [new AtlasPayloadBuilder().Build(), Rich().Build(), Sized(64, 65_535, 4_096, 70_000, 4_331_344)];

        // Warm up, so first-use runtime work stays out of the window.
        long sum = ReadAll(payloads);
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            sum += ReadAll(payloads);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // The offsets and lengths of the string tables: every payload's own length.
        Assert.Equal(1_001L * (124 + 279 + 4_331_344), sum);

        static long ReadAll(byte[][] payloads)
        {
            long sum = 0;
            foreach (byte[] payload in payloads)
            {
                AtlasHeader header = AtlasHeader.Read(payload).Value;
                sum += header.StringOffset + header.StringBytes;
            }

            return sum;
        }
    }

    // Three pages, an Aseprite frame and a slice, and two tags; the offsets of the tables are 32, 104, 232 and 264.
    private static AtlasPayloadBuilder Rich() => new()
    {
        Pages = [(PageC, 16_384, 1), (PageB, 256, 16_384), (PageA, 1, 300)],
        Regions =
        [
            new("é")
            {
                Kind = 1,
                Page = 1,
                Texels = (1, 2, 3, 4),
                Offset = (5, 6),
                Source = (20, 23),
                Pivot = new Vector2(1.5f, -2f),
                Slice = (9, 10, 11, 12),
                DurationMs = 250,
            },
            new("tile") { Kind = 2 },
        ],
        Tags = [new("walk", 0, 1, Direction: 3, Repeat: 515), new("sleep", 1, 1)],
    };

    // The header and zeros after it.
    private static byte[] Sized(uint pages, uint regions, uint tags, uint stringBytes, int length)
    {
        byte[] payload = new byte[length];
        payload[0] = 1;
        AtlasPayloadBuilder.Replace(payload, 4, 4, pages);
        AtlasPayloadBuilder.Replace(payload, 8, 4, regions);
        AtlasPayloadBuilder.Replace(payload, 12, 4, tags);
        AtlasPayloadBuilder.Replace(payload, 16, 4, stringBytes);
        return payload;
    }

    // The example. The changes are an offset, a size and a value each. A length cuts it or adds zeros; -1 keeps it.
    private static byte[] Broken(uint[] changes, int length = -1)
    {
        byte[] payload = new AtlasPayloadBuilder().Build();
        for (int i = 0; i < changes.Length; i += 3)
        {
            AtlasPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        if (length >= 0)
        {
            Array.Resize(ref payload, length);
        }

        return payload;
    }

    private static void AssertFails(ErrorKind kind, string message, byte[] payload)
    {
        Result<AtlasHeader> read = AtlasHeader.Read(payload);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((kind, "atlas payload: " + message), (read.Error.Kind, read.Error.Message));
    }

    private static byte[] Random(PCG pcg)
    {
        byte[] payload = new byte[Next(pcg, 200)];
        for (int i = 0; i < payload.Length; i++)
        {
            payload[i] = (byte)Next(pcg, 256);
        }

        return payload;
    }

    // One or two changes: a byte of the header or the pages, most of them small, a whole field, or a page's id, which
    // becomes none or another page's; one time in eight the length too.
    private static byte[] Damaged(byte[] valid, PCG pcg)
    {
        uint[] special = [0, 1, uint.MaxValue, 16_384, 16_385];
        byte[] payload = [.. valid];
        int end = 32 + (24 * payload[4]);
        for (int i = Next(pcg, 2); i >= 0; i--)
        {
            switch (Next(pcg, 4))
            {
                case 0:
                    payload[Next(pcg, end)] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 4 : 256);
                    break;
                case 1:
                    AtlasPayloadBuilder.Replace(payload, 4 * Next(pcg, end / 4), 4, special[Next(pcg, special.Length)]);
                    break;
                case 2:
                    payload.AsSpan(32 + (24 * Next(pcg, valid[4])), 16).Clear();
                    break;
                default:
                    valid.AsSpan(32 + (24 * Next(pcg, valid[4])), 16).CopyTo(payload.AsSpan(32 + (24 * Next(pcg, valid[4]))));
                    break;
            }
        }

        if (Next(pcg, 8) == 0)
        {
            Array.Resize(ref payload, Next(pcg, payload.Length + 4));
        }

        return payload;
    }

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    private static long U32(byte[] p, int offset) => p[offset] + (256L * p[offset + 1]) + (65_536L * p[offset + 2]) + (16_777_216L * p[offset + 3]);

    // A second reader, from the note's table and order: the place in _checks of the first one that fails, or 0.
    private static int FirstFailure(byte[] p)
    {
        if (p.Length < 32)
        {
            return 1;
        }

        long pages = U32(p, 4);
        long regions = U32(p, 8);
        long tags = U32(p, 12);
        bool[] failed =
        [
            p[0] == 0 && p[1] == 0,
            p[0] > 1 || p[1] != 0,
            p[2] != 0 || p[3] != 0,
            pages is < 1 or > 64,
            regions is < 1 or > 65_535,
            tags > 4_096,
            p.Length != 32 + (24 * pages) + (64 * regions) + (16 * tags) + U32(p, 16),
            p[20..32].Any(b => b != 0),
        ];
        int first = Array.IndexOf(failed, true);
        if (first >= 0)
        {
            return first + 2;
        }

        string[] ids = [.. Enumerable.Range(0, (int)pages).Select(i => new Guid(p.AsSpan(32 + (24 * i), 16), bigEndian: true).ToString())];
        for (int i = 0; i < ids.Length; i++)
        {
            bool[] broken =
            [
                ids[i] == AtlasPayloadBuilder.NoId,
                ids[i] is not (PageA or PageB or PageC),
                Array.IndexOf(ids, ids[i]) < i,
                U32(p, 48 + (24 * i)) is < 1 or > 16_384,
                U32(p, 52 + (24 * i)) is < 1 or > 16_384,
            ];
            first = Array.IndexOf(broken, true);
            if (first >= 0)
            {
                return first + 10;
            }
        }

        return 0;
    }
}
