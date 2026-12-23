using System;
using System.Buffers.Binary;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// The checked header of a cooked texture payload, kind <c>TXTR</c> version 1 (docs/design/assets.md section 9). The
/// texels are the payload's bytes from <see cref="Size"/> on: rows from top to bottom, tightly packed.
/// </summary>
/// <param name="Width">The width in texels, 1 to 16,384.</param>
/// <param name="Height">The height in texels, 1 to 16,384.</param>
/// <param name="Format"><see cref="TextureFormat.Rgba8UnormSrgb"/> or <see cref="TextureFormat.R8Unorm"/>.</param>
/// <remarks>
/// The payload is little-endian, whatever the machine is, and may start at any address, because it can be a slice of a
/// larger buffer. Immutable; any thread may use it.
/// </remarks>
internal readonly record struct TextureHeader(int Width, int Height, TextureFormat Format)
{
    /// <summary>The header's size in bytes, and so the offset of the texels.</summary>
    internal const int Size = 16;

    // The offsets of the fields; Version is at 0.
    private const int FormatOffset = 2;
    private const int WidthOffset = 4;
    private const int HeightOffset = 8;
    private const int ReservedOffset = 12;

    private const int SupportedVersion = 1;
    private const int MaxDimension = 16_384;

    /// <summary>Checks a whole payload and reads its header. Creates nothing on a device.</summary>
    /// <param name="payload">The whole payload, header and texels.</param>
    /// <returns>
    /// The header, or the first failed check's error. Its message names the field, its value and what is allowed. The
    /// checks, in order:
    /// <list type="number">
    /// <item><see cref="ErrorKind.InvalidData"/>: the payload is shorter than the header.</item>
    /// <item>
    /// The version is 1: <see cref="ErrorKind.InvalidData"/> for 0, <see cref="ErrorKind.Unsupported"/> for a newer one.
    /// </item>
    /// <item><see cref="ErrorKind.Unsupported"/>: the format is neither of the two above.</item>
    /// <item><see cref="ErrorKind.InvalidData"/>: the width, then the height, isn't 1 to 16,384.</item>
    /// <item><see cref="ErrorKind.InvalidData"/>: the reserved field isn't 0.</item>
    /// <item><see cref="ErrorKind.InvalidData"/>: the payload isn't exactly the header and the texels.</item>
    /// </list>
    /// </returns>
    /// <remarks>Success allocates nothing; a failure allocates its message.</remarks>
    internal static Result<TextureHeader> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < Size)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, shorter than the {Size}-byte header");
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        ushort formatValue = BinaryPrimitives.ReadUInt16LittleEndian(payload[FormatOffset..]);
        var format = (TextureFormat)formatValue;
        int texelSize = format switch
        {
            TextureFormat.R8Unorm => 1,
            TextureFormat.Rgba8UnormSrgb => 4,
            _ => 0,
        };
        if (texelSize == 0)
        {
            return Fail(ErrorKind.Unsupported, $"Format {formatValue}, expected 1 (R8Unorm) or 4 (Rgba8UnormSrgb)");
        }

        uint width = BinaryPrimitives.ReadUInt32LittleEndian(payload[WidthOffset..]);
        if (width is 0 or > MaxDimension)
        {
            return Fail(ErrorKind.InvalidData, $"Width {width}, expected 1 to {MaxDimension}");
        }

        uint height = BinaryPrimitives.ReadUInt32LittleEndian(payload[HeightOffset..]);
        if (height is 0 or > MaxDimension)
        {
            return Fail(ErrorKind.InvalidData, $"Height {height}, expected 1 to {MaxDimension}");
        }

        uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(payload[ReservedOffset..]);
        if (reserved != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved 0x{reserved:x8}, expected 0");
        }

        // At most 2^30 + 16 by the limits above; 64-bit, so that a higher limit can't make it wrap.
        long length = Size + ((long)width * height * texelSize);
        if (payload.Length != length)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"length {payload.Length}, expected {length} ({width} x {height} x {texelSize} bytes after the header)");
        }

        return new TextureHeader((int)width, (int)height, format);
    }

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat("texture payload: ", detail.ToString(CultureInfo.InvariantCulture)));
}
