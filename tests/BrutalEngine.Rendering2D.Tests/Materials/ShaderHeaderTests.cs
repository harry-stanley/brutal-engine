using System;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>The header of a cooked shader (docs/design/asset-pipeline.md, section 3).</summary>
public sealed class ShaderHeaderTests
{
    private const ulong Seed = 0x5EED_0974;

    private static readonly byte[] _longCode = [.. ShaderPayloadBuilder.ShortestCode, .. new byte[39_980]];

    // The payloads that are damaged at random and read over and over; "long" is only read once, for its size.
    private static readonly string[] _payloads =
        ["smallest", "smallest, row-major", "example", "compute", "no strings", "largest", "largest, row-major"];

    // The checks in the issue's order, from 1 on: the error's kind and the field its message starts with.
    private static readonly (ErrorKind Kind, string Field)[] _checks =
    [
        default,
        (ErrorKind.InvalidData, "length"),
        (ErrorKind.InvalidData, "Version"),
        (ErrorKind.Unsupported, "Version"),
        (ErrorKind.InvalidData, "Flags"),
        (ErrorKind.InvalidData, "EntryPointCount"),
        (ErrorKind.InvalidData, "BindingCount"),
        (ErrorKind.InvalidData, "VertexInputCount"),
        (ErrorKind.InvalidData, "PushConstantSize"),
        (ErrorKind.InvalidData, "PushConstantStages"),
        (ErrorKind.InvalidData, "MatrixLayout"),
        (ErrorKind.InvalidData, "Reserved"),
        (ErrorKind.InvalidData, "StringTableOffset"),
        (ErrorKind.InvalidData, "StringTableLength"),
        (ErrorKind.InvalidData, "CompilerTagLength"),
        (ErrorKind.InvalidData, "CompilerTag,"),
    ];

    /// <summary>A payload, its length, a number of string bytes or null to keep it, and the message.</summary>
    public static TheoryData<string, int, uint?, string> WrongLengths
    {
        get
        {
            TheoryData<string, int, uint?, string> rows = new()
            {
                { "smallest", 48, null, "StringTableLength 12 from StringTableOffset 92 ends at 104, expected 48, the payload's length" },
                { "smallest", 103, null, "StringTableLength 12 from StringTableOffset 92 ends at 104, expected 103, the payload's length" },
                { "smallest", 105, null, "StringTableLength 12 from StringTableOffset 92 ends at 104, expected 105, the payload's length" },
                { "no strings", 93, null, "StringTableLength 0 from StringTableOffset 92 ends at 92, expected 93, the payload's length" },
                { "largest", 6407, null, "StringTableLength 1176 from StringTableOffset 5232 ends at 6408, expected 6407, the payload's length" },

                // In 32 bits this end is 91, the payload's length.
                { "smallest", 91, 0xFFFF_FFFF, "StringTableLength 4294967295 from StringTableOffset 92 ends at 4294967387, expected 91, the payload's length" },
            };
            for (int length = 0; length < 48; length++)
            {
                rows.Add("smallest", length, null, $"length {length}, shorter than the 48-byte header");
            }

            return rows;
        }
    }

