using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Materials.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>Whole cooked materials (docs/design/rendering2d-materials.md, section 4).</summary>
public sealed class MaterialPayloadTests
{
    private const string Shader = "5d6a0c3e-1f2b-4c8d-9e7a-0b1c2d3e4f50";
    private const string Noise = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";
    private const string Ramp = "00000000-0000-0000-0000-000000000007";
    private const ulong Seed = 0x5EED_1040;

    // The assets that the test payloads name, and one that none does.
    private static readonly AssetId[] _all =
        [AssetId.Parse(Ramp), AssetId.Parse("00000000-0000-0000-0000-000000000008"), AssetId.Parse(Noise), AssetId.Parse(Shader)];

    private static readonly float[] _zero = [0f, 0f, 0f, 0f];

    // The built-in kinds' parameters, copied from the note (section 1): name, type, Min and Max.
    private static readonly (string Name, byte Type, float Min, float Max)[] _bitmapText =
        [("shadowOffset", 1, -64f, 64f), ("shadowColor", 3, 0f, 1f)];

    private static readonly (string Name, byte Type, float Min, float Max)[] _sdfText =
    [
        ("softness", 0, 0f, 0.25f),
        ("dilate", 0, -0.1f, 0.1f),
        ("outlineWidth", 0, 0f, 0.25f),
        ("outlineColor", 3, 0f, 1f),
        ("shadowOffset", 1, -1f, 1f),
        ("shadowSoftness", 0, 0f, 0.25f),
        ("shadowColor", 3, 0f, 1f),
    ];

    // Two of each. The records are at 32, 64, 96 and 120, and the strings at 144: "main", "first", "second", "one", "two".
    private static MaterialPayloadBuilder Pairs => new()
    {
        Blend = 1,
        Filter = 0,
        EntryPoint = "main",
        Parameters = [("first", 1, [0.25f, 0.5f, 0f, 0f], 0f, 1f), ("second", 2, [-1f, 0f, 1f, 2f], -1f, 2f)],
        Textures = [("one", Noise), ("two", Ramp)],
    };

    [Fact]
    public void ContentDefaults()
    {
        MaterialPayloadContent content = new() { Kind = MaterialKind.SdfText };

        Assert.True(content.Shader.IsNone);
        Assert.Equal(("", MaterialBlend.PremultipliedAlpha, Filter.Linear), (content.EntryPoint, content.Blend, content.Filter));
        Assert.Empty(content.Parameters);
        Assert.Empty(content.Textures);

        // Its lists count by reference.
        Assert.Equal(content, content with { });
        Assert.NotEqual(content with { Parameters = [default] }, content with { Parameters = [default] });
        Assert.NotEqual(content with { Textures = [default] }, content with { Textures = [default] });
    }

    [Fact]
    public void WorkedExample_BothWays()
    {
        // MaterialHeaderTests compares these bytes with the note's.
        byte[] note = new MaterialPayloadBuilder().Build();
        MaterialPayloadContent content = new()
        {
            Kind = MaterialKind.Custom,
            Shader = AssetId.Parse(Shader),
            EntryPoint = "dissolve",
            Parameters = [new() { Name = "amount", Value = new Vector4(0.5f, 0f, 0f, 0f), Max = 1f }],
            Textures = [new() { Name = "noise", Id = AssetId.Parse(Noise) }],
        };

        Assert.Equal(note, MaterialPayload.Write(content));
        MaterialPayloadContent read = Read(note).Value;
        Assert.Equal(content.Parameters, read.Parameters);
        Assert.Equal(content.Textures, read.Textures);
        Assert.Equal(content with { Parameters = read.Parameters, Textures = read.Textures }, read);
    }

    [Fact]
    public void Read_ReturnsEveryEntry()
    {
        MaterialPayloadContent content = Read(Pairs.Build()).Value;

        Assert.Equal(("main", MaterialBlend.Additive, Filter.Nearest), (content.EntryPoint, content.Blend, content.Filter));
        MaterialParameter2D[] parameters =
        [
            new() { Name = "first", Type = MaterialParameterType.Float2, Value = new Vector4(0.25f, 0.5f, 0f, 0f), Max = 1f },
            new() { Name = "second", Type = MaterialParameterType.Float4, Value = new Vector4(-1f, 0f, 1f, 2f), Min = -1f, Max = 2f },
        ];
        MaterialTextureEntry[] textures = [new() { Name = "one", Id = AssetId.Parse(Noise) }, new() { Name = "two", Id = AssetId.Parse(Ramp) }];
        Assert.Equal(parameters, content.Parameters);
        Assert.Equal(textures, content.Textures);
    }

