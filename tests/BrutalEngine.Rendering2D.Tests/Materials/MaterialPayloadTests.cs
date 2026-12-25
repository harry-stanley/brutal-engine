using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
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
    }

    [Fact]
    public void Read_WorkedExample()
    {
        MaterialPayloadContent content = Read(new MaterialPayloadBuilder().Build()).Value;

        Assert.Equal((MaterialKind.Custom, AssetId.Parse(Shader), "dissolve"), (content.Kind, content.Shader, content.EntryPoint));
        Assert.Equal((MaterialBlend.PremultipliedAlpha, Filter.Linear), (content.Blend, content.Filter));
        Assert.Equal(new() { Name = "amount", Value = new Vector4(0.5f, 0f, 0f, 0f), Max = 1f }, Assert.Single(content.Parameters));
        Assert.Equal(new() { Name = "noise", Id = AssetId.Parse(Noise) }, Assert.Single(content.Textures));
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
        MaterialPayloadContent none = Read(Payload([])).Value;
        Assert.Equal((kind, default(AssetId), "", Filter.Linear), (none.Kind, none.Shader, none.EntryPoint, none.Filter));
        Assert.Empty(none.Parameters);
        Assert.Empty(none.Textures);
        Assert.Equal(table.Reverse().Select(Parameter), Read(Payload([.. table.Reverse()])).Value.Parameters);
        foreach ((string Name, byte Type, float Min, float Max) declared in table)
        {
            Assert.Equal(Parameter(declared), Assert.Single(Read(Payload([declared])).Value.Parameters));

            // Behind a valid one, so that the index isn't 0; each is a valid parameter of a custom material.
            (string Name, byte Type, float Min, float Max) other = declared.Name == table[0].Name ? table[1] : table[0];
            string foreign = $"Parameter1 Name isn't one of a {kind} material's parameters, expected {names}";
            AssertFails(foreign, Payload([other, declared with { Name = "tint" }]));
            AssertFails(foreign, Payload([other, declared with { Name = declared.Name.ToUpperInvariant() }]));

            byte type = declared.Type == 1 ? (byte)0 : (byte)1;
            AssertFails(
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
        AssertFails($"Parameter0 Min -2 and Max 2, expected {(kind == MaterialKind.SdfText ? "-1 and 1" : "-64 and 64")} for shadowOffset", Payload([foreignOffset]));
        AssertFails("Parameter0 Type 0, expected 1 (Float2) for shadowOffset", Payload([("shadowOffset", 0, -2f, 2f)]));
        Assert.Equal(kind == MaterialKind.SdfText, Read(Payload([_sdfText[0]])).IsSuccess);

        void AssertRange((string, byte, float, float) other, (string Name, byte Type, float Min, float Max) changed, (string Name, byte Type, float Min, float Max) declared) =>
            AssertFails(
                FormattableString.Invariant($"Parameter1 Min {changed.Min} and Max {changed.Max}, expected {declared.Min} and {declared.Max} for {declared.Name}"),
                Payload([other, changed]));

        byte[] Payload((string Name, byte Type, float Min, float Max)[] parameters) =>
            (MaterialPayloadBuilder.BuiltIn((byte)kind) with { Parameters = [.. parameters.Select(p => (p.Name, p.Type, _zero, p.Min, p.Max))] }).Build();

        static MaterialParameter2D Parameter((string Name, byte Type, float Min, float Max) p) =>
            new() { Name = p.Name, Type = (MaterialParameterType)p.Type, Min = p.Min, Max = p.Max };
    }

    // One Float2 of 0 in the range -1 to 1: its x is at 40, its w at 52, Min at 56 and Max at 60. Then what is read back
    // there, or the problem.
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
        if (problem is not null)
        {
            AssertFails("Parameter0: " + problem, payload);
            return;
        }

        MaterialParameter2D read = Assert.Single(Read(payload).Value.Parameters);
        float number = offset switch { 56 => read.Min, 60 => read.Max, _ => read.Value[(offset - 40) / 4] };
        Assert.Equal(expected, BitConverter.SingleToUInt32Bits(number));
    }

    [Fact]
    public void Lists_AreReadOnly()
    {
        MaterialPayloadContent content = Read(Pairs.Build()).Value;

        Assert.Throws<NotSupportedException>(() => ((IList<MaterialParameter2D>)content.Parameters)[0] = default);
        Assert.Throws<NotSupportedException>(() => ((IList<MaterialTextureEntry>)content.Textures)[0] = default);
        Assert.Equal(("first", "one"), (content.Parameters[0].Name, content.Textures[0].Name));
    }

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid =
        [
            Pairs.Build(),
            new MaterialPayloadBuilder().Build(),
            (MaterialPayloadBuilder.BuiltIn(1) with { Parameters = [.. _bitmapText.Select(p => (p.Name, p.Type, _zero, p.Min, p.Max))] }).Build(),
            (MaterialPayloadBuilder.BuiltIn(2) with { Parameters = [.. _sdfText.Select(p => (p.Name, p.Type, _zero, p.Min, p.Max))] }).Build(),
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
}
