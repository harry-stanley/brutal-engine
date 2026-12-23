using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Materials.Internal;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>The fixed part of a cooked material (docs/design/rendering2d-materials.md, section 4).</summary>
public sealed class MaterialHeaderTests
{
    // Every allowed character, and '_' twice: 64 characters.
    private const string LongestEntryPoint = "_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_";
    private const string LastBitShader = "00000000-0000-0000-0000-000000000001";
    private const ulong Seed = 0x5EED_1016;

    // The worked example's 107 bytes, copied from the note.
    private const string NoteExample =
        "01000000010101005d6a0c3e1f2b4c8d9e7a0b1c2d3e4f500800000013000000" +
        "08000000060000000000003f000000000000000000000000000000000000803f" +
        "0e00000005000000a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d646973736f6c7665616d6f756e746e6f697365";

    private static readonly float[] _half = [0.5f, 0f, 0f, 0f];

    private static readonly string[] _payloads = ["example", "smallest custom", "largest custom", "bitmap text", "SDF text"];

    // The checks in the note's order, from 1 on: the error's kind and the field its message starts with.
    private static readonly (ErrorKind Kind, string Field)[] _checks =
    [
        default,
        (ErrorKind.InvalidData, "length"),
        (ErrorKind.InvalidData, "Version"),
        (ErrorKind.Unsupported, "Version"),
        (ErrorKind.InvalidData, "Kind"),
        (ErrorKind.InvalidData, "Blend"),
        (ErrorKind.InvalidData, "Filter"),
        (ErrorKind.InvalidData, "ParameterCount"),
        (ErrorKind.InvalidData, "TextureCount"),
        (ErrorKind.InvalidData, "Reserved at 7"),
        (ErrorKind.InvalidData, "Reserved at 26"),
        (ErrorKind.InvalidData, "Shader"),
        (ErrorKind.InvalidData, "EntryPointLength"),
        (ErrorKind.InvalidData, "length"),
        (ErrorKind.InvalidData, "EntryPointLength"),
        (ErrorKind.InvalidData, "EntryPoint byte"),
    ];

    /// <summary>A payload, its length, a number of string bytes or null to keep it, and the message.</summary>
    public static TheoryData<string, int, uint?, string> WrongLengths
    {
        get
        {
            TheoryData<string, int, uint?, string> rows = new()
            {
                { "example", 32, null, "length 32, expected 107 (32 + 32 x 1 parameters + 24 x 1 textures + 19 string bytes)" },
                { "example", 106, null, "length 106, expected 107 (32 + 32 x 1 parameters + 24 x 1 textures + 19 string bytes)" },
                { "example", 108, null, "length 108, expected 107 (32 + 32 x 1 parameters + 24 x 1 textures + 19 string bytes)" },
                { "bitmap text", 33, null, "length 33, expected 32 (32 + 32 x 0 parameters + 24 x 0 textures + 0 string bytes)" },
                { "largest custom", 759, null, "length 759, expected 760 (32 + 32 x 16 parameters + 24 x 4 textures + 120 string bytes)" },

                // In 32 bits the second sum is 87, the payload's length.
                { "example", 107, 0xFFFF_FFFF, "length 107, expected 4294967383 (32 + 32 x 1 parameters + 24 x 1 textures + 4294967295 string bytes)" },
                { "example", 87, 0xFFFF_FFFF, "length 87, expected 4294967383 (32 + 32 x 1 parameters + 24 x 1 textures + 4294967295 string bytes)" },
            };
            for (int length = 0; length < 32; length++)
            {
                rows.Add("example", length, null, $"length {length}, shorter than the 32-byte header");
            }

            return rows;
        }
    }

    [Fact]
    public void Builder_MakesTheNotesExample() =>
        Assert.Equal(NoteExample, Convert.ToHexStringLower(new MaterialPayloadBuilder().Build()));