    // Each row changes fields of Pairs: offset, size and new value. 0x7FC00000 is NaN.
    [Theory]
    [InlineData(new uint[] { 68, 1, 0 }, "Parameter1 NameLength 0, expected 1 to 64")]
    [InlineData(new uint[] { 68, 1, 65 }, "Parameter1 NameLength 65, expected 1 to 64")]
    [InlineData(new uint[] { 64, 4, 16 }, "Parameter1 NameLength 6 from NameOffset 16 ends at 22, expected at most 21, the StringBytes")]
    [InlineData(new uint[] { 153, 1, '-' }, "Parameter1 Name byte 0 is 0x2d, expected ASCII letters, digits and underscores")]
    [InlineData(new uint[] { 64, 4, 4, 68, 1, 5 }, "Parameter1 Name is also Parameter0's, expected another")]
    [InlineData(new uint[] { 69, 1, 5 }, "Parameter1: 5 is not a defined MaterialParameterType.")]
    [InlineData(new uint[] { 69, 1, 255 }, "Parameter1: 255 is not a defined MaterialParameterType.")]
    [InlineData(new uint[] { 70, 2, 1 }, "Parameter1 Reserved 0x0001, expected 0")]
    [InlineData(new uint[] { 70, 2, 0x8000 }, "Parameter1 Reserved 0x8000, expected 0")]
    [InlineData(new uint[] { 72, 4, 0x4040_0000 }, "Parameter1: x is 3, but must be from -1 to 2.")]
    [InlineData(new uint[] { 76, 4, 0x4040_0000 }, "Parameter1: y is 3, but must be from -1 to 2.")]
    [InlineData(new uint[] { 80, 4, 0x4040_0000 }, "Parameter1: z is 3, but must be from -1 to 2.")]
    [InlineData(new uint[] { 84, 4, 0x4040_0000 }, "Parameter1: w is 3, but must be from -1 to 2.")]
    [InlineData(new uint[] { 48, 4, 0x3F80_0000 }, "Parameter0: z is 1, but must be 0, because the type Float2 doesn't use it.")]
    [InlineData(new uint[] { 88, 4, 0x4040_0000 }, "Parameter1: Min is 3 and Max is 2, but Min must not be above Max.")]
    [InlineData(new uint[] { 92, 4, 0x7FC0_0000 }, "Parameter1: Min is -1 and Max is NaN, but both must be finite.")]
    [InlineData(new uint[] { 69, 1, 3 }, "Parameter1: Min is -1 and Max is 2, but a Color's are 0 and 1.")]
    [InlineData(new uint[] { 124, 1, 0 }, "Texture1 NameLength 0, expected 1 to 64")]
    [InlineData(new uint[] { 124, 1, 65 }, "Texture1 NameLength 65, expected 1 to 64")]
    [InlineData(new uint[] { 120, 4, 19 }, "Texture1 NameLength 3 from NameOffset 19 ends at 22, expected at most 21, the StringBytes")]
    [InlineData(new uint[] { 164, 1, 0x80 }, "Texture1 Name byte 2 is 0x80, expected ASCII letters, digits and underscores")]
    [InlineData(new uint[] { 120, 4, 15 }, "Texture1 Name is also Texture0's, expected another")]
    [InlineData(new uint[] { 125, 1, 1 }, "Texture1 Reserved 0x000001, expected 0")]
    [InlineData(new uint[] { 126, 1, 1 }, "Texture1 Reserved 0x000100, expected 0")]
    [InlineData(new uint[] { 127, 1, 0x80 }, "Texture1 Reserved 0x800000, expected 0")]
    [InlineData(new uint[] { 143, 1, 0 }, "Texture1 Id is none, expected an asset's id")]
    [InlineData(new uint[] { 143, 1, 9 }, "Texture1 Id 00000000-0000-0000-0000-000000000009, expected one of the asset's 4 dependencies")]
    [InlineData(new uint[] { 8, 1, 0 }, "Shader 006a0c3e-1f2b-4c8d-9e7a-0b1c2d3e4f50, expected one of the asset's 4 dependencies")]
    // Each check with the one after it, both broken.
    [InlineData(new uint[] { 0, 2, 0, 36, 1, 0 }, "Version 0, expected 1")]
    [InlineData(new uint[] { 68, 1, 0, 64, 4, 99 }, "Parameter1 NameLength 0, expected 1 to 64")]
    [InlineData(new uint[] { 153, 1, '-', 69, 1, 5 }, "Parameter1 Name byte 0 is 0x2d, expected ASCII letters, digits and underscores")]
    [InlineData(new uint[] { 64, 4, 4, 68, 1, 5, 69, 1, 5 }, "Parameter1 Name is also Parameter0's, expected another")]
    [InlineData(new uint[] { 69, 1, 5, 70, 2, 1 }, "Parameter1: 5 is not a defined MaterialParameterType.")]
    [InlineData(new uint[] { 70, 2, 1, 72, 4, 0x4040_0000 }, "Parameter1 Reserved 0x0001, expected 0")]
    [InlineData(new uint[] { 40, 4, 0x4040_0000, 68, 1, 0 }, "Parameter0: x is 3, but must be from 0 to 1.")]
    [InlineData(new uint[] { 84, 4, 0x4040_0000, 100, 1, 0 }, "Parameter1: w is 3, but must be from -1 to 2.")]
    [InlineData(new uint[] { 120, 4, 15, 125, 1, 1 }, "Texture1 Name is also Texture0's, expected another")]
    [InlineData(new uint[] { 125, 1, 1, 143, 1, 0 }, "Texture1 Reserved 0x000001, expected 0")]
    [InlineData(new uint[] { 143, 1, 9, 8, 1, 0 }, "Texture1 Id 00000000-0000-0000-0000-000000000009, expected one of the asset's 4 dependencies")]
    [InlineData(new uint[] { 104, 1, 0, 124, 1, 0 }, "Texture0 Id 00b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d, expected one of the asset's 4 dependencies")]
    public void Read_BrokenEntry_Fails(uint[] changes, string message) => AssertFails(message, Broken(changes));

    [Fact]
    public void Read_BrokenIds_Fail()
    {
        // Listed twice and not a dependency: the first of the two rules counts.
        byte[] twice = (Pairs with { Textures = [("one", Noise), ("two", Noise)] }).Build();
        const string Twice = $"Texture1 Id {Noise} is also Texture0's, expected another";
        AssertFails(Twice, twice);
        AssertFails($"Texture0 Id {Noise}, expected one of the asset's 0 dependencies", twice, []);

        // Not only the entry just before is compared, for ids and for names.
        byte[] third = (Pairs with { Textures = [("one", Noise), ("two", Ramp), ("three", Noise)] }).Build();
        AssertFails($"Texture2 Id {Noise} is also Texture0's, expected another", third);
        AssertFails("Texture2 Name is also Texture0's, expected another", (Pairs with { Textures = [("one", Noise), ("two", Ramp), ("one", Shader)] }).Build());

        // Only the dependencies that a payload uses have to be there.
        byte[] payload = Pairs.Build();
        AssetId[] used = [AssetId.Parse(Shader), AssetId.Parse(Noise), AssetId.Parse(Ramp)];
        Assert.True(MaterialPayload.Read(payload, used).IsSuccess);
        AssertFails($"Shader {Shader}, expected one of the asset's 2 dependencies", payload, used[1..]);
        AssertFails($"Texture0 Id {Noise}, expected one of the asset's 2 dependencies", payload, [used[0], used[2]]);
        AssertFails($"Texture1 Id {Ramp}, expected one of the asset's 2 dependencies", payload, used[..2]);

        // A built-in kind has no shader to look for.
        Assert.True(MaterialPayload.Read(MaterialPayloadBuilder.BuiltIn(1).Build(), []).IsSuccess);
    }

    [Fact]
    public void Read_LargestNameOffset_DoesNotWrap()
    {
        for (uint length = 1; length <= 64; length++)
        {
            string problem = $"NameLength {length} from NameOffset 4294967295 ends at {4_294_967_295L + length}, expected at most 21, the StringBytes";
            AssertFails("Parameter1 " + problem, Broken([64, 4, 0xFFFF_FFFF, 68, 1, length]));
            AssertFails("Texture1 " + problem, Broken([120, 4, 0xFFFF_FFFF, 124, 1, length]));
        }
    }

    // The first byte, one inside and the last one, of a parameter's and of a texture's name.
    [Theory]
    [InlineData(153, "Parameter1", 0)]
    [InlineData(155, "Parameter1", 2)]
    [InlineData(158, "Parameter1", 5)]
    [InlineData(162, "Texture1", 0)]
    [InlineData(164, "Texture1", 2)]
    public void Read_NameBytes(int offset, string entry, int place)
    {
        for (uint value = 0; value <= 255; value++)
        {
            byte[] payload = Broken([(uint)offset, 1, value]);
            if ("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_".Contains((char)value, StringComparison.Ordinal))
            {
                Assert.True(Read(payload).IsSuccess, $"byte {value}");
            }
            else
            {
                AssertFails($"{entry} Name byte {place} is 0x{value:x2}, expected ASCII letters, digits and underscores", payload);
            }
        }
    }

    // A name of the greatest length, that far behind the other names. The bytes beside it aren't its own.
    [Theory]
    [InlineData(1)]
    [InlineData(300)]
    [InlineData(70_000)]
    public void Read_LongName_IsCheckedWhole(int gap)
    {
        const string Longest = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789__";
        byte[] names = [.. Enumerable.Repeat((byte)0xFF, gap), .. Encoding.ASCII.GetBytes(Longest), 0xFF];
        foreach ((string entry, int record) in new[] { ("Parameter1", 64), ("Texture1", 120) })
        {
            byte[] payload = [.. Pairs.Build(), .. names];
            MaterialPayloadBuilder.Replace(payload, 28, 4, (uint)(21 + names.Length));
            MaterialPayloadBuilder.Replace(payload, record, 4, (uint)(21 + gap));
            MaterialPayloadBuilder.Replace(payload, record + 4, 1, 64);

            MaterialPayloadContent content = Read(payload).Value;

            Assert.Equal(Longest, entry == "Texture1" ? content.Textures[1].Name : content.Parameters[1].Name);
            for (int place = 0; place < 64; place++)
            {
                byte[] broken = [.. payload];
                broken[144 + 21 + gap + place] = 0x80;
                AssertFails($"{entry} Name byte {place} is 0x80, expected ASCII letters, digits and underscores", broken);
            }
        }
    }

