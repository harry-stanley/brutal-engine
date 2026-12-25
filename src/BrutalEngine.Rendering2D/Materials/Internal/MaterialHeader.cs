using System;
using System.Buffers.Binary;
using System.Globalization;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The checked fixed part of a cooked material payload, kind <c>MATL</c> version 1
/// (docs/design/rendering2d-materials.md, section 4). The records of the parameters and textures and the string table
/// follow it.
/// </summary>
/// <remarks>
/// The payload is little-endian, whatever the machine is. A header from <see cref="Read"/> fits its payload: the records
/// and the strings are inside it, and nothing is after them. What they hold isn't checked here, except for the entry
/// point. Nor is whether the shader is one of the asset's dependencies. Immutable; any thread may use it.
/// </remarks>
internal readonly record struct MaterialHeader
{
    /// <summary>The size of the fixed part in bytes, and so the offset of the parameters' records.</summary>
    internal const int Size = 32;

    /// <summary>The size of a parameter's record in bytes.</summary>
    internal const int ParameterSize = 32;

    /// <summary>The size of a texture's record in bytes.</summary>
    internal const int TextureSize = 24;

    // The offsets of the fields; Version is at 0.
    private const int KindOffset = 2;
    private const int BlendOffset = 3;
    private const int FilterOffset = 4;
    private const int ParameterCountOffset = 5;
    private const int TextureCountOffset = 6;
    private const int ReservedByteOffset = 7;
    private const int ShaderOffset = 8;
    private const int EntryPointLengthOffset = 24;
    private const int ReservedFieldOffset = 26;
    private const int StringBytesOffset = 28;

    private const int SupportedVersion = 1;
    private const int MaxParameters = 16;
    private const int MaxTextures = 4;
    private const int MaxEntryPointLength = 64;

    /// <summary>Which shader the material draws with.</summary>
    public MaterialKind Kind { get; init; }

    /// <summary>How the output combines with the target.</summary>
    public MaterialBlend Blend { get; init; }

    /// <summary>How the textures are sampled; <see cref="Filter.Linear"/> for a built-in kind, which ignores it.</summary>
    public Filter Filter { get; init; }

    /// <summary>The number of parameters, 0 to 16.</summary>
    public int ParameterCount { get; init; }

    /// <summary>The number of textures, 0 to 4; 0 for a built-in kind.</summary>
    public int TextureCount { get; init; }

    /// <summary>The shader asset of a custom material; none for a built-in kind.</summary>
    public AssetId Shader { get; init; }

    /// <summary>The length of the entry point's name in bytes: 1 to 64 for a custom material, 0 for a built-in kind.</summary>
    public int EntryPointLength { get; init; }

    /// <summary>The size of the string table in bytes. It starts with the entry point's name.</summary>
    public int StringBytes { get; init; }

    /// <summary>The offset of the textures' records in the payload.</summary>
    public int TextureOffset => Size + (ParameterSize * ParameterCount);

    /// <summary>The offset of the string table in the payload.</summary>
    public int StringOffset => TextureOffset + (TextureSize * TextureCount);

    /// <summary>Checks the fixed part of a whole payload, its length and its entry point's name, and reads it.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The header, or the first failed check's error. Its message names the field, its value and what is allowed. The
    /// checks, in order, each <see cref="ErrorKind.InvalidData"/> except for a newer version:
    /// <list type="number">
    /// <item>The payload is at least as long as the fixed part.</item>
    /// <item>The version is 1; a newer one is <see cref="ErrorKind.Unsupported"/>.</item>
    /// <item>The kind, then the blend, then the filter has a defined value, and the filter of a built-in kind is linear.</item>
    /// <item>There are at most 16 parameters, then at most 4 textures, and none for a built-in kind.</item>
    /// <item>The reserved byte at offset 7, then the reserved field at offset 26 is 0.</item>
    /// <item>The shader's id is set for a custom material, and isn't for a built-in kind.</item>
    /// <item>The entry point's length is 1 to 64 for a custom material, and 0 for a built-in kind.</item>
    /// <item>
    /// The payload is exactly the fixed part, the records and the strings; then the entry point isn't longer than the
    /// strings.
    /// </item>
    /// <item>The entry point has only ASCII letters, digits and underscores, and doesn't start with a digit.</item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// Success allocates nothing; a failure allocates its message, which quotes no text from the payload, only numbers and
    /// the shader's id.
    /// </remarks>
    internal static Result<MaterialHeader> Read(ReadOnlySpan<byte> payload)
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

        byte kind = payload[KindOffset];
        if (kind > (byte)MaterialKind.SdfText)
        {
            return Fail(ErrorKind.InvalidData, $"Kind {kind}, expected 0 (custom), 1 (bitmap text) or 2 (SDF text)");
        }

        // Any other value is a built-in kind from here on.
        bool isCustom = kind == (byte)MaterialKind.Custom;
        byte blend = payload[BlendOffset];
        if (blend > (byte)MaterialBlend.Opaque)
        {
            return Fail(ErrorKind.InvalidData, $"Blend {blend}, expected 0 (premultiplied alpha), 1 (additive) or 2 (opaque)");
        }

        byte filter = payload[FilterOffset];
        if (isCustom && filter > (byte)Filter.Linear)
        {
            return Fail(ErrorKind.InvalidData, $"Filter {filter}, expected 0 (nearest) or 1 (linear)");
        }

        if (!isCustom && filter != (byte)Filter.Linear)
        {
            return Fail(ErrorKind.InvalidData, $"Filter {filter}, expected 1 (linear) for a built-in kind");
        }

        byte parameters = payload[ParameterCountOffset];
        if (parameters > MaxParameters)
        {
            return Fail(ErrorKind.InvalidData, $"ParameterCount {parameters}, expected 0 to {MaxParameters}");
        }

        byte textures = payload[TextureCountOffset];
        if (isCustom && textures > MaxTextures)
        {
            return Fail(ErrorKind.InvalidData, $"TextureCount {textures}, expected 0 to {MaxTextures}");
        }

        if (!isCustom && textures != 0)
        {
            return Fail(ErrorKind.InvalidData, $"TextureCount {textures}, expected 0 for a built-in kind");
        }

        byte reservedByte = payload[ReservedByteOffset];
        if (reservedByte != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved at {ReservedByteOffset} is 0x{reservedByte:x2}, expected 0");
        }

        ushort reservedField = BinaryPrimitives.ReadUInt16LittleEndian(payload[ReservedFieldOffset..]);
        if (reservedField != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved at {ReservedFieldOffset} is 0x{reservedField:x4}, expected 0");
        }

        var shader = AssetId.ReadBytes(payload[ShaderOffset..]);
        if (isCustom == shader.IsNone)
        {
            return isCustom
                ? Fail(ErrorKind.InvalidData, $"Shader is none, expected an asset's id for a custom material")
                : Fail(ErrorKind.InvalidData, $"Shader {shader}, expected none for a built-in kind");
        }

        ushort entryPointLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[EntryPointLengthOffset..]);
        if (isCustom && entryPointLength is 0 or > MaxEntryPointLength)
        {
            return Fail(ErrorKind.InvalidData, $"EntryPointLength {entryPointLength}, expected 1 to {MaxEntryPointLength} for a custom material");
        }

        if (!isCustom && entryPointLength != 0)
        {
            return Fail(ErrorKind.InvalidData, $"EntryPointLength {entryPointLength}, expected 0 for a built-in kind");
        }

        // 64-bit, so that no number of string bytes can make the sum wrap to the payload's length.
        uint stringBytes = BinaryPrimitives.ReadUInt32LittleEndian(payload[StringBytesOffset..]);
        long length = Size + (ParameterSize * parameters) + (TextureSize * textures) + (long)stringBytes;
        if (payload.Length != length)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"length {payload.Length}, expected {length} ({Size} + {ParameterSize} x {parameters} parameters + {TextureSize} x {textures} textures + {stringBytes} string bytes)");
        }

        if (entryPointLength > stringBytes)
        {
            return Fail(ErrorKind.InvalidData, $"EntryPointLength {entryPointLength}, expected at most the {stringBytes} string bytes");
        }

        MaterialHeader header = new()
        {
            Kind = (MaterialKind)kind,
            Blend = (MaterialBlend)blend,
            Filter = (Filter)filter,
            ParameterCount = parameters,
            TextureCount = textures,
            Shader = shader,
            EntryPointLength = entryPointLength,
            StringBytes = (int)stringBytes,
        };
        ReadOnlySpan<byte> entryPoint = EntryPoint(payload, header);
        for (int i = 0; i < entryPoint.Length; i++)
        {
            char c = (char)entryPoint[i];
            if (c != '_' && !char.IsAsciiLetter(c) && (i == 0 || !char.IsAsciiDigit(c)))
            {
                return Fail(
                    ErrorKind.InvalidData,
                    $"EntryPoint byte {i} is 0x{entryPoint[i]:x2}, expected ASCII letters, digits and underscores, not starting with a digit");
            }
        }

        return header;
    }

    /// <summary>The bytes of the entry point's name, ASCII; none for a built-in kind.</summary>
    /// <param name="payload">The payload that <paramref name="header"/> was read from.</param>
    /// <param name="header">A header that <see cref="Read"/> returned.</param>
    /// <returns>A part of <paramref name="payload"/>, not a copy.</returns>
    /// <remarks>
    /// Nothing is checked again: with another payload, or one that has changed since, these are other bytes, or
    /// <see cref="ArgumentOutOfRangeException"/> is thrown.
    /// </remarks>
    internal static ReadOnlySpan<byte> EntryPoint(ReadOnlySpan<byte> payload, in MaterialHeader header) =>
        payload.Slice(header.StringOffset, header.EntryPointLength);

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat(MaterialRules.MessagePrefix, detail.ToString(CultureInfo.InvariantCulture)));
}