    [Fact]
    public void Builder_MatchesTheNotesTables()
    {
        // Written byte by byte from the note's tables, so every offset and the byte order are pinned.
        byte[] payload =
        [
            0x01, 0x00, 0x00, 0x00,                          // Version 1, Flags
            0x02, 0x00, 0x01, 0x00, 0x01, 0x00,              // 2 entry points, 1 binding, 1 vertex input
            0x10, 0x00, 0x03, 0x00,                          // PushConstantSize 16, for vertex and fragment
            0x01, 0x00,                                      // MatrixLayout row-major
            0xA4, 0x00, 0x00, 0x00, 0x13, 0x00, 0x00, 0x00,  // the string table: 19 bytes at 164
            0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, // SourceHash
            0x00, 0x00, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00,  // CompilerTag: 8 bytes at 0; Reserved

            0x01, 0x00, 0, 0, 0, 0, 0, 0,                    // a vertex entry point without a thread group
            0x08, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,  // its name: 2 bytes at 8
            0x7C, 0x00, 0x00, 0x00, 0x14, 0x00, 0x00, 0x00,  // its code: 20 bytes at 124
            0x02, 0x00, 0, 0, 0, 0, 0, 0,                    // a fragment entry point
            0x0A, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,
            0x90, 0x00, 0x00, 0x00, 0x14, 0x00, 0x00, 0x00,  // its code: 20 bytes at 144

            0x01, 0x00, 0x02, 0x00, 0x03, 0x00, 0x01, 0x00,  // set 1, binding 2: one sampled texture
            0x02, 0x00, 0x05, 0x00, 0x0C, 0x00, 0x00, 0x00,  // for the fragment stage; its name: 5 bytes at 12

            0x05, 0x00, 0x01, 0x00,                          // location 5, two floats
            0x11, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00,  // its name: 2 bytes at 17

            0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
            0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
            .. "v2026.21vsfsnoiseuv"u8,
        ];

        Assert.Equal(Convert.ToHexStringLower(payload), Convert.ToHexStringLower(Payload("example").Build()));
    }

    [Fact]
    public void Builder_ThrowsForWhatItCantWrite()
    {
        // A length's field counts bytes, not characters: 65,535 of them fit, one more doesn't.
        Assert.Equal(92 + 65_535 + 4, new ShaderPayloadBuilder { CompilerTag = "a" + new string('\u00E9', 32_767) }.Build().Length);
        Assert.Throws<OverflowException>(() => new ShaderPayloadBuilder { CompilerTag = new string('\u00E9', 32_768) }.Build());

        Assert.Throws<EncoderFallbackException>(() => new ShaderPayloadBuilder { CompilerTag = "\uD800" }.Build());
        Assert.Throws<InvalidOperationException>(() => new ShaderPayloadBuilder { SourceHash = new byte[15] }.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => ShaderPayloadBuilder.Replace(new byte[4], 0, 2, 0x1_0000));
    }

    // The offsets by hand: 48, 24 bytes for each entry point, 16 for each binding, 12 for each vertex input, then the code.
    [Theory]
    [InlineData("smallest", 1, 0, 0, 0, ShaderStages.None, false, 92, 12)]
    [InlineData("smallest, row-major", 1, 0, 0, 0, ShaderStages.None, true, 92, 12)]
    [InlineData("example", 2, 1, 1, 16, ShaderStages.Vertex | ShaderStages.Fragment, true, 164, 19)]
    [InlineData("compute", 1, 0, 0, 4, ShaderStages.Compute, false, 100, 4)]
    [InlineData("no strings", 1, 0, 0, 0, ShaderStages.None, false, 92, 0)]
    [InlineData("long", 2, 0, 0, 0, ShaderStages.None, false, 80_096, 80_008)] // both above 65,535
    [InlineData("largest", 16, 256, 32, 256, ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, false, 5232, 1176)]
    [InlineData("largest, row-major", 16, 256, 32, 256, ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute, true, 5232, 1176)]
    public void Read_ValidPayload_ReturnsEveryField(
        string name, int entryPoints, int bindings, int vertexInputs, int pushConstantSize, ShaderStages stages, bool isRowMajor, int stringOffset, int stringLength)
    {
        byte[] payload = Payload(name).Build();
        Assert.Equal(stringOffset + stringLength, payload.Length);

        ShaderHeader expected = new()
        {
            EntryPointCount = entryPoints,
            BindingCount = bindings,
            VertexInputCount = vertexInputs,
            PushConstantSize = pushConstantSize,
            PushConstantStages = stages,
            IsRowMajor = isRowMajor,
            StringTableOffset = stringOffset,
            StringTableLength = stringLength,
        };
        Assert.Equal(expected, ShaderHeader.Read(payload).Value);
    }

