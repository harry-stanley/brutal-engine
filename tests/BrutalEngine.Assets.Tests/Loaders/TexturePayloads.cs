using System;
using System.Buffers.Binary;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets.Tests.Loaders;

/// <summary>
/// Cooked texture payloads (<c>TXTR</c>) for the tests, written from the table in docs/design/assets.md section 9. It
/// shares nothing with the reader under test and checks nothing, so a test can give any field any value.
/// </summary>
internal static class TexturePayloads
{
    /// <summary>A valid payload, whose texel bytes count up from 1.</summary>
    public static byte[] Create(int width, int height, TextureFormat format)
    {
        // The note's format values and texel sizes, as literals.
        (ushort code, int texelSize) = format switch
        {
            TextureFormat.Rgba8UnormSrgb => ((ushort)4, 4),
            TextureFormat.R8Unorm => ((ushort)1, 1),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a format of a cooked texture."),
        };
        return Create(version: 1, code, (uint)width, (uint)height, reserved: 0, width * height * texelSize);
    }

    /// <summary>A payload with these header fields and <paramref name="texelBytes"/> bytes after them, whatever the fields say.</summary>
    public static byte[] Create(ushort version, ushort format, uint width, uint height, uint reserved, int texelBytes)
    {
        byte[] payload = new byte[16 + texelBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0), version);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), format);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4), width);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(8), height);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(12), reserved);
        for (int i = 0; i < texelBytes; i++)
        {
            payload[16 + i] = (byte)(i + 1);
        }

        return payload;
    }
}
