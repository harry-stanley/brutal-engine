using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text;
using BrutalEngine.Assets;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// Writes cooked materials (docs/design/rendering2d-materials.md, section 4). See <see cref="MaterialPayload.Write"/>.
/// </summary>
internal static class MaterialPayloadWriter
{
    /// <inheritdoc cref="MaterialPayload.Write"/>
    internal static byte[] Write(MaterialPayloadContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ThrowIfNull(content.EntryPoint, "EntryPoint is null, expected a text", nameof(content));
        ThrowIfNull(content.Parameters, "Parameters is null, expected a list", nameof(content));
        ThrowIfNull(content.Textures, "Textures is null, expected a list", nameof(content));

        // Each list is read once: what is checked is what is written, also when a list changes meanwhile.
        MaterialParameter2D[] parameters = [.. content.Parameters];
        MaterialTextureEntry[] textures = [.. content.Textures];
        if (Problem(content, parameters, textures) is { } problem)
        {
            throw Invalid(problem, nameof(content));
        }

        // Every name is ASCII now, so a character is a byte.
        string strings = string.Concat([content.EntryPoint, .. parameters.Select(parameter => parameter.Name), .. textures.Select(texture => texture.Name)]);
        using MemoryStream payload = new();
        using BinaryWriter writer = new(payload); // little-endian on every machine
        writer.Write((ushort)MaterialHeader.SupportedVersion);
        writer.Write((byte)content.Kind);
        writer.Write((byte)content.Blend);
        writer.Write((byte)content.Filter);
        writer.Write((byte)parameters.Length);
        writer.Write((byte)textures.Length);
        writer.Write((byte)0);
        WriteId(writer, content.Shader);
        writer.Write((ushort)content.EntryPoint.Length);
        writer.Write((ushort)0);
        writer.Write((uint)strings.Length);

        uint nameOffset = (uint)content.EntryPoint.Length;
        foreach (MaterialParameter2D given in parameters)
        {
            MaterialParameter2D parameter = MaterialRules.WithoutUnusedSigns(given);
            WriteName(writer, parameter.Name, ref nameOffset);
            writer.Write((byte)parameter.Type);
            writer.Write((ushort)0);
            for (int i = 0; i < 4; i++)
            {
                writer.Write(parameter.Value[i]);
            }

            writer.Write(parameter.Min);
            writer.Write(parameter.Max);
        }

        foreach (MaterialTextureEntry texture in textures)
        {
            WriteName(writer, texture.Name, ref nameOffset);
            writer.Write((byte)0);
            writer.Write((ushort)0);
            WriteId(writer, texture.Id);
        }

        writer.Write(Encoding.ASCII.GetBytes(strings));
        writer.Flush();
        return payload.ToArray();
    }

    // The sentence of the first broken rule, in the order in which the reader checks them, or null.
    private static string? Problem(MaterialPayloadContent content, MaterialParameter2D[] parameters, MaterialTextureEntry[] textures)
    {
        // As in a payload, a name is its bytes in UTF-8, so one that isn't ASCII breaks its rule there.
        byte[] entryPoint = Encoding.UTF8.GetBytes(content.EntryPoint);
        string? problem = MaterialRules.HeaderProblem((int)content.Kind, (int)content.Blend, (int)content.Filter, parameters.Length, textures.Length)
            ?? MaterialRules.ShaderProblem(content.Kind, content.Shader, entryPoint.Length)
            ?? MaterialRules.EntryPointBytesProblem(entryPoint);

        string[] names = [.. parameters.Select(parameter => parameter.Name)];
        for (int i = 0; problem is null && i < parameters.Length; i++)
        {
            problem = NameProblem(MaterialRules.Parameter, i, names)
                ?? MaterialRules.ValuesProblem(i, parameters[i])
                ?? MaterialRules.BuiltInProblem(content.Kind, i, parameters[i]);
        }

        names = [.. textures.Select(texture => texture.Name)];
        for (int i = 0; problem is null && i < textures.Length; i++)
        {
            problem = NameProblem(MaterialRules.Texture, i, names)
                ?? MaterialRules.UnwritableTextureProblem(i, textures[i])
                ?? MaterialRules.TextureIdProblem(i, textures);
        }

        return problem;
    }

    private static string? NameProblem(string list, int index, string[] names)
    {
        byte[] name = Encoding.UTF8.GetBytes(names[index]);
        return MaterialRules.NameLengthProblem(list, index, name.Length)
            ?? MaterialRules.NameBytesProblem(list, index, name)
            ?? MaterialRules.RepeatedNameProblem(list, index, names);
    }

    private static void WriteName(BinaryWriter writer, string name, ref uint offset)
    {
        writer.Write(offset);
        writer.Write((byte)name.Length);
        offset += (uint)name.Length;
    }

    private static void WriteId(BinaryWriter writer, AssetId id)
    {
        Span<byte> bytes = stackalloc byte[16];
        id.WriteBytes(bytes);
        writer.Write(bytes);
    }

    private static void ThrowIfNull([NotNull] object? value, string problem, string argument)
    {
        if (value is null)
        {
            throw Invalid(problem, argument);
        }
    }

    private static ArgumentException Invalid(string problem, string argument) => new(MaterialRules.MessagePrefix + problem, argument);
}
