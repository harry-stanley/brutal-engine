using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Materials.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>What a cooked shader contains, behind its header (docs/design/asset-pipeline.md, section 3).</summary>
public sealed class ShaderPayloadTests
{
    private const ulong Seed = 0x5EED_1042;
    private const string All = "all stages";
    private const string Utf8Problem = "in the string table, expected valid UTF-8";

    /// <summary>A name's bytes in hex, and what is wrong with it, or null. {0} is the place of the name's record.</summary>
    public static TheoryData<string, string?> NameBytes => new()
    {
        { "61", null },
        { Hex("a", 256), null },
        { Hex("\u00E9", 128), null }, // 256 bytes
        { "f09f9880e282ac", null }, // U+1F600 and U+20AC
        { "2065cc8120", null }, // kept as it is: spaces around U+0065 and U+0301, not composed
        { "", "{0}.nameLength 0, expected 1 to 256" },
        { Hex("a", 257), "{0}.nameLength 257, expected 1 to 256" },
        { Hex("\u00E9", 129), "{0}.nameLength 258, expected 1 to 256" },
        { "ff", "{0}.name, 1 bytes from 10 " + Utf8Problem },
        { "61c3", "{0}.name, 2 bytes from 10 " + Utf8Problem }, // cut inside U+00E9
        { "a961", "{0}.name, 2 bytes from 10 " + Utf8Problem }, // starts inside it
        { "c080", "{0}.name, 2 bytes from 10 " + Utf8Problem }, // U+0000 in 2 bytes
        { "e08080", "{0}.name, 3 bytes from 10 " + Utf8Problem }, // and in 3
        { "eda080", "{0}.name, 3 bytes from 10 " + Utf8Problem }, // U+D800, a surrogate
        { Hex("a", 255) + "ff", "{0}.name, 256 bytes from 10 " + Utf8Problem },
        { "00", "{0}.name '\\u0000' has U+0000 at byte 0, expected none" },
        { "c3a900", "{0}.name '\u00E9\\u0000' has U+0000 at byte 2, expected none" },
        { Hex("a", 255) + "00", "{0}.name '" + new string('a', 64) + "...' has U+0000 at byte 255, expected none" },
    };

    // What is read is compared with what the builder was given, and each code with the payload's bytes at its place.
    [Theory]
    [InlineData("smallest", 104)]
    [InlineData(All, 312)]
    [InlineData("largest", 83_544)]
    [InlineData("far", 135_685)]
    [InlineData("same names", 224)]
    public void Read_ValidPayload(string name, int length)
    {
        ShaderPayloadBuilder expected = Payload(name);
        byte[] payload = expected.Build();
        byte[] original = [.. payload];
        Assert.Equal(length, payload.Length);

        ShaderPayload read = ShaderPayload.Read(payload).Value;

        // The result has nothing of the payload.
        Array.Fill(payload, (byte)0xFF);
        AssertContent(expected, original, read);
    }

    // The offsets and lengths by hand: the tables end at 48 + 3 x 24 + 3 x 16 + 3 x 12 = 204.
    [Fact]
    public void Code_IsWhereThePayloadHasIt() =>
        Assert.Equal([new(204, 20), new(224, 28), new(252, 24)], ShaderPayload.Read(Payload(All).Build()).Value.Code);

    [Fact]
    public void RealSpirV_IsAccepted()
    {
        byte[] vertex = Embedded("sprite2d.vertexMain.spv");
        byte[] fragment = Embedded("sprite2d.fragmentMain.spv");
        ShaderPayloadBuilder expected = new() { EntryPoints = [("vertexMain", 1, 0, 0, 0, vertex), ("fragmentMain", 2, 0, 0, 0, fragment)] };
        byte[] payload = expected.Build();

        ShaderPayload read = ShaderPayload.Read(payload).Value;

        AssertContent(expected, payload, read);
        Assert.Equal([new(96, vertex.Length), new(96 + vertex.Length, fragment.Length)], read.Code);

        static byte[] Embedded(string name)
        {
            using Stream stream = typeof(ShaderPayload).Assembly.GetManifestResourceStream("BrutalEngine.Rendering2D.Shaders." + name)!;
            byte[] code = new byte[stream.Length];
            stream.ReadExactly(code);
            return code;
        }
    }

