using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>An entry point of a 2D shader (docs/design/rendering2d-materials.md, section 1).</summary>
/// <param name="Name">The name of the entry point's function; <see langword="null"/> counts as empty.</param>
/// <param name="Stage">The stage the entry point is for.</param>
/// <remarks>
/// This type checks nothing. <c>default(ShaderEntryPoint2D)</c> has an empty name and the stage
/// <see cref="ShaderStages.None"/>. Equality compares both values, the names case-sensitively. An immutable value: every
/// member is safe to call from any thread. No member allocates except the compiler-generated <c>ToString</c>.
/// </remarks>
public readonly record struct ShaderEntryPoint2D(string Name, ShaderStages Stage)
{
    private readonly string? _name = Name;

    /// <summary>Gets the name of the entry point's function.</summary>
    /// <value>Empty for <c>default(ShaderEntryPoint2D)</c>, never <see langword="null"/>.</value>
    public string Name
    {
        get => _name ?? string.Empty;
        init => _name = value;
    }

    /// <summary>Compares two entry points by name and stage.</summary>
    /// <param name="other">The entry point to compare with.</param>
    /// <returns><see langword="true"/> when both are equal; an unset name equals an empty one.</returns>
    public bool Equals(ShaderEntryPoint2D other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal) && Stage == other.Stage;

    /// <summary>Returns a hash code that agrees with <see cref="Equals(ShaderEntryPoint2D)"/>.</summary>
    /// <returns>The hash code. It can differ between runs of the program.</returns>
    public override int GetHashCode() => HashCode.Combine(Name, Stage);
}
