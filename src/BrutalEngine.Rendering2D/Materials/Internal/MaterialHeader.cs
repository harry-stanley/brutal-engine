using System;
using System.Buffers.Binary;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using static System.FormattableString;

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

    /// <summary>The payload version that is read and written.</summary>
    internal const int SupportedVersion = 1;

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
            return Fail(Invariant($"length {payload.Length}, shorter than the {Size}-byte header"));
        }

        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(payload);
        if (version == 0)
        {
            return Fail(Invariant($"Version 0, expected {SupportedVersion}"));
        }

        if (version > SupportedVersion)
        {
            return Fail(Invariant($"Version {version}, newer than this engine reads ({SupportedVersion})"), ErrorKind.Unsupported);
        }

        byte kind = payload[KindOffset];
        byte blend = payload[BlendOffset];
        byte filter = payload[FilterOffset];
        byte parameters = payload[ParameterCountOffset];
        byte textures = payload[TextureCountOffset];
        byte reservedByte = payload[ReservedByteOffset];
        ushort reservedField = BinaryPrimitives.ReadUInt16LittleEndian(payload[ReservedFieldOffset..]);
        var shader = AssetId.ReadBytes(payload[ShaderOffset..]);
        ushort entryPointLength = BinaryPrimitives.ReadUInt16LittleEndian(payload[EntryPointLengthOffset..]);
        string? problem = MaterialRules.HeaderProblem(kind, blend, filter, parameters, textures)
            ?? (reservedByte == 0 ? null : Invariant($"Reserved at {ReservedByteOffset} is 0x{reservedByte:x2}, expected 0"))
            ?? (reservedField == 0 ? null : Invariant($"Reserved at {ReservedFieldOffset} is 0x{reservedField:x4}, expected 0"))
            ?? MaterialRules.ShaderProblem((MaterialKind)kind, shader, entryPointLength);
        if (problem is not null)
        {
            return Fail(problem);
        }

        // 64-bit, so that no number of string bytes can make the sum wrap to the payload's length.
        uint stringBytes = BinaryPrimitives.ReadUInt32LittleEndian(payload[StringBytesOffset..]);
        long length = Size + (ParameterSize * parameters) + (TextureSize * textures) + (long)stringBytes;
        if (payload.Length != length)
        {
            return Fail(Invariant(
                $"length {payload.Length}, expected {length} ({Size} + {ParameterSize} x {parameters} parameters + {TextureSize} x {textures} textures + {stringBytes} string bytes)"));
        }

        if (entryPointLength > stringBytes)
        {
            return Fail(Invariant($"EntryPointLength {entryPointLength}, expected at most the {stringBytes} string bytes"));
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
        problem = MaterialRules.EntryPointBytesProblem(EntryPoint(payload, header));
        return problem is null ? header : Fail(problem);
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

    private static EngineError Fail(string problem, ErrorKind kind = ErrorKind.InvalidData) =>
        new(kind, MaterialRules.MessagePrefix + problem);
}