    // Each row changes one field, in a place of the first, a middle and the last record: offset, size and new value.
    [Theory]
    [InlineData(All, new uint[] { 48, 2, 0 }, "entryPoints[0].stage 0x0000, expected 1 (vertex), 2 (fragment) or 4 (compute)")]
    [InlineData(All, new uint[] { 72, 2, 3 }, "entryPoints[1].stage 0x0003, expected 1 (vertex), 2 (fragment) or 4 (compute)")]
    [InlineData(All, new uint[] { 96, 2, 8 }, "entryPoints[2].stage 0x0008, expected 1 (vertex), 2 (fragment) or 4 (compute)")]
    [InlineData(All, new uint[] { 48, 2, 257 }, "entryPoints[0].stage 0x0101, expected 1 (vertex), 2 (fragment) or 4 (compute)")]
    [InlineData(All, new uint[] { 50, 2, 1 }, "entryPoints[0].threadGroupX 1, expected 0 for a stage other than compute")]
    [InlineData(All, new uint[] { 76, 2, 1 }, "entryPoints[1].threadGroupY 1, expected 0 for a stage other than compute")]
    [InlineData(All, new uint[] { 54, 2, 256 }, "entryPoints[0].threadGroupZ 256, expected 0 for a stage other than compute")]
    [InlineData(All, new uint[] { 98, 2, 0 }, "entryPoints[2].threadGroupX 0, expected at least 1 for compute")]
    [InlineData(All, new uint[] { 100, 2, 0 }, "entryPoints[2].threadGroupY 0, expected at least 1 for compute")]
    [InlineData(All, new uint[] { 102, 2, 0 }, "entryPoints[2].threadGroupZ 0, expected at least 1 for compute")]
    [InlineData("largest", new uint[] { 50, 2, 0 }, "entryPoints[0].threadGroupX 0, expected at least 1 for compute")]
    [InlineData(All, new uint[] { 80, 4, 8 }, "entryPoints[1].name 'vs' is also entryPoints[0]'s, expected another")]
    [InlineData(All, new uint[] { 104, 4, 8 }, "entryPoints[2].name 'vs' is also entryPoints[0]'s, expected another")]
    [InlineData(All, new uint[] { 104, 4, 10 }, "entryPoints[2].name 'fs' is also entryPoints[1]'s, expected another")]
    [InlineData(All, new uint[] { 62, 2, 1 }, "entryPoints[0].reserved at 14 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 86, 2, 256 }, "entryPoints[1].reserved at 14 is 0x0100, expected 0")]
    [InlineData(All, new uint[] { 110, 2, 0x8000 }, "entryPoints[2].reserved at 14 is 0x8000, expected 0")]
    [InlineData(All, new uint[] { 138, 2, 0 }, "bindings[1].binding 0, expected above 0, the binding of bindings[0] in the same set")]
    [InlineData(All, new uint[] { 152, 2, 0, 154, 2, 7 }, "bindings[2].binding 7, expected above 7, the binding of bindings[1] in the same set")]
    [InlineData(All, new uint[] { 152, 2, 0, 154, 2, 6 }, "bindings[2].binding 6, expected above 7, the binding of bindings[1] in the same set")]
    [InlineData(All, new uint[] { 120, 2, 1 }, "bindings[1].set 0, expected at least 1, the set of bindings[0]")]
    [InlineData(All, new uint[] { 136, 2, 2 }, "bindings[2].set 1, expected at least 2, the set of bindings[1]")]
    [InlineData(All, new uint[] { 124, 1, 6 }, "bindings[0].type 6, expected 0 to 5, a BindingType")]
    [InlineData(All, new uint[] { 140, 1, 255 }, "bindings[1].type 255, expected 0 to 5, a BindingType")]
    [InlineData(All, new uint[] { 156, 1, 6 }, "bindings[2].type 6, expected 0 to 5, a BindingType")]
    [InlineData(All, new uint[] { 124, 2, 257 }, "bindings[0].reserved at 5 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 141, 1, 128 }, "bindings[1].reserved at 5 is 0x0080, expected 0")]
    [InlineData(All, new uint[] { 157, 1, 1 }, "bindings[2].reserved at 5 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 126, 2, 0 }, "bindings[0].count 0, expected at least 1")]
    [InlineData(All, new uint[] { 142, 2, 0 }, "bindings[1].count 0, expected at least 1")]
    [InlineData(All, new uint[] { 158, 2, 0 }, "bindings[2].count 0, expected at least 1")]
    [InlineData(All, new uint[] { 128, 2, 0 }, "bindings[0].visibility 0x0000, expected at least one of the entry points' stages, 0x0007, and no other")]
    [InlineData(All, new uint[] { 144, 2, 9 }, "bindings[1].visibility 0x0009, expected at least one of the entry points' stages, 0x0007, and no other")]
    [InlineData(All, new uint[] { 160, 2, 256 }, "bindings[2].visibility 0x0100, expected at least one of the entry points' stages, 0x0007, and no other")]
    [InlineData("fragment", new uint[] { 80, 2, 1 }, "bindings[0].visibility 0x0001, expected at least one of the entry points' stages, 0x0002, and no other")]
    [InlineData("fragment", new uint[] { 96, 2, 6 }, "bindings[1].visibility 0x0006, expected at least one of the entry points' stages, 0x0002, and no other")]
    [InlineData(All, new uint[] { 180, 2, 0 }, "vertexInputs[1].location 0, expected above 0, the location of vertexInputs[0]")]
    [InlineData(All, new uint[] { 192, 2, 5 }, "vertexInputs[2].location 5, expected above 5, the location of vertexInputs[1]")]
    [InlineData(All, new uint[] { 192, 2, 4 }, "vertexInputs[2].location 4, expected above 5, the location of vertexInputs[1]")]
    [InlineData(All, new uint[] { 170, 1, 11 }, "vertexInputs[0].format 11, expected 0 to 10, a VertexFormat")]
    [InlineData(All, new uint[] { 182, 1, 255 }, "vertexInputs[1].format 255, expected 0 to 10, a VertexFormat")]
    [InlineData(All, new uint[] { 194, 1, 11 }, "vertexInputs[2].format 11, expected 0 to 10, a VertexFormat")]
    [InlineData(All, new uint[] { 170, 2, 256 }, "vertexInputs[0].reserved at 3 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 183, 1, 128 }, "vertexInputs[1].reserved at 3 is 0x0080, expected 0")]
    [InlineData(All, new uint[] { 195, 1, 1 }, "vertexInputs[2].reserved at 3 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 178, 2, 1 }, "vertexInputs[0].reserved at 10 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 190, 2, 256 }, "vertexInputs[1].reserved at 10 is 0x0100, expected 0")]
    [InlineData(All, new uint[] { 202, 2, 0x8000 }, "vertexInputs[2].reserved at 10 is 0x8000, expected 0")]
    [InlineData("no vertex", new uint[] { }, "VertexInputCount 2, expected 0 without a vertex entry point")]
    [InlineData("no vertex", new uint[] { 48, 2, 4, 50, 4, 0x1_0001, 54, 2, 1 }, "VertexInputCount 2, expected 0 without a vertex entry point")] // compute
    [InlineData("fragment", new uint[] { 10, 2, 4, 12, 2, 1 }, "PushConstantStages 0x0001, expected only the entry points' stages, 0x0002")]
    [InlineData("fragment", new uint[] { 10, 2, 4, 12, 2, 6 }, "PushConstantStages 0x0006, expected only the entry points' stages, 0x0002")]
    public void Read_BrokenField_Fails(string name, uint[] changes, string message) => AssertFails(message, Broken(name, changes));

    // Each check with the one after it, both broken, and the last check of a record with the first of the next.
    [Theory]
    [InlineData(All, new uint[] { 48, 2, 0, 50, 2, 1 }, "entryPoints[0].stage 0x0000, expected 1 (vertex), 2 (fragment) or 4 (compute)")]
    [InlineData(All, new uint[] { 50, 2, 1, 52, 2, 2 }, "entryPoints[0].threadGroupX 1, expected 0 for a stage other than compute")]
    [InlineData(All, new uint[] { 100, 2, 0, 102, 2, 0 }, "entryPoints[2].threadGroupY 0, expected at least 1 for compute")]
    [InlineData(All, new uint[] { 54, 2, 3, 60, 2, 0 }, "entryPoints[0].threadGroupZ 3, expected 0 for a stage other than compute")]
    [InlineData(All, new uint[] { 60, 2, 257, 56, 4, 36 }, "entryPoints[0].nameLength 257, expected 1 to 256")]
    [InlineData(All, new uint[] { 276, 2, 0xFF00, 56, 4, 0 }, "entryPoints[0].name, 2 bytes from 0 " + Utf8Problem, 0)]
    [InlineData(All, new uint[] { 276, 2, 0, 56, 4, 0, 62, 2, 1 }, "entryPoints[0].name '\\u0000\\u0000' has U+0000 at byte 0, expected none", 0)]
    [InlineData(All, new uint[] { 80, 4, 8, 86, 2, 1 }, "entryPoints[1].name 'vs' is also entryPoints[0]'s, expected another")]
    [InlineData(All, new uint[] { 62, 2, 1, 64, 4, 200 }, "entryPoints[0].reserved at 14 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 64, 4, 200, 68, 4, 18 }, "entryPoints[0].codeOffset 200, expected 204, the end of the tables")]
    [InlineData(All, new uint[] { 68, 4, 77 }, "entryPoints[0].codeLength 77, expected a multiple of 4 from 20 up")]
    [InlineData(All, new uint[] { 68, 4, 76, 204, 1, 0 }, "entryPoints[0].codeLength 76 from codeOffset 204 ends at 280, expected at most 276, the StringTableOffset")]
    [InlineData(All, new uint[] { 116, 4, 20, 252, 1, 0 }, "entryPoints[2].code starts with 0x07230200, expected 0x07230203, the magic number of SPIR-V")]
    [InlineData(All, new uint[] { 204, 1, 0, 72, 2, 0 }, "entryPoints[0].code starts with 0x07230200, expected 0x07230203, the magic number of SPIR-V")]
    [InlineData(All, new uint[] { 116, 4, 20, 124, 1, 6 }, "entryPoints[2].codeLength 20 from codeOffset 252 ends at 272, expected 276, the StringTableOffset")]
    [InlineData(All, new uint[] { 120, 2, 1, 138, 2, 0 }, "bindings[1].set 0, expected at least 1, the set of bindings[0]")]
    [InlineData(All, new uint[] { 138, 2, 0, 140, 1, 6 }, "bindings[1].binding 0, expected above 0, the binding of bindings[0] in the same set")]
    [InlineData(All, new uint[] { 124, 2, 0x0106 }, "bindings[0].type 6, expected 0 to 5, a BindingType")]
    [InlineData(All, new uint[] { 125, 1, 1, 126, 2, 0 }, "bindings[0].reserved at 5 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 126, 2, 0, 128, 2, 0 }, "bindings[0].count 0, expected at least 1")]
    [InlineData(All, new uint[] { 128, 2, 0, 130, 2, 0 }, "bindings[0].visibility 0x0000, expected at least one of the entry points' stages, 0x0007, and no other")]
    [InlineData(All, new uint[] { 130, 2, 0, 138, 2, 0 }, "bindings[0].nameLength 0, expected 1 to 256")]
    [InlineData(All, new uint[] { 162, 2, 0, 170, 1, 11 }, "bindings[2].nameLength 0, expected 1 to 256")]
    [InlineData(All, new uint[] { 180, 2, 0, 182, 1, 11 }, "vertexInputs[1].location 0, expected above 0, the location of vertexInputs[0]")]
    [InlineData(All, new uint[] { 170, 2, 0x010B }, "vertexInputs[0].format 11, expected 0 to 10, a VertexFormat")]
    [InlineData(All, new uint[] { 171, 1, 1, 178, 2, 1 }, "vertexInputs[0].reserved at 3 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 178, 2, 1, 176, 2, 0 }, "vertexInputs[0].reserved at 10 is 0x0001, expected 0")]
    [InlineData(All, new uint[] { 176, 2, 0, 180, 2, 0 }, "vertexInputs[0].nameLength 0, expected 1 to 256")]
    [InlineData("no vertex", new uint[] { 92, 2, 0 }, "vertexInputs[1].nameLength 0, expected 1 to 256")]
    [InlineData("no vertex", new uint[] { 10, 2, 4, 12, 2, 1 }, "VertexInputCount 2, expected 0 without a vertex entry point")]
    public void FirstFailure_Counts(string name, uint[] changes, string message, int tagLength = -1) =>
        AssertFails(message, Broken(name, tagLength < 0 ? changes : [44, 2, (uint)tagLength, .. changes]));

    // The name's bytes stand at 10 in the string table, between bytes that aren't UTF-8. Every record gets them in turn.
    [Theory]
    [MemberData(nameof(NameBytes))]
    public void Names(string hex, string? problem)
    {
        byte[] name = Convert.FromHexString(hex);
        byte[] source = (Payload(All) with { CompilerTag = new string('x', 300) }).Build();
        ShaderPayloadBuilder.Replace(source, 44, 2, 0); // no tag, but its bytes stay
        source.AsSpan(276, 300).Fill(0xFF);
        name.CopyTo(source, 276 + 10);

        foreach ((string record, int nameOffset, Func<ShaderPayload, string>? read) in NameRecords())
        {
            byte[] payload = [.. source];
            ShaderPayloadBuilder.Replace(payload, nameOffset, 4, 10);
            ShaderPayloadBuilder.Replace(payload, record.StartsWith('b') ? nameOffset - 2 : nameOffset + 4, 2, (uint)name.Length);
            if (problem is not null)
            {
                AssertFails(problem.Replace("{0}", record, StringComparison.Ordinal), payload);
                continue;
            }

            ShaderPayload content = ShaderPayload.Read(payload).Value;
            Assert.Equal(Encoding.UTF8.GetString(name), read?.Invoke(content) ?? Encoding.UTF8.GetString(name));
        }
    }

    // A message shows a name's first 64 characters, and nothing that could break its line or turn its direction.
    [Fact]
    public void RepeatedName_IsEscapedAndCut()
    {
        string cut = new string('a', 63) + "\u00E9";
        (string Name, string Shown)[] rows =
        [
            (cut, cut),
            (cut + "z", cut + "..."),
            ("a\r\n\u001B\u0085\u2028\u2029\u202E'b", "a\\u000D\\u000A\\u001B\\u0085\\u2028\\u2029\\u202E'b"),
        ];
        foreach ((string name, string shown) in rows)
        {
            // The first one's name has a soft hyphen more, which a message may cut off and a culture ignores.
            ShaderPayloadBuilder twice = new()
            {
                EntryPoints = [(name + "\u00AD", 1, 0, 0, 0, ShaderPayloadBuilder.ShortestCode), (name, 1, 0, 0, 0, ShaderPayloadBuilder.ShortestCode), (name, 2, 0, 0, 0, ShaderPayloadBuilder.ShortestCode)],
            };

            AssertFails($"entryPoints[2].name '{shown}' is also entryPoints[1]'s, expected another", twice.Build());
        }
    }

    // The largest numbers, sums that pass 32 bits, and numbers whose low 16 bits would be right.
    [Theory]
    [InlineData(new uint[] { 56, 4, 0xFFFF_FFFF }, "entryPoints[0].nameLength 2 from nameOffset 4294967295 ends at 4294967297, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 80, 4, 0xFFFF_FFFE }, "entryPoints[1].nameLength 2 from nameOffset 4294967294 ends at 4294967296, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 104, 4, 0x8000_0000 }, "entryPoints[2].nameLength 2 from nameOffset 2147483648 ends at 2147483650, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 56, 4, 0x1_0008 }, "entryPoints[0].nameLength 2 from nameOffset 65544 ends at 65546, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 104, 4, 35 }, "entryPoints[2].nameLength 2 from nameOffset 35 ends at 37, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 60, 2, 0xFFFF }, "entryPoints[0].nameLength 65535, expected 1 to 256")]
    [InlineData(new uint[] { 60, 2, 258 }, "entryPoints[0].nameLength 258, expected 1 to 256")]
    [InlineData(new uint[] { 64, 4, 0xFFFF_FFFF }, "entryPoints[0].codeOffset 4294967295, expected 204, the end of the tables")]
    [InlineData(new uint[] { 64, 4, 0xFFFF_FFFC, 68, 4, 0x100 }, "entryPoints[0].codeOffset 4294967292, expected 204, the end of the tables")]
    [InlineData(new uint[] { 88, 4, 0x1_00E0 }, "entryPoints[1].codeOffset 65760, expected 224, the end of entryPoints[0]'s code")]
    [InlineData(new uint[] { 68, 4, 0xFFFF_FFFF }, "entryPoints[0].codeLength 4294967295, expected a multiple of 4 from 20 up")]
    [InlineData(new uint[] { 68, 4, 0xFFFF_FFFC }, "entryPoints[0].codeLength 4294967292 from codeOffset 204 ends at 4294967496, expected at most 276, the StringTableOffset")]
    [InlineData(new uint[] { 116, 4, 0xFFFF_FFFC }, "entryPoints[2].codeLength 4294967292 from codeOffset 252 ends at 4294967544, expected at most 276, the StringTableOffset")]
    [InlineData(new uint[] { 68, 4, 0x1_0014 }, "entryPoints[0].codeLength 65556 from codeOffset 204 ends at 65760, expected at most 276, the StringTableOffset")]
    [InlineData(new uint[] { 132, 4, 0xFFFF_FFFF }, "bindings[0].nameLength 3 from nameOffset 4294967295 ends at 4294967298, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 164, 4, 33 }, "bindings[2].nameLength 4 from nameOffset 33 ends at 37, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 172, 4, 0xFFFF_FFFF }, "vertexInputs[0].nameLength 3 from nameOffset 4294967295 ends at 4294967298, expected at most 36, the StringTableLength")]
    [InlineData(new uint[] { 196, 4, 32 }, "vertexInputs[2].nameLength 5 from nameOffset 32 ends at 37, expected at most 36, the StringTableLength")]
    public void HugeNumbers(uint[] changes, string message) => AssertFails(message, Broken(All, changes));

    // The codes are 20 bytes at 204, 28 at 224 and 24 at 252, and the string table starts at 276.
    [Theory]
    [InlineData(new uint[] { 64, 4, 208 }, "entryPoints[0].codeOffset 208, expected 204, the end of the tables")]
    [InlineData(new uint[] { 64, 4, 200 }, "entryPoints[0].codeOffset 200, expected 204, the end of the tables")]
    [InlineData(new uint[] { 88, 4, 228 }, "entryPoints[1].codeOffset 228, expected 224, the end of entryPoints[0]'s code")]
    [InlineData(new uint[] { 88, 4, 204 }, "entryPoints[1].codeOffset 204, expected 224, the end of entryPoints[0]'s code")]
    [InlineData(new uint[] { 112, 4, 248 }, "entryPoints[2].codeOffset 248, expected 252, the end of entryPoints[1]'s code")]
    [InlineData(new uint[] { 64, 4, 232, 88, 4, 204 }, "entryPoints[0].codeOffset 232, expected 204, the end of the tables")] // the other order
    [InlineData(new uint[] { 68, 4, 16 }, "entryPoints[0].codeLength 16, expected a multiple of 4 from 20 up")]
    [InlineData(new uint[] { 92, 4, 26 }, "entryPoints[1].codeLength 26, expected a multiple of 4 from 20 up")]
    [InlineData(new uint[] { 116, 4, 0 }, "entryPoints[2].codeLength 0, expected a multiple of 4 from 20 up")]
    [InlineData(new uint[] { 92, 4, 56 }, "entryPoints[1].codeLength 56 from codeOffset 224 ends at 280, expected at most 276, the StringTableOffset")]
    [InlineData(new uint[] { 92, 4, 52 }, "entryPoints[2].codeOffset 252, expected 276, the end of entryPoints[1]'s code")]
    [InlineData(new uint[] { 116, 4, 28 }, "entryPoints[2].codeLength 28 from codeOffset 252 ends at 280, expected at most 276, the StringTableOffset")]
    [InlineData(new uint[] { 116, 4, 20 }, "entryPoints[2].codeLength 20 from codeOffset 252 ends at 272, expected 276, the StringTableOffset")]
    [InlineData(new uint[] { 204, 1, 4 }, "entryPoints[0].code starts with 0x07230204, expected 0x07230203, the magic number of SPIR-V")]
    [InlineData(new uint[] { 225, 1, 3 }, "entryPoints[1].code starts with 0x07230303, expected 0x07230203, the magic number of SPIR-V")]
    [InlineData(new uint[] { 254, 2, 0x0823 }, "entryPoints[2].code starts with 0x08230203, expected 0x07230203, the magic number of SPIR-V")]
    [InlineData(new uint[] { 252, 4, 0x0302_2307 }, "entryPoints[2].code starts with 0x03022307, expected 0x07230203, the magic number of SPIR-V")] // big-endian
    public void CodeRanges(uint[] changes, string message) => AssertFails(message, Broken(All, changes));

    // The tables are broken too, in their first field.
    [Theory]
    [InlineData(new uint[] { 0, 2, 2 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData(new uint[] { 2, 2, 1 }, ErrorKind.InvalidData, "Flags 0x0001, expected 0")]
    [InlineData(new uint[] { 44, 2, 37 }, ErrorKind.InvalidData, "CompilerTagLength 37 from CompilerTagOffset 0 ends at 37, expected at most 36, the StringTableLength")]
    public void HeaderError_ComesThroughUnchanged(uint[] changes, ErrorKind kind, string message) =>
        AssertFails(message, Broken(All, [.. changes, 48, 2, 0]), kind);

    // The nearest valid neighbours of the rows above; the other payloads have the rest.
    [Theory]
    [InlineData(All, new uint[] { 98, 2, 1 })] // a thread group of 1 x 4 x 1
    [InlineData(All, new uint[] { 152, 2, 0, 154, 2, 8 })] // binding 8 behind 7 in one set
    [InlineData(All, new uint[] { 152, 2, 65_535, 154, 2, 0 })]
    [InlineData(All, new uint[] { 180, 2, 1, 192, 2, 2 })] // locations 0, 1 and 2
    [InlineData("fragment", new uint[] { 10, 2, 4, 12, 2, 2 })]
    [InlineData("no vertex", new uint[] { 48, 2, 1 })]
    public void Read_FieldAtItsLimit_Succeeds(string name, uint[] changes) =>
        Assert.True(ShaderPayload.Read(Broken(name, changes)).IsSuccess);

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid = [.. new[] { "smallest", All, "fragment", "same names", "no vertex" }.Select(name => Payload(name).Build())];
        Dictionary<string, int> reached = [];
        for (uint stream = 0; stream < 40_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = Damaged(valid[Next(pcg, valid.Length)], pcg, everything: stream % 20 == 0);
            Result<ShaderPayload> read = ShaderPayload.Read(payload);

            string rule;
            bool same;
            if (ShaderHeader.Read(payload).TryGetError(out EngineError headerError))
            {
                rule = "header";
                same = read.TryGetError(out EngineError error) && error == headerError;
            }
            else
            {
                (string place, string field, string text) = FirstFailure(payload);
                rule = place.Split('[')[0] + " " + field + text;
                same = field.Length == 0
                    ? read.TryGetValue(out ShaderPayload? content) && HasFieldsOf(payload, content)
                    : read.TryGetError(out EngineError error) && error.Kind == ErrorKind.InvalidData
                        && error.Message.StartsWith("shader payload: " + place + field, StringComparison.Ordinal)
                        && error.Message.Contains(text, StringComparison.Ordinal);
            }

            reached[rule] = reached.GetValueOrDefault(rule) + 1;
            if (!same)
            {
                string got = read.IsSuccess ? "success" : read.Error.ToString();
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): expected '{rule}', got {got} for {Convert.ToHexStringLower(payload)}");
            }
        }

        // Valid payloads, header errors and each of the 33 rules, each a number of times.
        string reach = string.Join("\n", reached.OrderBy(rule => rule.Value).Select(rule => $"{rule.Value} {rule.Key}"));
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Count == 35 && reached.Values.Min() >= 20 && reached[" "] >= 1_000, reach);
    }

    [Fact]
    public void Messages_InAnotherCulture_AreTheSame()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        var other = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        other.NumberFormat.NegativeSign = "~";
        other.NumberFormat.NumberGroupSeparator = "_";
        try
        {
            CultureInfo.CurrentCulture = other;
            HugeNumbers([56, 4, 0xFFFF_FFFF], "entryPoints[0].nameLength 2 from nameOffset 4294967295 ends at 4294967297, expected at most 36, the StringTableLength");
            Read_BrokenField_Fails(All, [48, 2, 0x8000], "entryPoints[0].stage 0x8000, expected 1 (vertex), 2 (fragment) or 4 (compute)");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static ShaderPayloadBuilder Payload(string name) => name switch
    {
        "smallest" => new(),

        // The records: entry points at 48, 72 and 96, bindings at 120, 136 and 152, vertex inputs at 168, 180 and 192. The
        // code is at 204, 224 and 252, and the string table at 276.
        All => new()
        {
            PushConstantSize = 16,
            PushConstantStages = 5,
            EntryPoints = [("vs", 1, 0, 0, 0, Code(20)), ("fs", 2, 0, 0, 0, Code(28)), ("cs", 4, 8, 4, 1, Code(24))],
            Bindings = [("tex", 0, 0, 3, 1, 2), ("noise", 0, 7, 5, 4, 3), ("data", 1, 0, 1, 300, 4)],
            VertexInputs = [("pos", 0, 1), ("uv", 5, 0), ("color", 300, 6)],
        },

        // Every count at its maximum, and every name 256 bytes long.
        "largest" => new()
        {
            PushConstantSize = 256,
            PushConstantStages = 7,
            MatrixLayout = 1,
            EntryPoints =
            [
                (LongName('e', 0), 4, 256, 65_535, 1, Code(20)),
                .. Enumerable.Range(1, 15).Select(i => (LongName('e', i), (ushort)(1 + (i % 2)), (ushort)0, (ushort)0, (ushort)0, Code(20 + (4 * i)))),
            ],
            Bindings = [.. Enumerable.Range(0, 256).Select(i => (LongName('b', i), (ushort)(i / 100), (ushort)(i % 100 * 600), (byte)(i % 6), (ushort)(1 + (256 * i)), (ushort)(1 + (i % 7))))],
            VertexInputs = [.. Enumerable.Range(0, 32).Select(i => (LongName('i', i), (ushort)(2_000 * i), (byte)(i % 11)))],
        },

        // Offsets, lengths and numbers above 65,535, or as high as their field goes.
        "far" => new()
        {
            CompilerTag = new string('t', 65_535),
            EntryPoints = [("vs", 1, 0, 0, 0, Code(70_000)), ("fs", 2, 0, 0, 0, Code(20))],
            Bindings = [("b", 65_535, 65_535, 0, 65_535, 3)],
            VertexInputs = [("i", 65_535, 10)],
        },

        // Only two entry points can't have one name, and a letter's case makes another.
        "same names" => new()
        {
            EntryPoints = [("main", 1, 0, 0, 0, Code(20)), ("Main", 2, 0, 0, 0, Code(20))],
            Bindings = [("main", 0, 0, 3, 1, 2), ("main", 0, 1, 5, 1, 2)],
            VertexInputs = [("main", 0, 0), ("main", 1, 0)],
        },

        // The bindings are at 72 and 88.
        "fragment" => new() { Bindings = [("a", 0, 0, 3, 1, 2), ("b", 0, 1, 5, 1, 2)] },

        // Not valid: vertex inputs, at 72 and 84, without a vertex entry point.
        "no vertex" => new() { VertexInputs = [("a", 0, 0), ("b", 1, 0)] },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such payload."),
    };

    // SPIR-V's header and zeros after it.
    private static byte[] Code(int length) => [.. ShaderPayloadBuilder.ShortestCode, .. new byte[length - 20]];

    private static string LongName(char table, int index) => $"{table}{index:000}" + new string('\u00E9', 126);

    private static string Hex(string text, int times) =>
        Convert.ToHexStringLower(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(text, times))));

    // Every record of "all stages" with a name: where its name's offset is, and how the result gives the name.
    private static IEnumerable<(string Record, int NameOffset, Func<ShaderPayload, string>? Read)> NameRecords()
    {
        for (int i = 0; i < 3; i++)
        {
            int index = i;
            yield return ($"entryPoints[{i}]", 56 + (24 * i), content => content.EntryPoints[index].Name);
            yield return ($"bindings[{i}]", 132 + (16 * i), content => content.Bindings[index].Name);
            yield return ($"vertexInputs[{i}]", 172 + (12 * i), null);
        }
    }

    private static void AssertContent(ShaderPayloadBuilder expected, byte[] payload, ShaderPayload read)
    {
        Assert.Equal(expected.EntryPoints.Select(e => new ShaderEntryPoint2D(e.Name, (ShaderStages)e.Stage)), read.EntryPoints);
        Assert.Equal(expected.EntryPoints.Select(e => Convert.ToHexString([.. e.Code])), read.Code.Select(c => Convert.ToHexString(payload, c.Offset, c.Length)));
        Assert.Equal(
            expected.Bindings.Select(b => new ShaderBinding2D { Name = b.Name, Set = b.Set, Binding = b.Binding, Type = (BindingType)b.Type, Count = b.Count, Visibility = (ShaderStages)b.Visibility }),
            read.Bindings);
        Assert.Equal(expected.VertexInputs.Count, read.VertexInputCount);
        Assert.Equal((expected.PushConstantSize, (ShaderStages)expected.PushConstantStages), (read.PushConstantSize, read.PushConstantStages));
    }

    // The changes are an offset, a size and a value each.
    private static byte[] Broken(string name, uint[] changes)
    {
        byte[] payload = Payload(name).Build();
        for (int i = 0; i < changes.Length; i += 3)
        {
            ShaderPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        return payload;
    }

    // One to three changes behind the header, where a payload can also be all random first; one time in sixteen a byte of the
    // header too.
    private static byte[] Damaged(byte[] valid, PCG pcg, bool everything)
    {
        uint[] special = [0, 1, 2, 3, 4, 5, 11, 255, 256, 257, 0x8000, 0xFFFF, 0x1_0000, 0xFFFF_FFFC, 0xFFFF_FFFF];
        byte[] p = [.. valid];
        int code = (int)U32(valid, 64);
        int strings = (int)U32(valid, 16);
        for (int i = everything ? 48 : p.Length; i < p.Length; i++)
        {
            // Not the compiler tag, which is the header's.
            p[i] = i >= strings && i < strings + 8 ? p[i] : (byte)Next(pcg, 256);
        }

        for (int i = Next(pcg, 3); i >= 0; i--)
        {
            int word = 48 + (4 * Next(pcg, (code - 48) / 4));
            int entryPoint = 48 + (24 * Next(pcg, U16(valid, 4)));
            switch (Next(pcg, 8))
            {
                case 0:
                    p[48 + Next(pcg, code - 48)] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 13 : 256);
                    break;
                case 1:
                    ShaderPayloadBuilder.Replace(p, word, 4, special[Next(pcg, special.Length)]);
                    break;
                case 2:
                    ShaderPayloadBuilder.Replace(p, word + (2 * Next(pcg, 2)), 2, special[Next(pcg, 12)]);
                    break;
                case 3: // the places and lengths of the code, a little off
                    int field = entryPoint + 16 + (4 * Next(pcg, 2));
                    ShaderPayloadBuilder.Replace(p, field, 4, (uint)(U32(valid, field) + (4 * Next(pcg, 5)) - 8));
                    break;
                case 4:
                    p[(int)U32(valid, entryPoint + 16) + Next(pcg, 4)] = (byte)Next(pcg, 256);
                    break;
                case 5:
                    p[strings + Next(pcg, p.Length - strings)] = (byte)(Next(pcg, 3) * 0x7F); // U+0000, U+007F, or not UTF-8
                    break;
                case 6: // one entry point's name for another
                    valid.AsSpan(entryPoint + 8, 6).CopyTo(p.AsSpan(48 + (24 * Next(pcg, U16(valid, 4))) + 8));
                    break;
                default: // push constants for some of the stages
                    ShaderPayloadBuilder.Replace(p, 10, 2, 4);
                    ShaderPayloadBuilder.Replace(p, 12, 2, (uint)(1 + Next(pcg, 7)));
                    break;
            }
        }

        if (Next(pcg, 16) == 0)
        {
            p[Next(pcg, 48)] = (byte)Next(pcg, 256);
        }

        return p;
    }

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    private static int U16(byte[] p, int at) => p[at] + (256 * p[at + 1]);

    private static long U32(byte[] p, int at) => U16(p, at) + (65_536L * U16(p, at + 2));

    // A second reader, from the note's tables and the issue's order: the record of the first broken rule, the start of the
    // message behind it, and a part of the rest. All three are empty for a valid payload.
    private static (string Place, string Field, string Text) FirstFailure(byte[] p)
    {
        List<(bool Broken, string Place, string Field, string Text)> rules = [];
        List<string> names = [];
        string place = "";
        long strings = U32(p, 16);
        long next = 48 + (24 * U16(p, 4)) + (16 * U16(p, 6)) + (12 * U16(p, 8));
        int stages = 0;
        int at = 48;
        for (int i = 0; i < U16(p, 4); i++, at += 24)
        {
            place = $"entryPoints[{i}].";
            int stage = U16(p, at);
            bool compute = stage == 4;
            long offset = U32(p, at + 16);
            long length = U32(p, at + 20);
            Rule(stage is not (1 or 2 or 4), "stage ", "expected 1 (vertex)");
            Rule(((U16(p, at + 2) > 0) != compute) || ((U16(p, at + 4) > 0) != compute) || ((U16(p, at + 6) > 0) != compute), "threadGroup", "compute");
            string name = Name(at + 8, at + 12);
            Rule(names.Contains(name), "name '", "is also entryPoints[");
            Rule(U16(p, at + 14) != 0, "reserved at 14 ", "expected 0");
            Rule(offset != next, "codeOffset ", ", the end of ");
            Rule(length % 4 != 0 || length < 20, "codeLength ", "a multiple of 4");
            Rule(offset + length > strings, "codeLength ", "expected at most ");
            Rule(offset + 4 > p.Length || U32(p, (int)offset) != 0x0723_0203, "code starts ", "SPIR-V");
            Rule(i == U16(p, 4) - 1 && offset + length != strings, "codeLength ", ", the StringTableOffset");
            names.Add(name);
            stages |= stage;
            next = offset + length;
        }

        for (int i = 0; i < U16(p, 6); i++, at += 16)
        {
            place = $"bindings[{i}].";
            int visibility = U16(p, at + 8);
            Rule(i > 0 && U16(p, at) < U16(p, at - 16), "set ", "the set of ");
            Rule(i > 0 && U16(p, at) == U16(p, at - 16) && U16(p, at + 2) <= U16(p, at - 14), "binding ", "in the same set");
            Rule(p[at + 4] > 5, "type ", "BindingType");
            Rule(p[at + 5] != 0, "reserved at 5 ", "expected 0");
            Rule(U16(p, at + 6) == 0, "count ", "at least 1");
            Rule(visibility == 0 || (visibility | stages) != stages, "visibility ", "stages");
            _ = Name(at + 12, at + 10);
        }

        for (int i = 0; i < U16(p, 8); i++, at += 12)
        {
            place = $"vertexInputs[{i}].";
            Rule(i > 0 && U16(p, at) <= U16(p, at - 12), "location ", "the location of ");
            Rule(p[at + 2] > 10, "format ", "VertexFormat");
            Rule(p[at + 3] != 0, "reserved at 3 ", "expected 0");
            Rule(U16(p, at + 10) != 0, "reserved at 10 ", "expected 0");
            _ = Name(at + 4, at + 8);
        }

        place = "";
        Rule(U16(p, 8) > 0 && stages % 2 == 0, "VertexInputCount ", "vertex entry point");
        Rule((U16(p, 12) | stages) != stages, "PushConstantStages ", "stages");
        return rules.Where(rule => rule.Broken).Select(rule => (rule.Place, rule.Field, rule.Text)).FirstOrDefault(("", "", ""));

        void Rule(bool broken, string field, string text) => rules.Add((broken, place, field, text));

        string Name(int offsetAt, int lengthAt)
        {
            int length = U16(p, lengthAt);
            long offset = U32(p, offsetAt);
            bool inside = offset + length <= U32(p, 20);
            byte[] bytes = inside ? p[(int)(strings + offset)..][..length] : [];

            // A decoder replaces what isn't UTF-8, so the bytes don't come back.
            string name = Encoding.UTF8.GetString(bytes);
            Rule(length is < 1 or > 256, "nameLength ", "expected 1 to 256");
            Rule(!inside, "nameLength ", ", the StringTableLength");
            Rule(!Encoding.UTF8.GetBytes(name).SequenceEqual(bytes), "name, ", "valid UTF-8");
            Rule(name.Contains('\0'), "name '", "has U+0000");
            return name;
        }
    }

    // Whether the content is what a valid payload has, and its code lies inside the payload.
    private static bool HasFieldsOf(byte[] p, ShaderPayload content)
    {
        int bindings = 48 + (24 * U16(p, 4));
        return content.EntryPoints.Length == U16(p, 4)
            && content.Bindings.Length == U16(p, 6)
            && content.VertexInputCount == U16(p, 8)
            && content.PushConstantSize == U16(p, 10)
            && (int)content.PushConstantStages == U16(p, 12)
            && content.EntryPoints.Index().All(e => ((int)e.Item.Stage, e.Item.Name) == (U16(p, 48 + (24 * e.Index)), Text(56 + (24 * e.Index), 60 + (24 * e.Index))))
            && content.Code.Index().All(c => (c.Item.Offset, c.Item.Length) == (U32(p, 64 + (24 * c.Index)), U32(p, 68 + (24 * c.Index))) && (long)c.Item.Offset + c.Item.Length <= p.Length)
            && content.Bindings.Index().All(b => HasBinding(b.Item, bindings + (16 * b.Index)));

        bool HasBinding(in ShaderBinding2D b, int at) =>
            (b.Set, b.Binding, (int)b.Type, b.Count, (int)b.Visibility, b.Name) == (U16(p, at), U16(p, at + 2), p[at + 4], U16(p, at + 6), U16(p, at + 8), Text(at + 12, at + 10));

        string Text(int offsetAt, int lengthAt) => Encoding.UTF8.GetString(p, (int)(U32(p, 16) + U32(p, offsetAt)), U16(p, lengthAt));
    }

    private static void AssertFails(string message, byte[] payload, ErrorKind kind = ErrorKind.InvalidData)
    {
        Result<ShaderPayload> read = ShaderPayload.Read(payload);

        Assert.True(read.IsFailure, "The payload was accepted.");
        Assert.Equal((kind, "shader payload: " + message), (read.Error.Kind, read.Error.Message));
    }
}