    [Fact]
    public void Read_NameOutsideAscii_Fails()
    {
        const string Allowed = "expected ASCII letters, digits and underscores";
        AssertFails(
            $"Parameter0 Name byte 1 is 0xc3, {Allowed}", (Pairs with { Parameters = [("a\u00E9", 0, _zero, 0f, 1f)] }).Build());
        AssertFails($"Texture0 Name byte 0 is 0xf0, {Allowed}", (Pairs with { Textures = [("\U0001F600", Noise)] }).Build());
    }

    [Fact]
    public void Read_NewerVersion_IsUnsupported()
    {
        Result<MaterialPayloadContent> read = Read(Broken([0, 2, 2]));

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((ErrorKind.Unsupported, "material payload: Version 2, newer than this engine reads (1)"), (read.Error.Kind, read.Error.Message));
    }

    [Fact]
    public void NamesThatDifferOnlyInCase_AreTwoNames()
    {
        MaterialPayloadContent read = BothWays(Pairs with
        {
            Parameters = [("amount", 0, _zero, 0f, 1f), ("Amount", 0, _zero, 0f, 1f)],
            Textures = [("noise", Noise), ("Noise", Ramp)],
        });

        Assert.Equal((string[])["amount", "Amount", "noise", "Noise"], read.Parameters.Select(p => p.Name).Concat(read.Textures.Select(t => t.Name)));
    }

    // Names only have to lie inside the strings.
    [Theory]
    [InlineData(new uint[] { 64, 4, 10, 68, 1, 4 }, "first econ one two")] // 's' and 'd' are nobody's
    [InlineData(new uint[] { 64, 4, 10, 68, 1, 4, 153, 1, 0xFF }, "first econ one two")] // and may be anything
    [InlineData(new uint[] { 120, 4, 4, 124, 1, 5 }, "first second one first")] // a parameter's name and a texture's
    [InlineData(new uint[] { 64, 4, 0, 68, 1, 21 }, "first mainfirstsecondonetwo one two")] // all the strings
    [InlineData(new uint[] { 32, 4, 9, 36, 1, 6, 64, 4, 4, 68, 1, 5 }, "second first one two")] // in another order
    public void Read_NamesAnywhereInTheStrings(uint[] changes, string names)
    {
        MaterialPayloadContent content = Read(Broken(changes)).Value;

        Assert.Equal(names.Split(' '), content.Parameters.Select(p => p.Name).Concat(content.Textures.Select(t => t.Name)));
    }

    [Fact]
    public void Read_BytesAfterTheNames()
    {
        byte[] payload = [.. Pairs.Build(), 0xFF, 0x00];
        MaterialPayloadBuilder.Replace(payload, 28, 4, 23);

        MaterialPayloadContent content = Read(payload).Value;

        Assert.Equal(("one", "two"), (content.Textures[0].Name, content.Textures[1].Name));
    }

    [Theory]
    [InlineData(MaterialKind.BitmapText)]
    [InlineData(MaterialKind.SdfText)]
    public void BuiltInKinds(MaterialKind kind)
    {
        (string Name, byte Type, float Min, float Max)[] table = kind == MaterialKind.BitmapText ? _bitmapText : _sdfText;
        string names = string.Join(", ", table.Select(p => p.Name));

        Assert.Equal(table.Select(Parameter), BuiltInParameters.Of(kind).ToArray());
        MaterialPayloadContent none = BothWays(Payload([]));
        Assert.Equal((kind, default(AssetId), "", Filter.Linear), (none.Kind, none.Shader, none.EntryPoint, none.Filter));
        Assert.Empty(none.Parameters);
        Assert.Empty(none.Textures);
        Assert.Equal(table.Reverse().Select(Parameter), BothWays(Payload([.. table.Reverse()])).Parameters);
        foreach ((string Name, byte Type, float Min, float Max) declared in table)
        {
            Assert.Equal(Parameter(declared), Assert.Single(BothWays(Payload([declared])).Parameters));

            // Behind a valid one, so that the index isn't 0; each is a valid parameter of a custom material.
            (string Name, byte Type, float Min, float Max) other = declared.Name == table[0].Name ? table[1] : table[0];
            string foreign = $"Parameter1 Name isn't one of a {kind} material's parameters, expected {names}";
            AssertBothFail(foreign, Payload([other, declared with { Name = "tint" }]));
            AssertBothFail(foreign, Payload([other, declared with { Name = declared.Name.ToUpperInvariant() }]));

            byte type = declared.Type == 1 ? (byte)0 : (byte)1;
            AssertBothFail(
                $"Parameter1 Type {type}, expected {declared.Type} ({(MaterialParameterType)declared.Type}) for {declared.Name}",
                Payload([other, declared with { Type = type }]));

            // A Color's range is wrong for every material, so the rule before this one names it.
            if (declared.Type != 3)
            {
                AssertRange(other, declared with { Min = MathF.BitDecrement(declared.Min) }, declared);
                AssertRange(other, declared with { Max = MathF.BitIncrement(declared.Max) }, declared);
            }
        }

        // The other kind's ranges and names, and the type before the range.
        (string, byte, float, float) foreignOffset = ("shadowOffset", 1, -2f, 2f);
        AssertBothFail($"Parameter0 Min -2 and Max 2, expected {(kind == MaterialKind.SdfText ? "-1 and 1" : "-64 and 64")} for shadowOffset", Payload([foreignOffset]));
        AssertBothFail("Parameter0 Type 0, expected 1 (Float2) for shadowOffset", Payload([("shadowOffset", 0, -2f, 2f)]));
        Assert.Equal(kind == MaterialKind.SdfText, Read(Payload([_sdfText[0]]).Build()).IsSuccess);

        void AssertRange((string, byte, float, float) other, (string Name, byte Type, float Min, float Max) changed, (string Name, byte Type, float Min, float Max) declared) =>
            AssertBothFail(
                FormattableString.Invariant($"Parameter1 Min {changed.Min} and Max {changed.Max}, expected {declared.Min} and {declared.Max} for {declared.Name}"),
                Payload([other, changed]));

        MaterialPayloadBuilder Payload((string Name, byte Type, float Min, float Max)[] parameters) =>
            MaterialPayloadBuilder.BuiltIn((byte)kind) with { Parameters = [.. parameters.Select(p => (p.Name, p.Type, _zero, p.Min, p.Max))] };

        static MaterialParameter2D Parameter((string Name, byte Type, float Min, float Max) p) =>
            new() { Name = p.Name, Type = (MaterialParameterType)p.Type, Min = p.Min, Max = p.Max };
    }