    [Fact]
    public void Builder_CountsBytesAndThrowsForWhatItCantWrite()
    {
        // U+00E9 has two bytes in UTF-8, so 127 of them and one letter are 255: the most that a name's length can be.
        MaterialPayloadBuilder longest = Named("a" + new string('\u00E9', 127));
        byte[] payload = longest.Build();
        Assert.Equal((255, 8 + 255), (payload[36], BitConverter.ToInt32(payload, 28)));
        Assert.Equal((byte[])[(byte)'a', 0xC3, 0xA9], payload[72..75]);

        Assert.Throws<OverflowException>(() => Named(new string('\u00E9', 128)).Build());
        Assert.Throws<EncoderFallbackException>(() => Named("\uD800").Build());
        Assert.Throws<InvalidOperationException>(() => new MaterialPayloadBuilder { Parameters = [("a", 0, [0f, 0f, 0f], 0f, 1f)] }.Build());
        Assert.Throws<InvalidOperationException>(() => new MaterialPayloadBuilder { Shader = "00" }.Build());
        Assert.Throws<ArgumentOutOfRangeException>(() => MaterialPayloadBuilder.Replace(new byte[4], 0, 1, 256));

        static MaterialPayloadBuilder Named(string name) => new() { Parameters = [(name, 0, _half, 0f, 1f)], Textures = [] };
    }

    // The offsets and lengths by hand: 32, 32 bytes for each parameter, 24 for each texture, then the names.
    [Theory]
    [InlineData("example", MaterialKind.Custom, MaterialBlend.PremultipliedAlpha, Filter.Linear, 1, 1, "dissolve", 64, 88, 107)]
    [InlineData("smallest custom", MaterialKind.Custom, MaterialBlend.Additive, Filter.Nearest, 0, 0, "a", 32, 32, 33)]
    [InlineData("largest custom", MaterialKind.Custom, MaterialBlend.Opaque, Filter.Linear, 16, 4, LongestEntryPoint, 544, 640, 760)]
    [InlineData("long names", MaterialKind.Custom, MaterialBlend.PremultipliedAlpha, Filter.Linear, 16, 0, "main_fragment", 544, 544, 1581)] // 1,037 string bytes
    [InlineData("bitmap text", MaterialKind.BitmapText, MaterialBlend.PremultipliedAlpha, Filter.Linear, 0, 0, "", 32, 32, 32)]
    [InlineData("SDF text", MaterialKind.SdfText, MaterialBlend.Opaque, Filter.Linear, 16, 0, "", 544, 544, 592)]
    public void Read_ValidPayload(
        string name, MaterialKind kind, MaterialBlend blend, Filter filter, int parameters, int textures, string entryPoint, int textureOffset, int stringOffset, int length)
    {
        byte[] payload = Payload(name).Build();
        Assert.Equal(length, payload.Length);

        MaterialHeader header = MaterialHeader.Read(payload).Value;

        MaterialHeader expected = new()
        {
            Kind = kind,
            Blend = blend,
            Filter = filter,
            ParameterCount = parameters,
            TextureCount = textures,
            Shader = kind != MaterialKind.Custom ? default
                : AssetId.Parse(name == "smallest custom" ? LastBitShader : "5d6a0c3e-1f2b-4c8d-9e7a-0b1c2d3e4f50"),
            EntryPointLength = entryPoint.Length,
            StringBytes = length - stringOffset,
        };
        Assert.Equal(expected, header);
        Assert.Equal((textureOffset, stringOffset), (header.TextureOffset, header.StringOffset));
        Assert.Equal(entryPoint, Encoding.ASCII.GetString(MaterialHeader.EntryPoint(payload, header)));
    }

