using System;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>The checks of a cooked texture payload (docs/design/assets.md section 9).</summary>
public sealed class TextureHeaderTests
{
    /// <summary>Every defined format that a payload can't have, <c>Undefined</c> included.</summary>
    public static TheoryData<string, uint, ErrorKind, string> OtherFormats
    {
        get
        {
            TheoryData<string, uint, ErrorKind, string> rows = [];
            foreach (TextureFormat format in Enum.GetValues<TextureFormat>())
            {
                if (format is not (TextureFormat.R8Unorm or TextureFormat.Rgba8UnormSrgb))
                {
                    uint value = (uint)format;
                    rows.Add("Format", value, ErrorKind.Unsupported, $"Format {value}, expected 1 (R8Unorm) or 4 (Rgba8UnormSrgb)");
                }
            }

            return rows;
        }
    }

    [Theory]
    [InlineData(1, 1, TextureFormat.R8Unorm, 17)]
    [InlineData(1, 1, TextureFormat.Rgba8UnormSrgb, 20)]
    [InlineData(3, 5, TextureFormat.R8Unorm, 31)]
    [InlineData(3, 5, TextureFormat.Rgba8UnormSrgb, 76)]
    [InlineData(16_384, 1, TextureFormat.R8Unorm, 16_400)]
    [InlineData(16_384, 1, TextureFormat.Rgba8UnormSrgb, 65_552)]
    [InlineData(1, 16_384, TextureFormat.R8Unorm, 16_400)]
    public void Read_ValidPayload(int width, int height, TextureFormat format, int length)
    {
        byte[] payload = TexturePayloads.Create(width, height, format);
        Assert.Equal(length, payload.Length);

        Assert.Equal(new TextureHeader(width, height, format), TextureHeader.Read(payload).Value);
    }

    [Fact]
    public void Read_HandWrittenPayload()
    {
        // Written byte by byte from the design note's table, so every offset and the byte order are pinned.
        byte[] payload =
        [
            0x01, 0x00,             // Version 1
            0x04, 0x00,             // Format Rgba8UnormSrgb
            0x02, 0x01, 0x00, 0x00, // Width 258
            0x01, 0x00, 0x00, 0x00, // Height 1
            0x00, 0x00, 0x00, 0x00, // Reserved
            .. new byte[258 * 4],
        ];

        Assert.Equal(new TextureHeader(258, 1, TextureFormat.Rgba8UnormSrgb), TextureHeader.Read(payload).Value);
    }