    // One Float2 of 0 in the range -1 to 1: its x is at 40, its w at 52, Min at 56 and Max at 60. Then what is read back
    // and written there, or the problem.
    [Theory]
    [InlineData(40, 0x8000_0000u, 0x8000_0000u, null)]
    [InlineData(40, 0x7FC0_0000u, 0u, "x is NaN, but must be from -1 to 1.")]
    [InlineData(40, 0x7F80_0000u, 0u, "x is Infinity, but must be from -1 to 1.")]
    [InlineData(40, 0xFF80_0000u, 0u, "x is -Infinity, but must be from -1 to 1.")]
    [InlineData(48, 0x8000_0000u, 0u, null)] // -0 in z and w, which a Float2 doesn't use, is read as 0
    [InlineData(52, 0x8000_0000u, 0u, null)]
    [InlineData(52, 0x7FC0_0000u, 0u, "w is NaN, but must be 0, because the type Float2 doesn't use it.")]
    [InlineData(52, 0x7F80_0000u, 0u, "w is Infinity, but must be 0, because the type Float2 doesn't use it.")]
    [InlineData(52, 0xFF80_0000u, 0u, "w is -Infinity, but must be 0, because the type Float2 doesn't use it.")]
    [InlineData(56, 0x8000_0000u, 0x8000_0000u, null)]
    [InlineData(56, 0x7FC0_0000u, 0u, "Min is NaN and Max is 1, but both must be finite.")]
    [InlineData(56, 0xFF80_0000u, 0u, "Min is -Infinity and Max is 1, but both must be finite.")]
    [InlineData(60, 0x8000_0000u, 0x8000_0000u, null)]
    [InlineData(60, 0x7FC0_0000u, 0u, "Min is -1 and Max is NaN, but both must be finite.")]
    [InlineData(60, 0x7F80_0000u, 0u, "Min is -1 and Max is Infinity, but both must be finite.")]
    public void OddFloats(int offset, uint bits, uint expected, string? problem)
    {
        byte[] payload = new MaterialPayloadBuilder { Parameters = [("p", 1, _zero, -1f, 1f)] }.Build();
        MaterialPayloadBuilder.Replace(payload, offset, 4, bits);
        float[] floats = [0f, 0f, 0f, 0f, -1f, 1f];
        floats[(offset - 40) / 4] = BitConverter.UInt32BitsToSingle(bits);
        MaterialPayloadContent content = Content(new() { Parameters = [("p", 1, floats[..4], floats[4], floats[5])] });
        if (problem is not null)
        {
            AssertFails("Parameter0: " + problem, payload);
            AssertThrows("Parameter0: " + problem, content);
            return;
        }

        MaterialParameter2D read = Assert.Single(Read(payload).Value.Parameters);
        float number = offset switch { 56 => read.Min, 60 => read.Max, _ => read.Value[(offset - 40) / 4] };
        Assert.Equal(expected, BitConverter.SingleToUInt32Bits(number));

        MaterialPayloadBuilder.Replace(payload, offset, 4, expected);
        Assert.Equal(payload, MaterialPayload.Write(content));
    }

    [Fact]
    public void Lists_AreReadOnly()
    {
        MaterialPayloadContent content = Read(Pairs.Build()).Value;

        Assert.Throws<NotSupportedException>(() => ((IList<MaterialParameter2D>)content.Parameters)[0] = default);
        Assert.Throws<NotSupportedException>(() => ((IList<MaterialTextureEntry>)content.Textures)[0] = default);
        Assert.Equal(("first", "one"), (content.Parameters[0].Name, content.Textures[0].Name));
    }

