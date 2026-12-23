using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using BrutalEngine.Rendering2D.Materials.Internal;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

/// <summary>The fixed part of a cooked material (docs/design/rendering2d-materials.md, section 4).</summary>
public sealed class MaterialHeaderTests
{
    // Every allowed character, and '_' twice: 64 characters.
    private const string LongestEntryPoint = "_ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_";
    private const string LastBitShader = "00000000-0000-0000-0000-000000000001";

    // The worked example's 107 bytes, copied from the note.
    private const string NoteExample =
        "01000000010101005d6a0c3e1f2b4c8d9e7a0b1c2d3e4f500800000013000000" +
        "08000000060000000000003f000000000000000000000000000000000000803f" +
        "0e00000005000000a1b2c3d4e5f64a7b8c9d0e1f2a3b4c5d646973736f6c7665616d6f756e746e6f697365";

    private static readonly float[] _half = [0.5f, 0f, 0f, 0f];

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

    // The offsets and lengths by hand: 32, 32 bytes for each parameter, 24 for each texture, then the names.
    [Theory]
    [InlineData("example", MaterialKind.Custom, MaterialBlend.PremultipliedAlpha, Filter.Linear, 1, 1, "dissolve", 64, 88, 107)]
    [InlineData("smallest custom", MaterialKind.Custom, MaterialBlend.Additive, Filter.Nearest, 0, 0, "a", 32, 32, 33)]
    [InlineData("largest custom", MaterialKind.Custom, MaterialBlend.Opaque, Filter.Linear, 16, 4, LongestEntryPoint, 544, 640, 760)]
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
}