    [Theory]
    [InlineData("length", 0u, ErrorKind.InvalidData, "length 0, shorter than the 16-byte header")]
    [InlineData("length", 1u, ErrorKind.InvalidData, "length 1, shorter than the 16-byte header")]
    [InlineData("length", 15u, ErrorKind.InvalidData, "length 15, shorter than the 16-byte header")]
    [InlineData("length", 16u, ErrorKind.InvalidData, "length 16, expected 40 (2 x 3 x 4 bytes after the header)")]
    [InlineData("length", 39u, ErrorKind.InvalidData, "length 39, expected 40 (2 x 3 x 4 bytes after the header)")]
    [InlineData("length", 41u, ErrorKind.InvalidData, "length 41, expected 40 (2 x 3 x 4 bytes after the header)")]
    [InlineData("Version", 0u, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData("Version", 2u, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("Version", 257u, ErrorKind.Unsupported, "Version 257, newer than this engine reads (1)")]
    [InlineData("Version", 65_535u, ErrorKind.Unsupported, "Version 65535, newer than this engine reads (1)")]
    [MemberData(nameof(OtherFormats))]
    [InlineData("Format", 17u, ErrorKind.Unsupported, "Format 17, expected 1 (R8Unorm) or 4 (Rgba8UnormSrgb)")]
    [InlineData("Format", 260u, ErrorKind.Unsupported, "Format 260, expected 1 (R8Unorm) or 4 (Rgba8UnormSrgb)")]
    [InlineData("Width", 0u, ErrorKind.InvalidData, "Width 0, expected 1 to 16384")]
    [InlineData("Width", 16_385u, ErrorKind.InvalidData, "Width 16385, expected 1 to 16384")]
    [InlineData("Width", 0xFFFF_FFFFu, ErrorKind.InvalidData, "Width 4294967295, expected 1 to 16384")]
    [InlineData("Height", 0u, ErrorKind.InvalidData, "Height 0, expected 1 to 16384")]
    [InlineData("Height", 16_385u, ErrorKind.InvalidData, "Height 16385, expected 1 to 16384")]
    [InlineData("Height", 0xFFFF_FFFFu, ErrorKind.InvalidData, "Height 4294967295, expected 1 to 16384")]
    [InlineData("Reserved", 1u, ErrorKind.InvalidData, "Reserved 0x00000001, expected 0")]
    [InlineData("Reserved", 0x8000_0000u, ErrorKind.InvalidData, "Reserved 0x80000000, expected 0")]
    public void Read_BrokenField_Fails(string field, uint value, ErrorKind kind, string message)
    {
        AssertFails(kind, message, Break((field, value)));
    }

    // Each check of the issue's list with the one after it.
    [Theory]
    [InlineData("length", 15u, "Version", 2u, ErrorKind.InvalidData, "length 15, shorter than the 16-byte header")]
    [InlineData("Version", 0u, "Format", 3u, ErrorKind.InvalidData, "Version 0, expected 1")]
    [InlineData("Version", 2u, "Format", 3u, ErrorKind.Unsupported, "Version 2, newer than this engine reads (1)")]
    [InlineData("Format", 3u, "Width", 0u, ErrorKind.Unsupported, "Format 3, expected 1 (R8Unorm) or 4 (Rgba8UnormSrgb)")]
    [InlineData("Width", 0u, "Height", 0u, ErrorKind.InvalidData, "Width 0, expected 1 to 16384")]
    [InlineData("Height", 16_385u, "Reserved", 1u, ErrorKind.InvalidData, "Height 16385, expected 1 to 16384")]
    [InlineData("Reserved", 1u, "length", 41u, ErrorKind.InvalidData, "Reserved 0x00000001, expected 0")]
    public void Read_ReportsTheFirstFailure(
        string first, uint firstValue, string second, uint secondValue, ErrorKind kind, string message)
    {
        AssertFails(kind, message, Break((first, firstValue), (second, secondValue)));
    }

    [Fact]
    public void Read_LargestSize_DoesNotOverflow()
    {
        byte[] payload = TexturePayloads.Create(version: 1, format: 4, 16_384, 16_384, reserved: 0, texelBytes: 16);

        AssertFails(
            ErrorKind.InvalidData, "length 32, expected 1073741840 (16384 x 16384 x 4 bytes after the header)", payload);
    }

    [Fact]
    public void Read_DoesNotAllocate()
    {
        byte[] color = TexturePayloads.Create(3, 5, TextureFormat.Rgba8UnormSrgb);
        byte[] gray = TexturePayloads.Create(3, 5, TextureFormat.R8Unorm);

        // Warm up, so first-use runtime work stays out of the window.
        long widths = ReadBoth(color, gray);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            widths += ReadBoth(color, gray);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1_001 * 6, widths);
    }

    private static int ReadBoth(byte[] color, byte[] gray) =>
        TextureHeader.Read(color).Value.Width + TextureHeader.Read(gray).Value.Width;

    private static void AssertFails(ErrorKind kind, string message, byte[] payload)
    {
        Result<TextureHeader> read = TextureHeader.Read(payload);

        Assert.True(read.IsFailure, read.ToString());
        Assert.Equal((kind, "texture payload: " + message), (read.Error.Kind, read.Error.Message));
    }

    // A valid 2 x 3 texel Rgba8UnormSrgb payload, 40 bytes long, with the given fields changed. "length" cuts it, or
    // adds zero bytes at its end.
    private static byte[] Break(params (string Field, uint Value)[] changes)
    {
        ushort version = 1;
        ushort format = 4;
        uint width = 2;
        uint height = 3;
        uint reserved = 0;
        int length = 40;
        foreach ((string field, uint value) in changes)
        {
            switch (field)
            {
                case "length":
                    length = (int)value;
                    break;
                case "Version":
                    version = (ushort)value;
                    break;
                case "Format":
                    format = (ushort)value;
                    break;
                case "Width":
                    width = value;
                    break;
                case "Height":
                    height = value;
                    break;
                case "Reserved":
                    reserved = value;
                    break;
                default:
                    throw new ArgumentException($"No field {field}.", nameof(changes));
            }
        }

        byte[] payload = TexturePayloads.Create(version, format, width, height, reserved, texelBytes: 24);
        Array.Resize(ref payload, length);
        return payload;
    }
}