    // Each row changes fields of the smallest payload, whose string table is 12 bytes at 92: offset, size and new value.
    [Theory]
    // The code ends at 92, so this is a gap. The note allows none, but only the entry points' table tells where the code ends:
    // whoever reads that table refuses it.
    [InlineData(new uint[] { 16, 4, 96, 20, 4, 8 }, 96, 8)]
    [InlineData(new uint[] { 40, 4, 4 }, 92, 12)] // the tag up to the table's end
    [InlineData(new uint[] { 44, 2, 12 }, 92, 12)] // the tag is the whole table
    [InlineData(new uint[] { 44, 2, 0, 92, 1, 0xFF }, 92, 12)] // an empty tag, before a byte that isn't UTF-8
    [InlineData(new uint[] { 40, 4, 12, 44, 2, 0 }, 92, 12)] // an empty tag at the table's end
    [InlineData(new uint[] { 40, 4, 1, 44, 2, 2, 92, 4, 0xFF_A9C3_FF }, 92, 12)] // U+00E9 between two bytes that aren't UTF-8
    [InlineData(new uint[] { 92, 3, 0xAC82E2 }, 92, 12)] // U+20AC, 3 bytes
    [InlineData(new uint[] { 92, 4, 0x80989FF0 }, 92, 12)] // U+1F600, 4 bytes
    public void Read_ValidPlaces(uint[] changes, int stringOffset, int stringLength)
    {
        ShaderHeader header = ShaderHeader.Read(Broken("smallest", changes)).Value;

        Assert.Equal((stringOffset, stringLength), (header.StringTableOffset, header.StringTableLength));
    }

