using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using BrutalEngine.Assets;
using BrutalEngine.Core;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// Reads the records behind a cooked material's header (docs/design/rendering2d-materials.md, section 4). See
/// <see cref="MaterialPayload.Read"/>.
/// </summary>
internal static class MaterialPayloadReader
{
    // The offsets in a record. Both kinds start with the offset and the length of the name.
    private const int NameLengthOffset = 4;
    private const int TypeOffset = 5;
    private const int ParameterReservedOffset = 6;
    private const int ValueOffset = 8;
    private const int MinOffset = 24;
    private const int MaxOffset = 28;
    private const int TextureIdOffset = 8;

    /// <inheritdoc cref="MaterialPayload.Read"/>
    internal static Result<MaterialPayloadContent> Read(ReadOnlySpan<byte> payload, ReadOnlySpan<AssetId> dependencies)
    {
        Result<MaterialHeader> read = MaterialHeader.Read(payload);
        if (!read.TryGetValue(out MaterialHeader header))
        {
            return read.Error;
        }

        ReadOnlySpan<byte> strings = payload[header.StringOffset..];
        string? problem = null;

        var parameters = new MaterialParameter2D[header.ParameterCount];
        string[] parameterNames = new string[header.ParameterCount];
        for (int i = 0; problem is null && i < parameters.Length; i++)
        {
            ReadOnlySpan<byte> record = payload.Slice(MaterialHeader.Size + (MaterialHeader.ParameterSize * i), MaterialHeader.ParameterSize);
            problem = ReadName(MaterialRules.Parameter, i, record, strings, parameterNames)
                ?? ReadParameter(header.Kind, i, record, parameterNames[i], out parameters[i]);
        }

        var textures = new MaterialTextureEntry[header.TextureCount];
        string[] textureNames = new string[header.TextureCount];
        for (int i = 0; problem is null && i < textures.Length; i++)
        {
            ReadOnlySpan<byte> record = payload.Slice(header.TextureOffset + (MaterialHeader.TextureSize * i), MaterialHeader.TextureSize);
            problem = ReadName(MaterialRules.Texture, i, record, strings, textureNames)
                ?? ReadTexture(i, record, textureNames[i], textures, dependencies);
        }

        if (problem is null && header.Kind == MaterialKind.Custom && !dependencies.Contains(header.Shader))
        {
            problem = Invariant($"Shader {header.Shader}, expected one of the asset's {dependencies.Length} dependencies");
        }

        if (problem is not null)
        {
            return new EngineError(ErrorKind.InvalidData, MaterialRules.MessagePrefix + problem);
        }

        return new MaterialPayloadContent
        {
            Kind = header.Kind,
            Shader = header.Shader,
            EntryPoint = Encoding.ASCII.GetString(MaterialHeader.EntryPoint(payload, header)),
            Blend = header.Blend,
            Filter = header.Filter,

            // Copies in read-only lists: an array could be changed through a cast.
            Parameters = [.. parameters],
            Textures = [.. textures],
        };
    }

    // Each of the three returns the first broken rule's sentence, or null.
    private static string? ReadName(string list, int index, ReadOnlySpan<byte> record, ReadOnlySpan<byte> strings, string[] names)
    {
        byte length = record[NameLengthOffset];
        if (MaterialRules.NameLengthProblem(list, index, length) is { } problem)
        {
            return problem;
        }

        // 64-bit, so that no offset can make the sum wrap to a place inside the strings.
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(record);
        long end = (long)offset + length;
        if (end > strings.Length)
        {
            return Invariant($"{list}{index} NameLength {length} from NameOffset {offset} ends at {end}, expected at most {strings.Length}, the StringBytes");
        }

        ReadOnlySpan<byte> name = strings.Slice((int)offset, length);
        names[index] = Encoding.ASCII.GetString(name);
        return MaterialRules.NameBytesProblem(list, index, name) ?? MaterialRules.RepeatedNameProblem(list, index, names);
    }

    private static string? ReadParameter(MaterialKind kind, int index, ReadOnlySpan<byte> record, string name, out MaterialParameter2D parameter)
    {
        parameter = new()
        {
            Name = name,
            Type = (MaterialParameterType)record[TypeOffset],
            Value = new Vector4(ReadF32(record, ValueOffset), ReadF32(record, ValueOffset + 4), ReadF32(record, ValueOffset + 8), ReadF32(record, ValueOffset + 12)),
            Min = ReadF32(record, MinOffset),
            Max = ReadF32(record, MaxOffset),
        };
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(record[ParameterReservedOffset..]);
        string? problem = MaterialRules.TypeProblem(index, parameter.Type)
            ?? (reserved == 0 ? null : Invariant($"{MaterialRules.Parameter}{index} Reserved 0x{reserved:x4}, expected 0"))
            ?? MaterialRules.ValuesProblem(index, parameter)
            ?? MaterialRules.BuiltInProblem(kind, index, parameter);
        if (problem is null)
        {
            parameter = MaterialRules.WithoutUnusedSigns(parameter);
        }

        return problem;
    }

    private static string? ReadTexture(int index, ReadOnlySpan<byte> record, string name, MaterialTextureEntry[] textures, ReadOnlySpan<AssetId> dependencies)
    {
        // The three bytes after the name's length.
        uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(record[NameLengthOffset..]) >> 8;
        if (reserved != 0)
        {
            return Invariant($"{MaterialRules.Texture}{index} Reserved 0x{reserved:x6}, expected 0");
        }

        var id = AssetId.ReadBytes(record[TextureIdOffset..]);
        textures[index] = new() { Name = name, Id = id };
        return MaterialRules.TextureIdProblem(index, textures)
            ?? (dependencies.Contains(id) ? null : Invariant($"{MaterialRules.Texture}{index} Id {id}, expected one of the asset's {dependencies.Length} dependencies"));
    }

    private static float ReadF32(ReadOnlySpan<byte> record, int offset) => BinaryPrimitives.ReadSingleLittleEndian(record[offset..]);
}
