using System;
using System.Text;
using System.Text.Unicode;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>The place of an entry point's code in a shader payload.</summary>
/// <param name="Offset">Where the code starts, from the payload's start, a multiple of 4.</param>
/// <param name="Length">The length in bytes, a multiple of 4 and at least 20.</param>
internal readonly record struct ShaderCodeRange(int Offset, int Length);

/// <summary>
/// What a cooked shader contains, kind <c>SHDR</c> version 1 (docs/design/asset-pipeline.md, section 3), checked to its last
/// table. The bindings and the vertex inputs aren't read yet.
/// </summary>
/// <remarks>
/// <para>
/// It holds no bytes of the payload, which may change or go away after <see cref="Read"/>. The code itself stays in the
/// payload, at the places in <see cref="Code"/>. Nothing changes an instance after <see cref="Read"/>, and its arrays are
/// only for reading; any thread may use it.
/// </para>
/// <para>
/// Of the code only the length and the first word are checked. A driver may refuse the SPIR-V behind them, or do worse with
/// a hostile one, so a game loads shaders from its own packs only.
/// </para>
/// </remarks>
internal sealed class ShaderPayload
{
    // The offsets of the fields in an entry point's record; the stage is at 0. The thread group is three fields.
    private const int ThreadGroupOffset = 2;
    private const int EntryPointNameOffset = 8;
    private const int EntryPointReservedOffset = 14;
    private const int CodeOffsetOffset = 16;
    private const int CodeLengthOffset = 20;

    // A name's fields stand together in every record: its offset and its length, in the order of the table.
    private const int MaxNameLength = 256;
    private const uint SpirVMagic = 0x0723_0203;

    private ShaderPayload(in ShaderHeader header)
    {
        EntryPoints = new ShaderEntryPoint2D[header.EntryPointCount];
        Code = new ShaderCodeRange[header.EntryPointCount];
        PushConstantSize = header.PushConstantSize;
        PushConstantStages = header.PushConstantStages;
    }

    /// <summary>The entry points, 1 to 16, in the payload's order. No two have the same name.</summary>
    public ShaderEntryPoint2D[] EntryPoints { get; }

    /// <summary>The place of each entry point's code, by the entry point's index.</summary>
    public ShaderCodeRange[] Code { get; }

    /// <summary>The size of the push constants in bytes: a multiple of 4 up to 256, 0 for none.</summary>
    public int PushConstantSize { get; }

    /// <summary>The stages that read the push constants; none exactly when their size is 0.</summary>
    public ShaderStages PushConstantStages { get; }

    /// <summary>Checks and reads a whole payload.</summary>
    /// <param name="payload">The whole payload.</param>
    /// <returns>
    /// The payload's content, or the first failed check's error. An error of <see cref="ShaderHeader.Read"/>, which comes
    /// first, is returned as it is. Every other one is <see cref="ErrorKind.InvalidData"/>, and its message names the record
    /// and the field, such as <c>entryPoints[1].stage</c>, the value and what is allowed.
    /// </returns>
    internal static Result<ShaderPayload> Read(ReadOnlySpan<byte> payload)
    {
        Result<ShaderHeader> read = ShaderHeader.Read(payload);
        if (!read.TryGetValue(out ShaderHeader header))
        {
            return read.Error;
        }

        ShaderPayload content = new(header);
        string? problem = content.ReadEntryPoints(payload, header);
        return problem is null ? content : new EngineError(ErrorKind.InvalidData, ShaderHeader.MessagePrefix + problem);
    }

    // This and each of the methods below returns the first broken rule's sentence, or null.
    private string? ReadEntryPoints(ReadOnlySpan<byte> payload, in ShaderHeader header)
    {
        // Where the next code has to start: the end of the tables, then of the code before.
        int start = header.CodeOffset;
        for (int i = 0; i < EntryPoints.Length; i++)
        {
            ReadOnlySpan<byte> record = payload.Slice(ShaderHeader.Size + (ShaderHeader.EntryPointSize * i), ShaderHeader.EntryPointSize);
            var stage = (ShaderStages)ShaderHeader.ReadU16(record, 0);
            string name = string.Empty;
            string? problem = StageProblem(i, stage, record)
                ?? ReadName("entryPoints", i, payload, header, ShaderHeader.ReadU32(record, EntryPointNameOffset), ShaderHeader.ReadU16(record, EntryPointNameOffset + 4), out name)
                ?? RepeatedNameProblem(i, name)
                ?? ReservedProblem("entryPoints", i, EntryPointReservedOffset, ShaderHeader.ReadU16(record, EntryPointReservedOffset))
                ?? ReadCode(i, payload, header, start, ShaderHeader.ReadU32(record, CodeOffsetOffset), ShaderHeader.ReadU32(record, CodeLengthOffset));
            if (problem is not null)
            {
                return problem;
            }

            EntryPoints[i] = new ShaderEntryPoint2D(name, stage);
            start += Code[i].Length;
        }

        return start == header.StringTableOffset
            ? null
            : Invariant($"entryPoints[{Code.Length - 1}].codeLength {Code[^1].Length} from codeOffset {Code[^1].Offset} ends at {start}, expected {header.StringTableOffset}, the StringTableOffset");
    }