    // Each row changes fields: offset, size and new value.
    [Theory]
    [InlineData("smallest", new uint[] { 0, 2, 0 }, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData("smallest", new uint[] { 0, 2, 2 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("smallest", new uint[] { 0, 2, 257 }, ErrorKind.Unsupported, "Version 257, newer than this engine reads (1)")]
    [InlineData("smallest", new uint[] { 0, 2, 65_535 }, ErrorKind.Unsupported, "Version 65535, newer than this engine reads (1)")]
    [InlineData("smallest", new uint[] { 2, 2, 1 }, ErrorKind.InvalidData, "Flags 0x0001, expected 0")]
    [InlineData("smallest", new uint[] { 2, 2, 0x8000 }, ErrorKind.InvalidData, "Flags 0x8000, expected 0")]
    [InlineData("smallest", new uint[] { 4, 2, 0 }, ErrorKind.InvalidData, "EntryPointCount 0, expected 1 to 16")]
    [InlineData("largest", new uint[] { 4, 2, 17 }, ErrorKind.InvalidData, "EntryPointCount 17, expected 1 to 16")]
    [InlineData("smallest", new uint[] { 4, 2, 257 }, ErrorKind.InvalidData, "EntryPointCount 257, expected 1 to 16")]
    [InlineData("largest", new uint[] { 6, 2, 257 }, ErrorKind.InvalidData, "BindingCount 257, expected 0 to 256")]
    [InlineData("smallest", new uint[] { 6, 2, 65_535 }, ErrorKind.InvalidData, "BindingCount 65535, expected 0 to 256")]
    [InlineData("largest", new uint[] { 8, 2, 33 }, ErrorKind.InvalidData, "VertexInputCount 33, expected 0 to 32")]
    [InlineData("smallest", new uint[] { 8, 2, 256 }, ErrorKind.InvalidData, "VertexInputCount 256, expected 0 to 32")]
    [InlineData("compute", new uint[] { 10, 2, 2 }, ErrorKind.InvalidData, "PushConstantSize 2, expected a multiple of 4 from 0 to 256")]
    [InlineData("compute", new uint[] { 10, 2, 255 }, ErrorKind.InvalidData, "PushConstantSize 255, expected a multiple of 4 from 0 to 256")]
    [InlineData("largest", new uint[] { 10, 2, 260 }, ErrorKind.InvalidData, "PushConstantSize 260, expected a multiple of 4 from 0 to 256")]
    [InlineData("compute", new uint[] { 12, 2, 8 }, ErrorKind.InvalidData, "PushConstantStages 0x0008, expected only the bits 1 (vertex), 2 (fragment) and 4 (compute)")]
    [InlineData("compute", new uint[] { 12, 2, 0x8004 }, ErrorKind.InvalidData, "PushConstantStages 0x8004, expected only the bits 1 (vertex), 2 (fragment) and 4 (compute)")]
    [InlineData("smallest", new uint[] { 12, 2, 1 }, ErrorKind.InvalidData, "PushConstantStages 0x0001, expected 0 for a PushConstantSize of 0")]
    [InlineData("largest", new uint[] { 10, 2, 0 }, ErrorKind.InvalidData, "PushConstantStages 0x0007, expected 0 for a PushConstantSize of 0")]
    [InlineData("smallest", new uint[] { 10, 2, 4 }, ErrorKind.InvalidData, "PushConstantStages 0, expected a stage for a PushConstantSize of 4")]
    [InlineData("largest", new uint[] { 12, 2, 0 }, ErrorKind.InvalidData, "PushConstantStages 0, expected a stage for a PushConstantSize of 256")]
    [InlineData("smallest", new uint[] { 14, 2, 2 }, ErrorKind.InvalidData, "MatrixLayout 2, expected 0 (column-major) or 1 (row-major)")]
    [InlineData("smallest", new uint[] { 14, 2, 256 }, ErrorKind.InvalidData, "MatrixLayout 256, expected 0 (column-major) or 1 (row-major)")]
    [InlineData("smallest", new uint[] { 46, 2, 1 }, ErrorKind.InvalidData, "Reserved 0x0001, expected 0")]
    [InlineData("smallest", new uint[] { 46, 2, 0x8000 }, ErrorKind.InvalidData, "Reserved 0x8000, expected 0")]
    // The table's end stays right in the rows that only move its start.
    [InlineData("smallest", new uint[] { 16, 4, 88, 20, 4, 16 }, ErrorKind.InvalidData, "StringTableOffset 88, expected a multiple of 4 from 92 up, after 1 entry points with 20 bytes of code each, 0 bindings and 0 vertex inputs")]
    [InlineData("example", new uint[] { 16, 4, 160, 20, 4, 23 }, ErrorKind.InvalidData, "StringTableOffset 160, expected a multiple of 4 from 164 up, after 2 entry points with 20 bytes of code each, 1 bindings and 1 vertex inputs")]
    [InlineData("largest", new uint[] { 16, 4, 5228, 20, 4, 1180 }, ErrorKind.InvalidData, "StringTableOffset 5228, expected a multiple of 4 from 5232 up, after 16 entry points with 20 bytes of code each, 256 bindings and 32 vertex inputs")]
    [InlineData("smallest", new uint[] { 16, 4, 94, 20, 4, 10 }, ErrorKind.InvalidData, "StringTableOffset 94, expected a multiple of 4 from 92 up, after 1 entry points with 20 bytes of code each, 0 bindings and 0 vertex inputs")]
    // The largest offsets and lengths, alone and together. 0xFFFFFFFC is the largest offset that is a multiple of 4.
    [InlineData("smallest", new uint[] { 16, 4, 0xFFFF_FFFF }, ErrorKind.InvalidData, "StringTableOffset 4294967295, expected a multiple of 4 from 92 up, after 1 entry points with 20 bytes of code each, 0 bindings and 0 vertex inputs")]
    [InlineData("smallest", new uint[] { 16, 4, 0xFFFF_FFFC }, ErrorKind.InvalidData, "StringTableLength 12 from StringTableOffset 4294967292 ends at 4294967304, expected 104, the payload's length")]
    [InlineData("smallest", new uint[] { 20, 4, 0xFFFF_FFFF }, ErrorKind.InvalidData, "StringTableLength 4294967295 from StringTableOffset 92 ends at 4294967387, expected 104, the payload's length")]
    [InlineData("smallest", new uint[] { 16, 4, 0xFFFF_FFFF, 20, 4, 0xFFFF_FFFF }, ErrorKind.InvalidData, "StringTableOffset 4294967295, expected a multiple of 4 from 92 up, after 1 entry points with 20 bytes of code each, 0 bindings and 0 vertex inputs")]
    [InlineData("smallest", new uint[] { 16, 4, 0xFFFF_FFFC, 20, 4, 0xFFFF_FFFF }, ErrorKind.InvalidData, "StringTableLength 4294967295 from StringTableOffset 4294967292 ends at 8589934587, expected 104, the payload's length")]
    // In 32 bits this end is 104, the payload's length.
    [InlineData("smallest", new uint[] { 16, 4, 0xFFFF_FFFC, 20, 4, 108 }, ErrorKind.InvalidData, "StringTableLength 108 from StringTableOffset 4294967292 ends at 4294967400, expected 104, the payload's length")]
    [InlineData("smallest", new uint[] { 40, 4, 5 }, ErrorKind.InvalidData, "CompilerTagLength 8 from CompilerTagOffset 5 ends at 13, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 44, 2, 13 }, ErrorKind.InvalidData, "CompilerTagLength 13 from CompilerTagOffset 0 ends at 13, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 44, 2, 0x0108 }, ErrorKind.InvalidData, "CompilerTagLength 264 from CompilerTagOffset 0 ends at 264, expected at most 12, the StringTableLength")]
    [InlineData("no strings", new uint[] { 44, 2, 1 }, ErrorKind.InvalidData, "CompilerTagLength 1 from CompilerTagOffset 0 ends at 1, expected at most 0, the StringTableLength")]
    [InlineData("smallest", new uint[] { 40, 4, 13, 44, 2, 0 }, ErrorKind.InvalidData, "CompilerTagLength 0 from CompilerTagOffset 13 ends at 13, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 44, 2, 0xFFFF }, ErrorKind.InvalidData, "CompilerTagLength 65535 from CompilerTagOffset 0 ends at 65535, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 40, 4, 0xFFFF_FFFF, 44, 2, 0xFFFF }, ErrorKind.InvalidData, "CompilerTagLength 65535 from CompilerTagOffset 4294967295 ends at 4295032830, expected at most 12, the StringTableLength")]
    // In 32 bits this end is 7, inside the table; and the next offset is -1 as a signed number.
    [InlineData("smallest", new uint[] { 40, 4, 0xFFFF_FFFF }, ErrorKind.InvalidData, "CompilerTagLength 8 from CompilerTagOffset 4294967295 ends at 4294967303, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 40, 4, 0xFFFF_FFFF, 44, 2, 0 }, ErrorKind.InvalidData, "CompilerTagLength 0 from CompilerTagOffset 4294967295 ends at 4294967295, expected at most 12, the StringTableLength")]
    [InlineData("smallest", new uint[] { 92, 1, 0xFF }, ErrorKind.InvalidData, "CompilerTag, 8 bytes from 0 in the string table, expected valid UTF-8")]
    [InlineData("smallest", new uint[] { 99, 2, 0xA9C3 }, ErrorKind.InvalidData, "CompilerTag, 8 bytes from 0 in the string table, expected valid UTF-8")] // cut inside U+00E9
    [InlineData("smallest", new uint[] { 40, 4, 1, 44, 2, 3, 95, 1, 0x80 }, ErrorKind.InvalidData, "CompilerTag, 3 bytes from 1 in the string table, expected valid UTF-8")]
    [InlineData("smallest", new uint[] { 92, 2, 0x80C0 }, ErrorKind.InvalidData, "CompilerTag, 8 bytes from 0 in the string table, expected valid UTF-8")] // U+0000 in 2 bytes
    [InlineData("smallest", new uint[] { 92, 3, 0x80A0ED }, ErrorKind.InvalidData, "CompilerTag, 8 bytes from 0 in the string table, expected valid UTF-8")] // U+D800, a surrogate
    [InlineData("smallest", new uint[] { 92, 4, 0x808090F4 }, ErrorKind.InvalidData, "CompilerTag, 8 bytes from 0 in the string table, expected valid UTF-8")] // U+110000
    public void Read_BrokenField_NamesIt(string name, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(name, changes));

    // Each check with the one after it, both broken; -1 keeps the length.
    [Theory]
    [InlineData(47, new uint[] { 0, 2, 2 }, ErrorKind.InvalidData, "length 47, shorter than the 48-byte header")]
    [InlineData(-1, new uint[] { 0, 2, 0, 2, 2, 1 }, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData(-1, new uint[] { 0, 2, 2, 2, 2, 1 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData(-1, new uint[] { 2, 2, 1, 4, 2, 0 }, ErrorKind.InvalidData, "Flags 0x0001, expected 0")]
    [InlineData(-1, new uint[] { 4, 2, 0, 6, 2, 257 }, ErrorKind.InvalidData, "EntryPointCount 0, expected 1 to 16")]
    [InlineData(-1, new uint[] { 6, 2, 257, 8, 2, 33 }, ErrorKind.InvalidData, "BindingCount 257, expected 0 to 256")]
    [InlineData(-1, new uint[] { 8, 2, 33, 10, 2, 2 }, ErrorKind.InvalidData, "VertexInputCount 33, expected 0 to 32")]
    [InlineData(-1, new uint[] { 10, 2, 2, 12, 2, 8 }, ErrorKind.InvalidData, "PushConstantSize 2, expected a multiple of 4 from 0 to 256")]
    [InlineData(-1, new uint[] { 12, 2, 9 }, ErrorKind.InvalidData, "PushConstantStages 0x0009, expected only the bits 1 (vertex), 2 (fragment) and 4 (compute)")]
    [InlineData(-1, new uint[] { 12, 2, 1, 14, 2, 2 }, ErrorKind.InvalidData, "PushConstantStages 0x0001, expected 0 for a PushConstantSize of 0")]
    [InlineData(-1, new uint[] { 14, 2, 2, 46, 2, 1 }, ErrorKind.InvalidData, "MatrixLayout 2, expected 0 (column-major) or 1 (row-major)")]
    [InlineData(-1, new uint[] { 46, 2, 1, 16, 4, 94 }, ErrorKind.InvalidData, "Reserved 0x0001, expected 0")]
    [InlineData(-1, new uint[] { 16, 4, 94 }, ErrorKind.InvalidData, "StringTableOffset 94, expected a multiple of 4 from 92 up, after 1 entry points with 20 bytes of code each, 0 bindings and 0 vertex inputs")]
    [InlineData(105, new uint[] { 44, 2, 14 }, ErrorKind.InvalidData, "StringTableLength 12 from StringTableOffset 92 ends at 104, expected 105, the payload's length")]
    [InlineData(-1, new uint[] { 44, 2, 13, 92, 1, 0xFF }, ErrorKind.InvalidData, "CompilerTagLength 13 from CompilerTagOffset 0 ends at 13, expected at most 12, the StringTableLength")]
    public void Read_FirstBrokenFieldWins(int length, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken("smallest", changes, length));

    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void Read_WrongLength_Fails(string name, int length, uint? stringLength, string message) =>
        AssertFails(ErrorKind.InvalidData, message, Broken(name, stringLength is { } value ? [20, 4, value] : [], length));

    // The other payloads' tags are 8 bytes or fewer, near the table's start.
    [Theory]
    [InlineData(0, 65_535)]
    [InlineData(300, 300)]
    public void Read_LongTag_IsCheckedWhole(int offset, int length)
    {
        byte[] payload = new ShaderPayloadBuilder { CompilerTag = new string('a', offset + length) }.Build();
        ShaderPayloadBuilder.Replace(payload, 40, 4, (uint)offset);
        ShaderPayloadBuilder.Replace(payload, 44, 2, (uint)length);

        // The bytes beside the tag aren't its own.
        payload[92 + offset + length] = 0xFF;
        if (offset > 0)
        {
            payload[92 + offset - 1] = 0xFF;
        }

        Assert.True(ShaderHeader.Read(payload).IsSuccess);
        foreach (int place in new[] { 0, length - 1 })
        {
            byte[] broken = [.. payload];
            broken[92 + offset + place] = 0xFF;
            AssertFails(ErrorKind.InvalidData, $"CompilerTag, {length} bytes from {offset} in the string table, expected valid UTF-8", broken);
        }
    }

    [Fact]
    public void Read_AnyBytes_NeverThrows()
    {
        byte[][] valid = [.. _payloads.Select(name => Payload(name).Build())];
        int[] reached = new int[_checks.Length];
        for (uint stream = 0; stream < 20_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = stream % 5 == 0 ? Random(pcg) : Damaged(valid[Next(pcg, valid.Length)], pcg);
            int check = FirstFailure(payload);
            reached[check]++;

            Result<ShaderHeader> read = ShaderHeader.Read(payload);

            bool same = check == 0
                ? read.TryGetValue(out ShaderHeader header) && header == Fields(payload)
                : read.TryGetError(out EngineError error) && error.Kind == _checks[check].Kind
                    && error.Message.StartsWith($"shader payload: {_checks[check].Field} ", StringComparison.Ordinal);
            if (!same)
            {
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): expected check {check}, got {read} for {Convert.ToHexStringLower(payload)}");
            }
        }

        // Valid payloads and every check, each a number of times.
        string reach = string.Join(", ", reached);
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Min() >= 20, reach);
    }

    [Fact]
    public void Read_DoesNotAllocate()
    {
        byte[][] payloads = [.. _payloads.Select(name => Payload(name).Build())];

        // Warm up, so first-use runtime work stays out of the window.
        long bytes = ReadAll(payloads);
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            bytes += ReadAll(payloads);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1_001 * (12 + 12 + 19 + 4 + 0 + 1176 + 1176), bytes);

        static long ReadAll(byte[][] payloads)
        {
            long bytes = 0;
            foreach (byte[] payload in payloads)
            {
                bytes += ShaderHeader.Read(payload).Value.StringTableLength;
            }

            return bytes;
        }
    }

    private static ShaderPayloadBuilder Payload(string name) => name switch
    {
        "smallest" => new(),
        "smallest, row-major" => new() { MatrixLayout = 1 },
        "example" => new()
        {
            PushConstantSize = 16,
            PushConstantStages = 3,
            MatrixLayout = 1,
            EntryPoints = [("vs", 1, 0, 0, 0, ShaderPayloadBuilder.ShortestCode), ("fs", 2, 0, 0, 0, ShaderPayloadBuilder.ShortestCode)],
            Bindings = [("noise", 1, 2, 3, 1, 2)],
            VertexInputs = [("uv", 5, 1)],
        },

        // Two words more code than the shortest, and a tag that isn't ASCII.
        "compute" => new()
        {
            PushConstantSize = 4,
            PushConstantStages = 4,
            CompilerTag = "\u00E9",
            EntryPoints = [("cs", 4, 8, 4, 1, [.. ShaderPayloadBuilder.ShortestCode, 0, 0, 2, 0, 1, 0, 0, 0])],
        },
        "no strings" => new() { SourceHash = new byte[16], CompilerTag = "", EntryPoints = [("", 2, 0, 0, 0, ShaderPayloadBuilder.ShortestCode)] },
        "long" => new()
        {
            EntryPoints = [(new string('v', 40_000), 1, 0, 0, 0, _longCode), (new string('f', 40_000), 2, 0, 0, 0, _longCode)],
        },
        "largest" => Largest(0),
        "largest, row-major" => Largest(1),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such payload."),
    };

    // 1,176 bytes of strings: the tag's 8, 16 names of 3, 256 of 4 and 32 of 3.
    private static ShaderPayloadBuilder Largest(ushort matrixLayout) => new()
    {
        PushConstantSize = 256,
        PushConstantStages = 7,
        MatrixLayout = matrixLayout,
        EntryPoints = [.. Enumerable.Range(10, 16).Select(i => ($"e{i}", (ushort)(i == 10 ? 1 : 2), (ushort)0, (ushort)0, (ushort)0, ShaderPayloadBuilder.ShortestCode))],
        Bindings = [.. Enumerable.Range(100, 256).Select(i => ($"b{i}", (ushort)0, (ushort)(i - 100), (byte)0, (ushort)1, (ushort)1))],
        VertexInputs = [.. Enumerable.Range(10, 32).Select(i => ($"i{i}", (ushort)(i - 10), (byte)0))],
    };

    // The changes are an offset, a size and a value each. A length cuts the payload or adds zeros; -1 keeps it.
    private static byte[] Broken(string name, uint[] changes, int length = -1)
    {
        byte[] payload = Payload(name).Build();
        for (int i = 0; i < changes.Length; i += 3)
        {
            ShaderPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        if (length >= 0)
        {
            Array.Resize(ref payload, length);
        }

        return payload;
    }

    private static void AssertFails(ErrorKind kind, string message, byte[] payload)
    {
        Result<ShaderHeader> read = ShaderHeader.Read(payload);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((kind, "shader payload: " + message), (read.Error.Kind, read.Error.Message));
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

    // One to three bytes changed, mostly in the header, half of them to a small number; one time in four the length too.
    private static byte[] Damaged(byte[] valid, PCG pcg)
    {
        byte[] payload = [.. valid];
        for (int i = Next(pcg, 3); i >= 0; i--)
        {
            int offset = Next(pcg, Next(pcg, 3) == 0 ? payload.Length : 48);
            payload[offset] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 4 : 256);
        }

        if (Next(pcg, 4) == 0)
        {
            Array.Resize(ref payload, Next(pcg, payload.Length + 4));
        }

        return payload;
    }

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    // A second reader, from the note's table and the issue's order: the place in _checks of the first one that fails, or 0.
    private static int FirstFailure(byte[] p)
    {
        if (p.Length < 48)
        {
            return 1;
        }

        int size = U16(p, 10);
        int stages = U16(p, 12);
        long tables = 48L + (24 * U16(p, 4)) + (16 * U16(p, 6)) + (12 * U16(p, 8));
        bool[] failed =
        [
            U16(p, 0) == 0,
            U16(p, 0) > 1,
            U16(p, 2) != 0,
            U16(p, 4) is < 1 or > 16,
            U16(p, 6) > 256,
            U16(p, 8) > 32,
            !Enumerable.Range(0, 65).Any(words => size == 4 * words),
            stages > 7 || (size == 0 ? stages != 0 : stages == 0),
            U16(p, 14) is not (0 or 1),
            U16(p, 46) != 0,
            U32(p, 16) % 4 != 0 || U32(p, 16) < tables + (20 * U16(p, 4)),
            U32(p, 16) + U32(p, 20) != p.Length,
            U32(p, 40) + U16(p, 44) > U32(p, 20),
        ];
        int first = Array.IndexOf(failed, true);
        if (first >= 0)
        {
            return first + 2;
        }

        // A decoder replaces what isn't UTF-8, so the bytes don't come back.
        byte[] tag = p[(int)(U32(p, 16) + U32(p, 40))..][..U16(p, 44)];
        return Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(tag)).SequenceEqual(tag) ? 0 : 15;
    }

    // The fields of a valid header, read a second time.
    private static ShaderHeader Fields(byte[] p) => new()
    {
        EntryPointCount = U16(p, 4),
        BindingCount = U16(p, 6),
        VertexInputCount = U16(p, 8),
        PushConstantSize = U16(p, 10),
        PushConstantStages = (ShaderStages)U16(p, 12),
        IsRowMajor = U16(p, 14) == 1,
        StringTableOffset = (int)U32(p, 16),
        StringTableLength = (int)U32(p, 20),
    };

    private static int U16(byte[] p, int at) => p[at] + (256 * p[at + 1]);

    private static long U32(byte[] p, int at) => U16(p, at) + (65_536L * U16(p, at + 2));
}