    // Each row changes one field: its offset, its size and its new value.
    [Theory]
    [InlineData("example", new uint[] { 0, 2, 0 }, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData("example", new uint[] { 0, 2, 2 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("example", new uint[] { 0, 2, 257 }, ErrorKind.Unsupported, "Version 257, newer than this engine reads (1)")]
    [InlineData("example", new uint[] { 0, 2, 65_535 }, ErrorKind.Unsupported, "Version 65535, newer than this engine reads (1)")]
    [InlineData("example", new uint[] { 2, 1, 3 }, ErrorKind.InvalidData, "Kind 3, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("SDF text", new uint[] { 2, 1, 255 }, ErrorKind.InvalidData, "Kind 255, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("example", new uint[] { 3, 1, 3 }, ErrorKind.InvalidData, "Blend 3, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("bitmap text", new uint[] { 3, 1, 255 }, ErrorKind.InvalidData, "Blend 255, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("example", new uint[] { 4, 1, 2 }, ErrorKind.InvalidData, "Filter 2, expected 0 (nearest) or 1 (linear)")]
    [InlineData("bitmap text", new uint[] { 4, 1, 0 }, ErrorKind.InvalidData, "Filter 0, expected 1 (linear) for a built-in kind")]
    [InlineData("SDF text", new uint[] { 4, 1, 0 }, ErrorKind.InvalidData, "Filter 0, expected 1 (linear) for a built-in kind")]
    [InlineData("SDF text", new uint[] { 4, 1, 2 }, ErrorKind.InvalidData, "Filter 2, expected 1 (linear) for a built-in kind")]
    [InlineData("example", new uint[] { 5, 1, 17 }, ErrorKind.InvalidData, "ParameterCount 17, expected 0 to 16")]
    [InlineData("SDF text", new uint[] { 5, 1, 17 }, ErrorKind.InvalidData, "ParameterCount 17, expected 0 to 16")]
    [InlineData("example", new uint[] { 6, 1, 5 }, ErrorKind.InvalidData, "TextureCount 5, expected 0 to 4")]
    [InlineData("bitmap text", new uint[] { 6, 1, 1 }, ErrorKind.InvalidData, "TextureCount 1, expected 0 for a built-in kind")]
    [InlineData("SDF text", new uint[] { 6, 1, 5 }, ErrorKind.InvalidData, "TextureCount 5, expected 0 for a built-in kind")]
    [InlineData("example", new uint[] { 7, 1, 1 }, ErrorKind.InvalidData, "Reserved at 7 is 0x01, expected 0")]
    [InlineData("example", new uint[] { 7, 1, 0x80 }, ErrorKind.InvalidData, "Reserved at 7 is 0x80, expected 0")]
    [InlineData("example", new uint[] { 26, 2, 1 }, ErrorKind.InvalidData, "Reserved at 26 is 0x0001, expected 0")]
    [InlineData("bitmap text", new uint[] { 26, 2, 0x8000 }, ErrorKind.InvalidData, "Reserved at 26 is 0x8000, expected 0")]
    [InlineData("example", new uint[] { 8, 4, 0, 12, 4, 0, 16, 4, 0, 20, 4, 0 }, ErrorKind.InvalidData, "Shader is none, expected an asset's id for a custom material")]
    [InlineData("bitmap text", new uint[] { 8, 1, 1 }, ErrorKind.InvalidData, "Shader 01000000-0000-0000-0000-000000000000, expected none for a built-in kind")]
    [InlineData("SDF text", new uint[] { 23, 1, 1 }, ErrorKind.InvalidData, "Shader 00000000-0000-0000-0000-000000000001, expected none for a built-in kind")]
    [InlineData("example", new uint[] { 24, 2, 0 }, ErrorKind.InvalidData, "EntryPointLength 0, expected 1 to 64 for a custom material")]
    [InlineData("largest custom", new uint[] { 24, 2, 65 }, ErrorKind.InvalidData, "EntryPointLength 65, expected 1 to 64 for a custom material")]
    [InlineData("example", new uint[] { 24, 2, 0x0108 }, ErrorKind.InvalidData, "EntryPointLength 264, expected 1 to 64 for a custom material")]
    [InlineData("bitmap text", new uint[] { 24, 2, 1 }, ErrorKind.InvalidData, "EntryPointLength 1, expected 0 for a built-in kind")]
    [InlineData("SDF text", new uint[] { 24, 2, 1 }, ErrorKind.InvalidData, "EntryPointLength 1, expected 0 for a built-in kind")]
    // The other side of this limit is the smallest custom material itself, whose name is all of its string bytes.
    [InlineData("smallest custom", new uint[] { 24, 2, 2 }, ErrorKind.InvalidData, "EntryPointLength 2, expected at most the 1 string bytes")]
    public void Read_BrokenField_Fails(string name, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(name, changes));

    [Fact]
    public void Read_EntryPointCharacters()
    {
        const string Letters = "_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        foreach (int place in new[] { 0, 1, 7 })
        {
            string allowed = place == 0 ? Letters : Letters + "0123456789";
            for (uint value = 0; value <= 255; value++)
            {
                byte[] payload = Broken("example", [88 + (uint)place, 1, value]);
                if (allowed.Contains((char)value, StringComparison.Ordinal))
                {
                    Assert.True(MaterialHeader.Read(payload).IsSuccess, $"byte {value} at {place}");
                }
                else
                {
                    AssertFails(
                        ErrorKind.InvalidData,
                        $"EntryPoint byte {place} is 0x{value:x2}, expected ASCII letters, digits and underscores, not starting with a digit",
                        payload);
                }
            }
        }
    }

    // Each check with the one after it, both broken; -1 keeps the length.
    [Theory]
    [InlineData("example", 31, new uint[] { 0, 2, 2 }, ErrorKind.InvalidData, "length 31, shorter than the 32-byte header")]
    [InlineData("example", -1, new uint[] { 0, 2, 0, 2, 1, 3 }, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData("example", -1, new uint[] { 0, 2, 2, 2, 1, 3 }, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("example", -1, new uint[] { 2, 1, 3, 3, 1, 3 }, ErrorKind.InvalidData, "Kind 3, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    // Every rule that depends on the kind is broken too, whichever kind it is taken for.
    [InlineData("example", -1, new uint[] { 2, 1, 3, 4, 1, 2, 6, 1, 5, 24, 2, 65 }, ErrorKind.InvalidData, "Kind 3, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)")]
    [InlineData("example", -1, new uint[] { 3, 1, 3, 4, 1, 2 }, ErrorKind.InvalidData, "Blend 3, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)")]
    [InlineData("example", -1, new uint[] { 4, 1, 2, 5, 1, 17 }, ErrorKind.InvalidData, "Filter 2, expected 0 (nearest) or 1 (linear)")]
    [InlineData("example", -1, new uint[] { 5, 1, 17, 6, 1, 5 }, ErrorKind.InvalidData, "ParameterCount 17, expected 0 to 16")]
    [InlineData("example", -1, new uint[] { 6, 1, 5, 7, 1, 1 }, ErrorKind.InvalidData, "TextureCount 5, expected 0 to 4")]
    [InlineData("example", -1, new uint[] { 7, 1, 1, 26, 2, 1 }, ErrorKind.InvalidData, "Reserved at 7 is 0x01, expected 0")]
    [InlineData("bitmap text", -1, new uint[] { 26, 2, 1, 8, 1, 1 }, ErrorKind.InvalidData, "Reserved at 26 is 0x0001, expected 0")]
    [InlineData("bitmap text", -1, new uint[] { 8, 1, 1, 24, 2, 1 }, ErrorKind.InvalidData, "Shader 01000000-0000-0000-0000-000000000000, expected none for a built-in kind")]
    [InlineData("example", 108, new uint[] { 24, 2, 65 }, ErrorKind.InvalidData, "EntryPointLength 65, expected 1 to 64 for a custom material")]
    [InlineData("smallest custom", 34, new uint[] { 24, 2, 2 }, ErrorKind.InvalidData, "length 34, expected 33 (32 + 32 x 0 parameters + 24 x 0 textures + 1 string bytes)")]
    [InlineData("smallest custom", -1, new uint[] { 24, 2, 2, 32, 1, '1' }, ErrorKind.InvalidData, "EntryPointLength 2, expected at most the 1 string bytes")]
    [InlineData("example", -1, new uint[] { 90, 1, '-', 93, 1, '.' }, ErrorKind.InvalidData, "EntryPoint byte 2 is 0x2d, expected ASCII letters, digits and underscores, not starting with a digit")]
    public void Read_ReportsTheFirstFailure(string name, int length, uint[] changes, ErrorKind kind, string message) =>
        AssertFails(kind, message, Broken(name, changes, length));

    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void Read_WrongLength_Fails(string name, int length, uint? stringBytes, string message) =>
        AssertFails(ErrorKind.InvalidData, message, Broken(name, stringBytes is { } value ? [28, 4, value] : [], length));

    [Fact]
    public void AnyBytes_NeverThrow()
    {
        byte[][] valid = [.. _payloads.Select(name => Payload(name).Build())];
        int[] reached = new int[_checks.Length];
        for (uint stream = 0; stream < 20_000; stream++)
        {
            PCG pcg = new(stream, Seed);
            byte[] payload = stream % 5 == 0 ? Random(pcg) : Damaged(valid[Next(pcg, valid.Length)], pcg);
            int check = FirstFailure(payload);
            reached[check]++;

            Result<MaterialHeader> read = MaterialHeader.Read(payload);

            bool same = check == 0
                ? read.TryGetValue(out MaterialHeader header) && header.ParameterCount == payload[5] && header.StringOffset + header.StringBytes == payload.Length
                : read.TryGetError(out EngineError error) && error.Kind == _checks[check].Kind
                    && error.Message.StartsWith($"material payload: {_checks[check].Field} ", StringComparison.Ordinal);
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
        int bytes = ReadAll(payloads);
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 1_000; i++)
        {
            bytes += ReadAll(payloads);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(1_001 * (8 + 1 + 64), bytes);

        static int ReadAll(byte[][] payloads)
        {
            int bytes = 0;
            foreach (byte[] payload in payloads)
            {
                MaterialHeader header = MaterialHeader.Read(payload).Value;
                bytes += MaterialHeader.EntryPoint(payload, header).Length;
            }

            return bytes;
        }
    }

    private static MaterialPayloadBuilder Payload(string name) => name switch
    {
        "example" => new(),
        "smallest custom" => new() { Blend = 1, Filter = 0, Shader = LastBitShader, EntryPoint = "a", Parameters = [], Textures = [] },
        "largest custom" => new()
        {
            Blend = 2,
            EntryPoint = LongestEntryPoint,
            Parameters = Parameters(16),
            Textures = [.. Enumerable.Range(1, 4).Select(i => ($"t{i}", $"a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5{i}"))],
        },
        "long names" => new()
        {
            EntryPoint = "main_fragment",
            Parameters = [.. Enumerable.Range(10, 16).Select(i => ($"p{i}".PadRight(64, '_'), (byte)0, _half, 0f, 1f))],
            Textures = [],
        },
        "bitmap text" => MaterialPayloadBuilder.BuiltIn(1),
        "SDF text" => MaterialPayloadBuilder.BuiltIn(2) with { Blend = 2, Parameters = Parameters(16) },
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such payload."),
    };

    // Names of three characters: p10, p11 and so on.
    private static IReadOnlyList<(string Name, byte Type, float[] Value, float Min, float Max)> Parameters(int count) =>
        [.. Enumerable.Range(10, count).Select(i => ($"p{i}", (byte)0, _half, 0f, 1f))];

    // The changes are an offset, a size and a value each. A length cuts the payload or adds zeros; -1 keeps it.
    private static byte[] Broken(string name, uint[] changes, int length = -1)
    {
        byte[] payload = Payload(name).Build();
        for (int i = 0; i < changes.Length; i += 3)
        {
            MaterialPayloadBuilder.Replace(payload, (int)changes[i], (int)changes[i + 1], changes[i + 2]);
        }

        if (length >= 0)
        {
            Array.Resize(ref payload, length);
        }

        return payload;
    }

    private static void AssertFails(ErrorKind kind, string message, byte[] payload)
    {
        Result<MaterialHeader> read = MaterialHeader.Read(payload);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((kind, "material payload: " + message), (read.Error.Kind, read.Error.Message));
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

    // One to three bytes changed, mostly in the fixed part, half of them to a small number; one time in four the length too.
    private static byte[] Damaged(byte[] valid, PCG pcg)
    {
        byte[] payload = [.. valid];
        for (int i = Next(pcg, 3); i >= 0; i--)
        {
            int offset = Next(pcg, Next(pcg, 3) == 0 ? payload.Length : 32);
            payload[offset] = (byte)Next(pcg, Next(pcg, 2) == 0 ? 4 : 256);
        }

        if (Next(pcg, 4) == 0)
        {
            Array.Resize(ref payload, Next(pcg, payload.Length + 4));
        }

        return payload;
    }

    private static int Next(PCG pcg, int count) => Gen.Int[0, count - 1].Generate(pcg, null, out _);

    // A second reader, from the note's table and order: the place in _checks of the first one that fails, or 0.
    private static int FirstFailure(byte[] p)
    {
        if (p.Length < 32)
        {
            return 1;
        }

        int version = p[0] + (256 * p[1]);
        bool custom = p[2] == 0;
        bool noShader = p[8..24].All(b => b == 0);
        int entryPoint = p[24] + (256 * p[25]);
        long strings = p[28] + (256L * p[29]) + (65_536L * p[30]) + (16_777_216L * p[31]);
        bool[] failed =
        [
            version == 0,
            version > 1,
            p[2] is not (0 or 1 or 2),
            p[3] is not (0 or 1 or 2),
            !(p[4] == 1 || (p[4] == 0 && custom)),
            p[5] > 16,
            p[6] > (custom ? 4 : 0),
            p[7] != 0,
            p[26] != 0 || p[27] != 0,
            custom == noShader,
            custom ? entryPoint is < 1 or > 64 : entryPoint != 0,
            p.Length != 32 + (32 * p[5]) + (24 * p[6]) + strings,
            entryPoint > strings,
        ];
        int first = Array.IndexOf(failed, true);
        if (first >= 0)
        {
            return first + 2;
        }

        string name = Encoding.Latin1.GetString(p, 32 + (32 * p[5]) + (24 * p[6]), entryPoint);
        return name.All(c => LongestEntryPoint.Contains(c, StringComparison.Ordinal)) && !(custom && name[0] is >= '0' and <= '9') ? 0 : 15;
    }
}