    // Broken(row) breaks the rule, and most rows the rule after it too, so that the first has to be named.
    [Theory]
    [InlineData("kind", "Kind 3, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("blend", "Blend 3, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("filter", "Filter 2, expected 0 (nearest) or 1 (linear)")]
    [InlineData("text filter", "Filter 0, expected 1 (linear) for a built-in kind")]
    [InlineData("parameter count", "ParameterCount 17, expected 0 to 16")]
    [InlineData("texture count", "TextureCount 5, expected 0 to 4")]
    [InlineData("text texture count", "TextureCount 1, expected 0 for a built-in kind")]
    [InlineData("shader", "Shader is none, expected an asset's id for a custom material")]
    [InlineData("text shader", $"Shader {Shader}, expected none for a built-in kind")]
    [InlineData("entry point length 0", "EntryPointLength 0, expected 1 to 64 for a custom material")]
    [InlineData("entry point length 65", "EntryPointLength 65, expected 1 to 64 for a custom material")]
    [InlineData("entry point of 33 letters and 66 bytes", "EntryPointLength 66, expected 1 to 64 for a custom material")]
    [InlineData("text entry point length", "EntryPointLength 4, expected 0 for a built-in kind")]
    [InlineData("entry point digit", "EntryPoint byte 0 is 0x31, expected ASCII letters, digits and underscores, not starting with a digit")]
    [InlineData("entry point letter", "EntryPoint byte 62 is 0xc3, expected ASCII letters, digits and underscores, not starting with a digit")]
    [InlineData("parameter name length 0", "Parameter1 NameLength 0, expected 1 to 64")]
    [InlineData("parameter name length 65", "Parameter1 NameLength 65, expected 1 to 64")]
    [InlineData("parameter name of 33 letters and 66 bytes", "Parameter1 NameLength 66, expected 1 to 64")]
    [InlineData("parameter name", "Parameter1 Name byte 1 is 0xc3, expected ASCII letters, digits and underscores")]
    [InlineData("parameter name twice", "Parameter1 Name is also Parameter0's, expected another")]
    [InlineData("parameter type", "Parameter1: 5 is not a defined MaterialParameterType.")]
    [InlineData("parameter range", "Parameter1: Min is 3 and Max is 2, but Min must not be above Max.")]
    [InlineData("parameter value", "Parameter1: x is 3, but must be from 0 to 2.")]
    [InlineData("text parameter value", "Parameter0: x is 3, but must be from 0 to 2.")]
    [InlineData("text parameter", "Parameter0 Type 1, expected 0 (Float) for softness")]
    [InlineData("last parameter", "Parameter1: w is 1, but must be 0, because the type Float doesn't use it.")]
    [InlineData("texture name length 0", "Texture1 NameLength 0, expected 1 to 64")]
    [InlineData("texture name length 65", "Texture1 NameLength 65, expected 1 to 64")]
    [InlineData("texture name", "Texture1 Name byte 0 is 0x20, expected ASCII letters, digits and underscores")]
    [InlineData("texture name twice", "Texture1 Name is also Texture0's, expected another")]
    [InlineData("texture id", "Texture1 Id is none, expected an asset's id")]
    [InlineData("texture id twice", $"Texture1 Id {Noise} is also Texture0's, expected another")]
    public void Write_SameRules(string row, string message) => AssertBothFail(message, BrokenMaterial(row));

    // What only a content can hold. A payload's field would cut 256 to 0, which is allowed in each of them.
    [Theory]
    [InlineData("entry point", "EntryPoint is null, expected a text")]
    [InlineData("parameters", "Parameters is null, expected a list")]
    [InlineData("textures", "Textures is null, expected a list")]
    [InlineData("kind -1", "Kind -1, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("kind 256", "Kind 256, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("blend -1", "Blend -1, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("blend 256", "Blend 256, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("filter -1", "Filter -1, expected 0 (nearest) or 1 (linear)")]
    [InlineData("filter 256", "Filter 256, expected 0 (nearest) or 1 (linear)")]
    [InlineData("256 parameters", "ParameterCount 256, expected 0 to 16")]
    [InlineData("256 textures", "TextureCount 256, expected 0 to 4")]
    [InlineData("entry point of 65540", "EntryPointLength 65540, expected 1 to 64 for a custom material")]
    [InlineData("half an entry point", "EntryPoint byte 1 is 0xef, expected ASCII letters, digits and underscores, not starting with a digit")]
    [InlineData("parameter name of 260", "Parameter0 NameLength 260, expected 1 to 64")]
    [InlineData("half a parameter name", "Parameter0 Name byte 1 is 0xef, expected ASCII letters, digits and underscores")]
    [InlineData("default parameter", "Parameter0 NameLength 0, expected 1 to 64")]
    [InlineData("type 256", "Parameter0: 256 is not a defined MaterialParameterType.")]
    [InlineData("texture name of 260", "Texture0 NameLength 260, expected 1 to 64")]
    [InlineData("half a texture name", "Texture0 Name byte 1 is 0xef, expected ASCII letters, digits and underscores")]
    [InlineData("default texture", "Texture0 NameLength 0, expected 1 to 64")]
    [InlineData("texture name and path", "Texture0 NameLength 0, expected 1 to 64")]
    [InlineData("path and no id", "Texture0 Path is set, expected only a name and an id")]
    [InlineData("path and view", "Texture0 Path is set, expected only a name and an id")]
    [InlineData("view and no id", "Texture0 View is set, expected only a name and an id")]
    [InlineData("path of the second texture", "Texture1 Path is set, expected only a name and an id")]
    [InlineData("view of the second texture", "Texture1 View is set, expected only a name and an id")]
    [InlineData("text filter 257", "Filter 257, expected 1 (linear) for a built-in kind")]
    [InlineData("text entry point of 65536", "EntryPointLength 65536, expected 0 for a built-in kind")]
    public void Write_RefusesWhatNoPayloadHolds(string row, string message)
    {
        MaterialPayloadContent valid = Content(Pairs);
        MaterialParameter2D parameter = valid.Parameters[0];
        MaterialTextureEntry texture = valid.Textures[0];
        TextureViewHandle view = Unsafe.BitCast<ulong, TextureViewHandle>(0x0000_0007_0000_0009ul);
        const string Half = "a\uD83D";

        AssertThrows(message, row switch
        {
            "entry point" => valid with { EntryPoint = null!, Parameters = null!, Kind = (MaterialKind)3 },
            "parameters" => valid with { Parameters = null!, Textures = null!, Kind = (MaterialKind)3 },
            "textures" => valid with { Textures = null!, Kind = (MaterialKind)3 },
            "kind -1" => valid with { Kind = (MaterialKind)(-1) },
            "kind 256" => valid with { Kind = (MaterialKind)256 },
            "blend -1" => valid with { Blend = (MaterialBlend)(-1) },
            "blend 256" => valid with { Blend = (MaterialBlend)256 },
            "filter -1" => valid with { Filter = (Filter)(-1) },
            "filter 256" => valid with { Filter = (Filter)256 },
            "256 parameters" => valid with { Parameters = new MaterialParameter2D[256] },
            "256 textures" => valid with { Textures = new MaterialTextureEntry[256] },
            "entry point of 65540" => valid with { EntryPoint = new string('a', 65_540) },
            "half an entry point" => valid with { EntryPoint = Half },
            "parameter name of 260" => valid with { Parameters = [parameter with { Name = new string('a', 260) }] },
            "half a parameter name" => valid with { Parameters = [parameter with { Name = Half }] },
            "default parameter" => valid with { Parameters = [default] },
            "type 256" => valid with { Parameters = [parameter with { Type = (MaterialParameterType)256 }] },
            "texture name of 260" => valid with { Textures = [texture with { Name = new string('a', 260) }] },
            "half a texture name" => valid with { Textures = [texture with { Name = Half }] },
            "default texture" => valid with { Textures = [default] },
            "texture name and path" => valid with { Textures = [new() { Path = "noise.png" }] },
            "path and no id" => valid with { Textures = [new() { Name = "noise", Path = "noise.png" }] },
            "path and view" => valid with { Textures = [texture with { Path = "noise.png", View = view }] },
            "view and no id" => valid with { Textures = [new() { Name = "noise", View = view }] },
            "path of the second texture" => valid with { Textures = [texture, valid.Textures[1] with { Path = "ramp.png" }] },
            "view of the second texture" => valid with { Textures = [texture, valid.Textures[1] with { View = view }] },
            "text filter 257" => Content(MaterialPayloadBuilder.BuiltIn(1)) with { Filter = (Filter)257 },
            "text entry point of 65536" => Content(MaterialPayloadBuilder.BuiltIn(1)) with { EntryPoint = new string('a', 65_536) },
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
        });
    }

    [Fact]
    public void Problems_IgnoreTheCulture()
    {
        MaterialPayloadContent valid = Content(Pairs);
        MaterialPayloadContent text = Content(BuiltInText(2, [("dilate", 0, -0.5f, 0.1f)]));
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            AssertThrows("Kind -1, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)", valid with { Kind = (MaterialKind)(-1) });
            AssertThrows("Parameter0 Min -0.5 and Max 0.1, expected -0.1 and 0.1 for dilate", text);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Write_NullContent_Throws() =>
        Assert.Equal("content", Assert.Throws<ArgumentNullException>(() => MaterialPayload.Write(null!)).ParamName);

    [Fact]
    public void Write_ReturnsANewArray()
    {
        MaterialPayloadContent content = Content(Pairs);

        byte[] first = MaterialPayload.Write(content);
        Array.Clear(first);

        Assert.Equal(Pairs.Build(), MaterialPayload.Write(content));
    }

    // Every look at a list after the first one finds other entries: none, broken ones, or more of them.
    [Fact]
    public void Write_ReadsEachListOnce()
    {
        MaterialPayloadContent content = Content(Pairs);
        MaterialParameter2D[] parameters = [.. content.Parameters];
        MaterialTextureEntry[] textures = [.. content.Textures];
        MaterialParameter2D[][] otherParameters = [[], new MaterialParameter2D[2], [.. parameters, .. parameters]];
        MaterialTextureEntry[][] otherTextures = [[], new MaterialTextureEntry[2], [.. textures, .. textures]];
        for (int i = 0; i < 3; i++)
        {
            MaterialPayloadContent changing = content with
            {
                Parameters = new ReadList<MaterialParameter2D>(read => read == 0 ? parameters : otherParameters[i]),
                Textures = new ReadList<MaterialTextureEntry>(read => read == 0 ? textures : otherTextures[i]),
            };

            Assert.Equal(Pairs.Build(), MaterialPayload.Write(changing));
        }

        // A list's own exception comes out as it is.
        InvalidOperationException thrown = new("The list is gone.");
        Assert.Same(thrown, Record.Exception(() =>
            MaterialPayload.Write(content with { Parameters = new ReadList<MaterialParameter2D>(_ => throw thrown) })));
        Assert.Same(thrown, Record.Exception(() =>
            MaterialPayload.Write(content with { Textures = new ReadList<MaterialTextureEntry>(_ => throw thrown) })));
    }

    [Fact]
    public async Task WriteFromSeveralThreads()
    {
        const int Threads = 8;
        MaterialPayloadBuilder[] builders = [new(), Pairs, BuiltInText(1, _bitmapText), BuiltInText(2, _sdfText)];
        MaterialPayloadContent[] contents = [.. builders.Select(Content)];
        byte[][] expected = [.. builders.Select(builder => builder.Build())];
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        using Barrier start = new(Threads);

        int[] different = await Task.WhenAll(Enumerable.Range(0, Threads).Select(thread => Task.Factory.StartNew(
            () =>
            {
                start.SignalAndWait(cancellation);
                return Enumerable.Range(thread, 2_000).Count(i =>
                    !MaterialPayload.Write(contents[i % contents.Length]).AsSpan().SequenceEqual(expected[i % contents.Length]));
            },
            cancellation,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Equal(new int[Threads], different);
    }

    [Fact]
    public void RandomContent_RoundTrips()
    {
        SortedDictionary<string, int> reached = [];
        for (uint stream = 0; stream < 5_000; stream++)
        {
            MaterialPayloadBuilder material = RandomMaterial(new PCG(stream, Seed + 1), reached);
            MaterialPayloadContent content = Content(material);

            byte[] written = MaterialPayload.Write(content);
            Result<MaterialPayloadContent> read = Read(written);

            // The builder writes what it is given, so it gets 0 where a type doesn't use a component.
            byte[] expected = (material with { Parameters = [.. material.Parameters.Select(WithoutUnused)] }).Build();
            bool same = written.AsSpan().SequenceEqual(expected)
                && read.TryGetValue(out MaterialPayloadContent? back)
                && back.Parameters.SequenceEqual(content.Parameters)
                && back.Textures.SequenceEqual(content.Textures)
                && back == content with { Parameters = back.Parameters, Textures = back.Textures }
                && MaterialPayload.Write(back).AsSpan().SequenceEqual(written);
            if (!same)
            {
                throw new XunitException(
                    $"PCG stream {stream} (seed 0x{Seed + 1:X}): expected {Convert.ToHexStringLower(expected)}, wrote {Convert.ToHexStringLower(written)}, read {read}");
            }
        }

        string reach = string.Join("; ", reached.Select(r => $"{r.Key}: {r.Value}"));
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Count == 16 && reached.Values.Min() >= 50, reach);

        static (string, byte, float[], float, float) WithoutUnused((string Name, byte Type, float[] Value, float Min, float Max) p) =>
            (p.Name, p.Type, [.. p.Value.Select((v, i) => i < Used(p.Type) ? v : 0f)], p.Min, p.Max);
    }

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid =
        [
            Pairs.Build(),
            new MaterialPayloadBuilder().Build(),
            BuiltInText(1, _bitmapText).Build(),
            BuiltInText(2, _sdfText).Build(),
        ];
        SortedDictionary<string, int> reached = [];
        for (uint stream = 0; stream < 20_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = Damaged(valid[Next(pcg, valid.Length)], pcg);
            int missing = Next(pcg, 20);
            AssetId[] dependencies = [.. _all.Where((_, place) => place != missing)];
            (string? failure, MaterialParameter2D[] parameters, MaterialTextureEntry[] textures) = SecondReader(payload, dependencies);

            Result<MaterialPayloadContent> read = MaterialPayload.Read(payload, dependencies);

            bool same = read.TryGetValue(out MaterialPayloadContent? content)
                ? failure is null && content.Parameters.SequenceEqual(parameters) && content.Textures.SequenceEqual(textures) && SameHeader(content, payload)
                    && CanBeWritten(content, dependencies)
                : failure is not null && read.Error.Kind == ErrorKind.InvalidData
                    && read.Error.Message.StartsWith("material payload: " + failure, StringComparison.Ordinal);
            if (!same)
            {
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): expected {failure ?? "success"}, got {read} for {Convert.ToHexStringLower(payload)}");
            }

            string check = Regex.Replace(failure ?? "valid", "[0-9a-f]{8}-[0-9a-f-]{27}|[0-9]+", "#");
            reached[check] = reached.GetValueOrDefault(check) + 1;
        }

        // Valid payloads and each of the 20 failures that the second reader tells apart, each a number of times.
        string reach = string.Join("; ", reached.Select(r => $"{r.Key}: {r.Value}"));
        TestContext.Current.TestOutputHelper?.WriteLine(reach);
        Assert.True(reached.Count == 21 && reached.Values.Min() >= 20, reach);
    }

    private static Result<MaterialPayloadContent> Read(byte[] payload) => MaterialPayload.Read(payload, _all);

    // Pairs with changes: an offset, a size and a value each.
    private static byte[] Broken(uint[] changes)
    {
        byte[] payload = Pairs.Build();
        for (int i = 0; i < changes.Length; i += 3)
        {
            MaterialPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        return payload;
    }

    private static void AssertFails(string message, byte[] payload, AssetId[]? dependencies = null)
    {
        Result<MaterialPayloadContent> read = MaterialPayload.Read(payload, dependencies ?? _all);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((ErrorKind.InvalidData, "material payload: " + message), (read.Error.Kind, read.Error.Message));
    }

    private static void AssertThrows(string message, MaterialPayloadContent content)
    {
        ArgumentException thrown = Assert.Throws<ArgumentException>(() => MaterialPayload.Write(content));
        Assert.Equal(("content", $"material payload: {message} (Parameter 'content')"), (thrown.ParamName, thrown.Message));
    }

    private static void AssertBothFail(string message, MaterialPayloadBuilder broken)
    {
        AssertFails(message, broken.Build());
        AssertThrows(message, Content(broken));
    }

    // Writes a valid material, compares the bytes, and reads them.
    private static MaterialPayloadContent BothWays(MaterialPayloadBuilder material)
    {
        byte[] payload = material.Build();
        Assert.Equal(payload, MaterialPayload.Write(Content(material)));
        return Read(payload).Value;
    }

    private static MaterialPayloadContent Content(MaterialPayloadBuilder material)
    {
        return new()
        {
            Kind = (MaterialKind)material.Kind,
            Blend = (MaterialBlend)material.Blend,
            Filter = (Filter)material.Filter,
            Shader = Id(material.Shader),
            EntryPoint = material.EntryPoint,
            Parameters = [.. material.Parameters.Select(p => new MaterialParameter2D { Name = p.Name, Type = (MaterialParameterType)p.Type, Value = new Vector4(p.Value), Min = p.Min, Max = p.Max })],
            Textures = [.. material.Textures.Select(texture => new MaterialTextureEntry { Name = texture.Name, Id = Id(texture.Id) })],
        };

        static AssetId Id(string text) => AssetId.TryParse(text, out AssetId id) ? id : default; // all zero: none
    }

    private static MaterialPayloadBuilder BuiltInText(byte kind, (string Name, byte Type, float Min, float Max)[] parameters) =>
        MaterialPayloadBuilder.BuiltIn(kind) with { Parameters = [.. parameters.Select(p => (p.Name, p.Type, _zero, p.Min, p.Max))] };

    private static MaterialPayloadBuilder BrokenMaterial(string row)
    {
        const string None = "00000000-0000-0000-0000-000000000000";
        string accents = new('\u00E9', 33);
        MaterialPayloadBuilder valid = Pairs;
        var text = MaterialPayloadBuilder.BuiltIn(2);
        return row switch
        {
            "kind" => valid with { Kind = 3, Blend = 3 },
            "blend" => valid with { Blend = 3, Filter = 2 },
            "filter" => valid with { Filter = 2, Parameters = Many(17) },
            "text filter" => text with { Filter = 0, Parameters = Many(17) },
            "parameter count" => valid with { Parameters = Many(17), Textures = [.. Many(5).Select(p => (p.Name, None))] },
            "texture count" => valid with { Textures = [.. Many(5).Select(p => (p.Name, None))], Shader = None },
            "text texture count" => text with { Textures = [("one", Noise)], Shader = Shader },
            "shader" => valid with { Shader = None, EntryPoint = "" },
            "text shader" => text with { Shader = Shader, EntryPoint = "main" },
            "entry point length 0" => valid with { EntryPoint = "", Parameters = [("", 0, _zero, 0f, 1f)] },
            "entry point length 65" => valid with { EntryPoint = new string('-', 65) },
            "entry point of 33 letters and 66 bytes" => valid with { EntryPoint = accents },
            "text entry point length" => text with { EntryPoint = "1a-b" },
            "entry point digit" => valid with { EntryPoint = "1a", Parameters = [("", 0, _zero, 0f, 1f)] },
            "entry point letter" => valid with { EntryPoint = new string('a', 62) + "\u00E9", Parameters = [("", 0, _zero, 0f, 1f)] },
            "parameter name length 0" => Second("", 5),
            "parameter name length 65" => Second(new string('-', 65)),
            "parameter name of 33 letters and 66 bytes" => Second(accents),
            "parameter name" => Second("a\u00E9", 5),
            "parameter name twice" => Second("first", 5),
            "parameter type" => Second("a", 5, 0f, 3f),
            "parameter range" => Second("a", 0, 0f, 3f),
            "parameter value" => Second("a", 0, 3f),
            "text parameter value" => text with { Parameters = [("softness", 1, [3f, 0f, 0f, 0f], 0f, 2f)] },
            "text parameter" => text with { Parameters = [("softness", 1, _zero, 0f, 2f)] },
            "last parameter" => valid with { Parameters = [("a", 0, _zero, 0f, 1f), ("b", 0, [0f, 0f, 0f, 1f], 0f, 1f)], Textures = [("", None)] },
            "texture name length 0" => valid with { Textures = [("one", Noise), ("", None)] },
            "texture name length 65" => valid with { Textures = [("one", Noise), (new string('-', 65), None)] },
            "texture name" => valid with { Textures = [("one", Noise), (" ", None)] },
            "texture name twice" => valid with { Textures = [("one", Noise), ("one", None)] },
            "texture id" => valid with { Textures = [("one", Noise), ("two", None), ("three", None)] },
            "texture id twice" => valid with { Textures = [("one", Noise), ("two", Noise)] },
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, null),
        };

        static (string Name, byte Type, float[] Value, float Min, float Max)[] Many(int count) =>
            [.. Enumerable.Range(10, count).Select(i => ($"p{i}", (byte)0, _zero, 0f, 1f))];

        MaterialPayloadBuilder Second(string name, byte type = 0, float x = 0f, float min = 0f) =>
            valid with { Parameters = [("first", 0, _zero, 0f, 1f), (name, type, [x, 0f, 0f, 0f], min, 2f)] };
    }

    // A valid material. It counts what is worth reaching.
    private static MaterialPayloadBuilder RandomMaterial(PCG pcg, SortedDictionary<string, int> reached)
    {
        const string Characters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ_0123456789";
        byte kind = (byte)Next(pcg, 3);
        Reach($"kind {kind}");
        List<(string, byte, float[], float, float)> parameters = [];
        if (kind != 0)
        {
            List<(string Name, byte Type, float Min, float Max)> left = [.. kind == 1 ? _bitmapText : _sdfText];
            for (int count = Next(pcg, left.Count + 1); count > 0; count--)
            {
                int place = Next(pcg, left.Count);
                parameters.Add((left[place].Name, left[place].Type, Value(left[place].Type, left[place].Min, left[place].Max), left[place].Min, left[place].Max));
                left.RemoveAt(place);
            }

            return MaterialPayloadBuilder.BuiltIn(kind) with { Blend = (byte)Next(pcg, 3), Parameters = parameters };
        }

        for (int count = Next(pcg, 4) == 0 ? 16 : Next(pcg, 17); count > 0; count--)
        {
            byte type = (byte)Next(pcg, 5);
            float min = type == 3 ? 0f : type == 4 ? Next(pcg, 33_554_433) - 16_777_216 : (Next(pcg, 200) - 100) / 8f;
            float max = type == 3 ? 1f : type == 4 ? min + Next(pcg, 16_777_217 - (int)min) : min + (Next(pcg, 200) / 8f);
            Reach($"type {type}");
            parameters.Add((Name(parameters.Count), type, Value(type, min, max), min, max));
        }

        List<string> ids = [.. _all.Select(id => id.ToString())];
        List<(string, string)> textures = [];
        for (int count = Next(pcg, 5); count > 0; count--)
        {
            int place = Next(pcg, ids.Count);
            textures.Add((Name(textures.Count), ids[place]));
            ids.RemoveAt(place);
        }

        Reach(textures.Count == 4 ? "4 textures" : "fewer textures");
        Reach(parameters.Count == 16 ? "16 parameters" : "fewer parameters");
        return new()
        {
            Blend = (byte)Next(pcg, 3),
            Filter = (byte)Next(pcg, 2),
            EntryPoint = Name(Next(pcg, 53)),
            Parameters = parameters,
            Textures = textures,
        };

        // 1 to 64 characters, the greatest length often. Names with different first characters differ.
        string Name(int first)
        {
            int length = Next(pcg, 4) == 0 ? 64 : 1 + Next(pcg, 64);
            Reach(length == 64 ? "name of 64" : "shorter name");
            return Characters[first] + string.Concat(Enumerable.Range(1, length - 1).Select(_ => Characters[Next(pcg, Characters.Length)]));
        }

        // Min, Max, a number halfway or a zero, with -0 for some zeros, and 0 or -0 in what the type doesn't use.
        float[] Value(byte type, float min, float max)
        {
            float half = type == 4 ? MathF.Floor((min / 2f) + (max / 2f)) : (min + max) / 2f;
            float[] value = new float[4];
            for (int i = 0; i < 4; i++)
            {
                bool negative = Next(pcg, 2) == 0;
                float zero = negative ? -0f : 0f;
                value[i] = i >= Used(type) ? zero : Next(pcg, 4) switch { 0 => min, 1 => max, 2 when min <= 0f && max >= 0f => zero, _ => half };
                if (value[i] == 0f && float.IsNegative(value[i]))
                {
                    Reach(i >= Used(type) ? "-0 unused" : "-0 used");
                }
            }

            return value;
        }

        void Reach(string what) => reached[what] = reached.GetValueOrDefault(what) + 1;
    }

    private static int Used(byte type) => type switch { 0 or 4 => 1, 1 => 2, _ => 4 };

    // One to three changes behind the header: a byte, a float, or a name or an id taken from another record.
    private static byte[] Damaged(byte[] valid, PCG pcg)
    {
        byte[] p = [.. valid];
        uint[] floats = [0x8000_0000, 0x7FC0_0000, 0x7F80_0000, 0x3F80_0000, 0xBF80_0000, 0x3F00_0000];
        for (int i = Next(pcg, 3); i >= 0; i--)
        {
            int parameter = 32 + (32 * Next(pcg, p[5]));
            int texture = 32 + (32 * p[5]) + (24 * Next(pcg, Math.Max(1, (int)p[6])));
            switch (Next(pcg, 6))
            {
                case 0:
                    MaterialPayloadBuilder.Replace(p, parameter + 8 + (4 * Next(pcg, 6)), 4, floats[Next(pcg, floats.Length)]);
                    break;
                case 1:
                    p.AsSpan(32 + (32 * Next(pcg, p[5])), 5).CopyTo(p.AsSpan(parameter));
                    break;
                case 2 when p[6] > 0:
                    int from = 32 + (32 * p[5]) + (24 * Next(pcg, p[6]));
                    int part = Next(pcg, 2);
                    p.AsSpan(from + (8 * part), part == 0 ? 5 : 16).CopyTo(p.AsSpan(texture + (8 * part)));
                    break;
                case 3 when p[6] > 0:
                    p.AsSpan(texture + 8, 16).Clear();
                    break;
                default:
                    p[32 + Next(pcg, p.Length - 32)] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 6 : 256);
                    break;
            }
        }

        return p;
    }

    // What the reader accepts can be written, though without the payload's gaps, and is the same when read again.
    private static bool CanBeWritten(MaterialPayloadContent content, AssetId[] dependencies) =>
        MaterialPayload.Read(MaterialPayload.Write(content), dependencies).TryGetValue(out MaterialPayloadContent? again)
        && again.Parameters.SequenceEqual(content.Parameters) && again.Textures.SequenceEqual(content.Textures)
        && again == content with { Parameters = again.Parameters, Textures = again.Textures };

    private static bool SameHeader(MaterialPayloadContent content, byte[] p) =>
        ((byte)content.Kind, (byte)content.Blend, (byte)content.Filter) == (p[2], p[3], p[4])
        && content.Shader == (p[2] == 0 ? AssetId.Parse(Shader) : default)
        && content.EntryPoint == Encoding.Latin1.GetString(p, 32 + (32 * p[5]) + (24 * p[6]), p[24]);

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    // Reads what follows a valid header a second time, from the note: the start of the first failure's message, or null and
    // the entries.
    private static (string? Failure, MaterialParameter2D[] Parameters, MaterialTextureEntry[] Textures) SecondReader(byte[] p, AssetId[] dependencies)
    {
        List<MaterialParameter2D> parameters = [];
        List<MaterialTextureEntry> textures = [];
        string strings = Encoding.Latin1.GetString(p[(32 + (32 * p[5]) + (24 * p[6]))..]);
        return (Failure(), [.. parameters], [.. textures]);

        string? Failure()
        {
            string entryPoint = strings[..p[24]];
            if (!entryPoint.All(IsNameCharacter) || (entryPoint.Length > 0 && char.IsAsciiDigit(entryPoint[0])))
            {
                return "EntryPoint byte";
            }

            for (int i = 0; i < p[5]; i++)
            {
                int at = 32 + (32 * i);
                if (NameFailure(at, $"Parameter{i} ", parameters.Select(q => q.Name), out string name) is { } failure)
                {
                    return failure;
                }

                float[] n = [.. Enumerable.Range(0, 6).Select(j => BitConverter.ToSingle(p, at + 8 + (4 * j)))];
                int used = p[at + 5] switch { 0 or 4 => 1, 1 => 2, _ => 4 };
                bool fits = n.All(float.IsFinite) && n[4] <= n[5] && n[..used].All(v => v >= n[4] && v <= n[5]) && n[used..4].All(v => v == 0f)
                    && (p[at + 5] != 3 || (n[4] == 0f && n[5] == 1f))
                    && (p[at + 5] != 4 || ((float[])[n[0], n[4], n[5]]).All(v => v == MathF.Round(v) && v is >= -16_777_216f and <= 16_777_216f));
                if (p[at + 5] > 4 || p[at + 6] + p[at + 7] != 0 || !fits)
                {
                    return p[at + 5] > 4 ? $"Parameter{i}: {p[at + 5]} is not" : p[at + 6] + p[at + 7] != 0 ? $"Parameter{i} Reserved" : $"Parameter{i}: ";
                }

                if (p[2] != 0)
                {
                    (string Name, byte Type, float Min, float Max) declared = (p[2] == 1 ? _bitmapText : _sdfText).FirstOrDefault(q => q.Name == name);
                    if (declared != (name, p[at + 5], n[4], n[5]))
                    {
                        return declared.Name is null ? $"Parameter{i} Name isn't" : declared.Type != p[at + 5] ? $"Parameter{i} Type" : $"Parameter{i} Min";
                    }
                }

                parameters.Add(new() { Name = name, Type = (MaterialParameterType)p[at + 5], Value = new Vector4(n[0], n[1], n[2], n[3]), Min = n[4], Max = n[5] });
            }

            for (int i = 0; i < p[6]; i++)
            {
                int at = 32 + (32 * p[5]) + (24 * i);
                if (NameFailure(at, $"Texture{i} ", textures.Select(q => q.Name), out string name) is { } failure)
                {
                    return failure;
                }

                _ = AssetId.TryParse(new Guid(p.AsSpan(at + 8, 16), bigEndian: true).ToString(), out AssetId id); // all zero: none
                string? broken = p[at + 5] + p[at + 6] + p[at + 7] != 0 ? "Reserved"
                    : id == default ? "Id is none"
                    : textures.Any(q => q.Id == id) ? $"Id {id} is also"
                    : !dependencies.Contains(id) ? $"Id {id}, expected" : null;
                if (broken is not null)
                {
                    return $"Texture{i} {broken}";
                }

                textures.Add(new() { Name = name, Id = id });
            }

            return p[2] == 0 && !dependencies.Contains(AssetId.Parse(Shader)) ? "Shader" : null;
        }

        string? NameFailure(int at, string entry, IEnumerable<string> earlier, out string name)
        {
            int length = p[at + 4];
            long end = BitConverter.ToUInt32(p, at) + (long)length;
            name = "";
            if (length is 0 or > 64 || end > strings.Length)
            {
                return length is 0 or > 64 ? $"{entry}NameLength {length}, " : $"{entry}NameLength {length} from";
            }

            name = strings[(int)(end - length)..(int)end];
            return !name.All(IsNameCharacter) ? entry + "Name byte" : earlier.Contains(name) ? entry + "Name is also" : null;
        }

        static bool IsNameCharacter(char c) => c == '_' || char.IsAsciiLetterOrDigit(c);
    }

    /// <summary>A list that asks for its items at every look at it: for its count, an item, or all.</summary>
    private sealed class ReadList<T>(Func<int, T[]> items) : IReadOnlyList<T>
    {
        private int _reads;

        public int Count => Next().Length;

        public T this[int index] => Next()[index];

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Next()).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private T[] Next() => items(_reads++);
    }
}