    private static string? StageProblem(int index, ShaderStages stage, ReadOnlySpan<byte> record)
    {
        if (stage is not (ShaderStages.Vertex or ShaderStages.Fragment or ShaderStages.Compute))
        {
            return Invariant($"entryPoints[{index}].stage 0x{(int)stage:x4}, expected 1 (vertex), 2 (fragment) or 4 (compute)");
        }

        for (int axis = 0; axis < 3; axis++)
        {
            ushort size = ShaderHeader.ReadU16(record, ThreadGroupOffset + (2 * axis));
            if ((size == 0) == (stage == ShaderStages.Compute))
            {
                string expected = size == 0 ? "at least 1 for compute" : "0 for a stage other than compute";
                return Invariant($"entryPoints[{index}].threadGroup{"XYZ"[axis]} {size}, expected {expected}");
            }
        }

        return null;
    }

    private static string? ReadName(string table, int index, ReadOnlySpan<byte> payload, in ShaderHeader header, uint offset, ushort length, out string name)
    {
        name = string.Empty;
        if (length is 0 or > MaxNameLength)
        {
            return Invariant($"{table}[{index}].nameLength {length}, expected 1 to {MaxNameLength}");
        }

        // 64-bit, so that no offset can make the sum wrap to a place inside the table.
        long end = (long)offset + length;
        if (end > header.StringTableLength)
        {
            return Invariant($"{table}[{index}].nameLength {length} from nameOffset {offset} ends at {end}, expected at most {header.StringTableLength}, the StringTableLength");
        }

        ReadOnlySpan<byte> bytes = payload.Slice(header.StringTableOffset + (int)offset, length);
        if (!Utf8.IsValid(bytes))
        {
            return Invariant($"{table}[{index}].name, {length} bytes from {offset} in the string table, expected valid UTF-8");
        }

        name = Encoding.UTF8.GetString(bytes);
        int zero = bytes.IndexOf((byte)0);
        return zero < 0 ? null : Invariant($"{table}[{index}].name '{Shader2D.Shown(name)}' has U+0000 at byte {zero}, expected none");
    }

    private string? RepeatedNameProblem(int index, string name)
    {
        for (int i = 0; i < index; i++)
        {
            if (string.Equals(EntryPoints[i].Name, name, StringComparison.Ordinal))
            {
                return Invariant($"entryPoints[{index}].name '{Shader2D.Shown(name)}' is also entryPoints[{i}]'s, expected another");
            }
        }

        return null;
    }

    private static string? ReservedProblem(string table, int index, int offset, ushort value) =>
        value == 0 ? null : Invariant($"{table}[{index}].reserved at {offset} is 0x{value:x4}, expected 0");

    private string? ReadCode(int index, ReadOnlySpan<byte> payload, in ShaderHeader header, int start, uint offset, uint length)
    {
        if (offset != start)
        {
            string place = index == 0 ? "the end of the tables" : Invariant($"the end of entryPoints[{index - 1}]'s code");
            return Invariant($"entryPoints[{index}].codeOffset {offset}, expected {start}, {place}");
        }

        if (length < ShaderHeader.MinCodeLength || length % 4 != 0)
        {
            return Invariant($"entryPoints[{index}].codeLength {length}, expected a multiple of 4 from {ShaderHeader.MinCodeLength} up");
        }

        // 64-bit, so that no length can make the sum wrap to a place before the strings.
        long end = (long)offset + length;
        if (end > header.StringTableOffset)
        {
            return Invariant($"entryPoints[{index}].codeLength {length} from codeOffset {offset} ends at {end}, expected at most {header.StringTableOffset}, the StringTableOffset");
        }

        uint magic = ShaderHeader.ReadU32(payload, start);
        if (magic != SpirVMagic)
        {
            return Invariant($"entryPoints[{index}].code starts with 0x{magic:x8}, expected 0x{SpirVMagic:x8}, the magic number of SPIR-V");
        }

        Code[index] = new ShaderCodeRange(start, (int)length);
        return null;
    }
}
