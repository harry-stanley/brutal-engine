using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Text.Unicode;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The checked header of a cooked shader payload, kind <c>SHDR</c> version 1 (docs/design/asset-pipeline.md, section 3).
/// The tables of the entry points, bindings and vertex inputs follow it, then the code, then the string table.
/// </summary>
/// <remarks>
/// The payload is little-endian, whatever the machine is. A header from <see cref="Read"/> fits its payload: the tables and
/// the string table are inside it, with room between them for the shortest code of every entry point. What they hold isn't
/// checked here, except for the compiler tag: <see cref="ShaderPayload"/> does that. So a gap between the last code and the
/// string table isn't seen either, though none is allowed: only the entry points' table tells where the code ends. The
/// source's hash isn't checked at all: there is no source to compare it with. Immutable; any thread may use it.
/// </remarks>
internal readonly record struct ShaderHeader
{
    /// <summary>The size of the header in bytes, and so the offset of the entry points' table.</summary>
    internal const int Size = 48;

    /// <summary>The size of an entry point's record in bytes.</summary>
    internal const int EntryPointSize = 24;

    /// <summary>The size of a binding's record in bytes.</summary>
    internal const int BindingSize = 16;

    /// <summary>The size of a vertex input's record in bytes.</summary>
    internal const int VertexInputSize = 12;

    /// <summary>The length of the shortest SPIR-V in bytes: its own header of five words.</summary>
    internal const int MinCodeLength = 20;

    /// <summary>What the message of every error starts with.</summary>
    internal const string MessagePrefix = "shader payload: ";

    // The offsets of the fields; Version is at 0 and the source's hash at 24.
    private const int FlagsOffset = 2;
    private const int EntryPointCountOffset = 4;
    private const int BindingCountOffset = 6;
    private const int VertexInputCountOffset = 8;
    private const int PushConstantSizeOffset = 10;
    private const int PushConstantStagesOffset = 12;
    private const int MatrixLayoutOffset = 14;
    private const int StringTableOffsetOffset = 16;
    private const int StringTableLengthOffset = 20;
    private const int CompilerTagOffsetOffset = 40;
    private const int CompilerTagLengthOffset = 44;
    private const int ReservedOffset = 46;

    private const int SupportedVersion = 1;
    private const int MaxEntryPoints = 16;
    private const int MaxBindings = 256;
    private const int MaxVertexInputs = 32;
    private const int MaxPushConstantSize = 256;
    private const ShaderStages AllStages = ShaderStages.Vertex | ShaderStages.Fragment | ShaderStages.Compute;

    /// <summary>The number of entry points, 1 to 16.</summary>
    public int EntryPointCount { get; init; }

    /// <summary>The number of bindings, 0 to 256.</summary>
    public int BindingCount { get; init; }

    /// <summary>The number of the vertex entry point's inputs, 0 to 32.</summary>
    public int VertexInputCount { get; init; }

    /// <summary>The size of the push constants in bytes: a multiple of 4 up to 256, 0 for none.</summary>
    public int PushConstantSize { get; init; }

    /// <summary>The stages that read the push constants; none exactly when their size is 0.</summary>
    public ShaderStages PushConstantStages { get; init; }

    /// <summary>Whether the code was compiled for row-major matrices, not for column-major ones.</summary>
    public bool IsRowMajor { get; init; }

    /// <summary>The offset of the string table in the payload, a multiple of 4.</summary>
    public int StringTableOffset { get; init; }

    /// <summary>The size of the string table in bytes. It ends the payload.</summary>
    public int StringTableLength { get; init; }

    /// <summary>The offset of the bindings' table in the payload.</summary>
    internal int BindingOffset => Size + (EntryPointSize * EntryPointCount);

    /// <summary>The offset of the vertex inputs' table in the payload.</summary>
    internal int VertexInputOffset => BindingOffset + (BindingSize * BindingCount);

    /// <summary>The offset of the first entry point's code in the payload, which is the end of the three tables.</summary>
    internal int CodeOffset => VertexInputOffset + (VertexInputSize * VertexInputCount);

    /// <summary>Checks the header of a whole payload, its length and its compiler tag, and reads it.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The header, or the first failed check's error. Its message names the field, its value and what is allowed. The
    /// checks, in order, each <see cref="ErrorKind.InvalidData"/> except for a newer version:
    /// <list type="number">
    /// <item>The payload is at least as long as the header.</item>
    /// <item>The version is 1; a newer one is <see cref="ErrorKind.Unsupported"/>.</item>
    /// <item>The flags are 0.</item>
    /// <item>There are 1 to 16 entry points, then at most 256 bindings, then at most 32 vertex inputs.</item>
    /// <item>The push constants' size is a multiple of 4 up to 256.</item>
    /// <item>Their stages are only vertex, fragment and compute; then there are none exactly when the size is 0.</item>
    /// <item>The matrix layout is 0 or 1.</item>
    /// <item>The reserved field is 0.</item>
    /// <item>
    /// The string table starts at a multiple of 4, after the three tables and at least 20 bytes of code for each entry
    /// point; then it ends exactly where the payload does.
    /// </item>
    /// <item>
    /// The compiler tag is inside the string table, then it is valid UTF-8. It may be empty, but an empty one isn't past
    /// the table's end either.
    /// </item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// Success allocates nothing; a failure allocates its message, which quotes no text from the payload, only numbers.
    /// </remarks>
    internal static Result<ShaderHeader> Read(ReadOnlySpan<byte> payload)
    {
        if (payload.Length < Size)
        {
            return Fail(ErrorKind.InvalidData, $"length {payload.Length}, shorter than the {Size}-byte header");
        }

        ushort version = ReadU16(payload, 0);
        if (version == 0)
        {
            return Fail(ErrorKind.InvalidData, $"Version 0, expected {SupportedVersion}");
        }

        if (version > SupportedVersion)
        {
            return Fail(ErrorKind.Unsupported, $"Version {version}, newer than this engine reads ({SupportedVersion})");
        }

        ushort flags = ReadU16(payload, FlagsOffset);
        if (flags != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Flags 0x{flags:x4}, expected 0");
        }

        ushort entryPoints = ReadU16(payload, EntryPointCountOffset);
        if (entryPoints is 0 or > MaxEntryPoints)
        {
            return Fail(ErrorKind.InvalidData, $"EntryPointCount {entryPoints}, expected 1 to {MaxEntryPoints}");
        }

        ushort bindings = ReadU16(payload, BindingCountOffset);
        if (bindings > MaxBindings)
        {
            return Fail(ErrorKind.InvalidData, $"BindingCount {bindings}, expected 0 to {MaxBindings}");
        }

        ushort vertexInputs = ReadU16(payload, VertexInputCountOffset);
        if (vertexInputs > MaxVertexInputs)
        {
            return Fail(ErrorKind.InvalidData, $"VertexInputCount {vertexInputs}, expected 0 to {MaxVertexInputs}");
        }

        ushort pushConstantSize = ReadU16(payload, PushConstantSizeOffset);
        if (pushConstantSize > MaxPushConstantSize || pushConstantSize % 4 != 0)
        {
            return Fail(ErrorKind.InvalidData, $"PushConstantSize {pushConstantSize}, expected a multiple of 4 from 0 to {MaxPushConstantSize}");
        }

        var stages = (ShaderStages)ReadU16(payload, PushConstantStagesOffset);
        if ((stages & ~AllStages) != 0)
        {
            return Fail(ErrorKind.InvalidData, $"PushConstantStages 0x{(int)stages:x4}, expected only the bits 1 (vertex), 2 (fragment) and 4 (compute)");
        }

        if ((stages == ShaderStages.None) != (pushConstantSize == 0))
        {
            return pushConstantSize == 0
                ? Fail(ErrorKind.InvalidData, $"PushConstantStages 0x{(int)stages:x4}, expected 0 for a PushConstantSize of 0")
                : Fail(ErrorKind.InvalidData, $"PushConstantStages 0, expected a stage for a PushConstantSize of {pushConstantSize}");
        }

        ushort matrixLayout = ReadU16(payload, MatrixLayoutOffset);
        if (matrixLayout > 1)
        {
            return Fail(ErrorKind.InvalidData, $"MatrixLayout {matrixLayout}, expected 0 (column-major) or 1 (row-major)");
        }

        ushort reserved = ReadU16(payload, ReservedOffset);
        if (reserved != 0)
        {
            return Fail(ErrorKind.InvalidData, $"Reserved 0x{reserved:x4}, expected 0");
        }

        // The sums of offsets and lengths are 64-bit, so that none can wrap to a place inside the payload.
        uint stringOffset = ReadU32(payload, StringTableOffsetOffset);
        int minStringOffset = Size + ((EntryPointSize + MinCodeLength) * entryPoints) + (BindingSize * bindings) + (VertexInputSize * vertexInputs);
        if (stringOffset < minStringOffset || stringOffset % 4 != 0)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"StringTableOffset {stringOffset}, expected a multiple of 4 from {minStringOffset} up, after {entryPoints} entry points with {MinCodeLength} bytes of code each, {bindings} bindings and {vertexInputs} vertex inputs");
        }

        uint stringLength = ReadU32(payload, StringTableLengthOffset);
        long stringEnd = (long)stringOffset + stringLength;
        if (stringEnd != payload.Length)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"StringTableLength {stringLength} from StringTableOffset {stringOffset} ends at {stringEnd}, expected {payload.Length}, the payload's length");
        }

        uint tagOffset = ReadU32(payload, CompilerTagOffsetOffset);
        ushort tagLength = ReadU16(payload, CompilerTagLengthOffset);
        long tagEnd = (long)tagOffset + tagLength;
        if (tagEnd > stringLength)
        {
            return Fail(
                ErrorKind.InvalidData,
                $"CompilerTagLength {tagLength} from CompilerTagOffset {tagOffset} ends at {tagEnd}, expected at most {stringLength}, the StringTableLength");
        }

        if (!Utf8.IsValid(payload.Slice((int)(stringOffset + tagOffset), tagLength)))
        {
            return Fail(ErrorKind.InvalidData, $"CompilerTag, {tagLength} bytes from {tagOffset} in the string table, expected valid UTF-8");
        }

        return new ShaderHeader
        {
            EntryPointCount = entryPoints,
            BindingCount = bindings,
            VertexInputCount = vertexInputs,
            PushConstantSize = pushConstantSize,
            PushConstantStages = stages,
            IsRowMajor = matrixLayout == 1,
            StringTableOffset = (int)stringOffset,
            StringTableLength = (int)stringLength,
        };
    }

    /// <summary>Reads a 16-bit field.</summary>
    internal static ushort ReadU16(ReadOnlySpan<byte> payload, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(payload[offset..]);

    /// <summary>Reads a 32-bit field.</summary>
    internal static uint ReadU32(ReadOnlySpan<byte> payload, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(payload[offset..]);

    private static EngineError Fail(ErrorKind kind, FormattableString detail) =>
        new(kind, string.Concat(MessagePrefix, detail.ToString(CultureInfo.InvariantCulture)));
}
