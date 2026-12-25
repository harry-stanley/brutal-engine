using System;
using System.Numerics;
using static System.FormattableString;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The rules for the parameters and textures of a cooked material (docs/design/rendering2d-materials.md, section 4), each
/// with the sentence for a value that breaks it.
/// </summary>
/// <remarks>
/// Each member returns <see langword="null"/> for a value that keeps its rule. A sentence starts with the entry's list and
/// its index in it, <c>Parameter0</c> or <c>Texture0</c>, doesn't depend on the culture, and quotes no name.
/// </remarks>
internal static class MaterialRules
{
    /// <summary>What the message of every error starts with.</summary>
    internal const string MessagePrefix = "material payload: ";

    /// <summary>The name of the parameters' list in a sentence.</summary>
    internal const string Parameter = "Parameter";

    /// <summary>The name of the textures' list in a sentence.</summary>
    internal const string Texture = "Texture";

    private const int MaxNameLength = 64;

    /// <summary>Checks the length of a name in bytes.</summary>
    internal static string? NameLengthProblem(string list, int index, int length) =>
        length is >= 1 and <= MaxNameLength ? null : Invariant($"{list}{index} NameLength {length}, expected 1 to {MaxNameLength}");

    /// <summary>Checks the bytes of a name.</summary>
    internal static string? NameBytesProblem(string list, int index, ReadOnlySpan<byte> name)
    {
        for (int i = 0; i < name.Length; i++)
        {
            if (name[i] != (byte)'_' && !char.IsAsciiLetterOrDigit((char)name[i]))
            {
                return Invariant($"{list}{index} Name byte {i} is 0x{name[i]:x2}, expected ASCII letters, digits and underscores");
            }
        }

        return null;
    }

    /// <summary>Checks that no earlier entry of the list has the same name.</summary>
    internal static string? RepeatedNameProblem(string list, int index, ReadOnlySpan<string> names)
    {
        int first = names[..index].IndexOf(names[index]);
        return first < 0 ? null : Invariant($"{list}{index} Name is also {list}{first}'s, expected another");
    }

    /// <summary>Checks a parameter's type alone.</summary>
    internal static string? TypeProblem(int index, MaterialParameterType type) =>
        ValuesProblem(index, new MaterialParameter2D { Type = type, Max = 1f }); // 0 in 0 to 1 is valid for every type

    /// <summary>Checks a parameter's type, range and value, but not its name.</summary>
    internal static string? ValuesProblem(int index, in MaterialParameter2D parameter)
    {
        // The sentence starts with the name, so the entry's place stands in for it.
        _ = (parameter with { Name = Invariant($"{Parameter}{index}") }).TryValidate(out string? problem);
        return problem;
    }

    /// <summary>Checks a parameter against those of a built-in kind; a custom material may have any.</summary>
    internal static string? BuiltInProblem(MaterialKind kind, int index, in MaterialParameter2D parameter)
    {
        if (kind == MaterialKind.Custom)
        {
            return null;
        }

        string names = "";
        foreach (MaterialParameter2D declared in BuiltInParameters.Of(kind))
        {
            if (declared.Name == parameter.Name)
            {
                return parameter.Type != declared.Type
                    ? Invariant($"{Parameter}{index} Type {(int)parameter.Type}, expected {(int)declared.Type} ({declared.Type}) for {declared.Name}")
                    : parameter.Min != declared.Min || parameter.Max != declared.Max
                    ? Invariant($"{Parameter}{index} Min {parameter.Min} and Max {parameter.Max}, expected {declared.Min} and {declared.Max} for {declared.Name}")
                    : null;
            }

            names += names.Length == 0 ? declared.Name : ", " + declared.Name;
        }

        return Invariant($"{Parameter}{index} Name isn't one of a {kind} material's parameters, expected {names}");
    }

    /// <summary>Checks that a texture's id is set and no earlier texture has it.</summary>
    internal static string? TextureIdProblem(int index, ReadOnlySpan<MaterialTextureEntry> textures)
    {
        if (textures[index].Id.IsNone)
        {
            return Invariant($"{Texture}{index} Id is none, expected an asset's id");
        }

        for (int i = 0; i < index; i++)
        {
            if (textures[i].Id == textures[index].Id)
            {
                return Invariant($"{Texture}{index} Id {textures[index].Id} is also {Texture}{i}'s, expected another");
            }
        }

        return null;
    }

    /// <summary>Returns a valid parameter with 0 in the components its type doesn't use, where it may have -0.</summary>
    internal static MaterialParameter2D WithoutUnusedSigns(in MaterialParameter2D parameter)
    {
        Vector4 value = parameter.Value;
        for (int i = MaterialParameter2D.ComponentCount(parameter.Type); i < 4; i++)
        {
            value[i] = 0f;
        }

        return parameter with { Value = value };
    }
}
