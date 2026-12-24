using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>A resource that a 2D shader binds (docs/design/rendering2d-materials.md, section 1).</summary>
/// <remarks>
/// This type checks nothing and stores every value as given, but a <see langword="null"/> name counts as empty.
/// <c>default(ShaderBinding2D)</c> has an empty name, and 0 in every other property. Equality compares every
/// property, the names case-sensitively. An immutable value: every member is safe to call from any thread. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </remarks>
public readonly record struct ShaderBinding2D
{
    private readonly string? _name;

    /// <summary>Gets the set that the binding is in, which is the index of its bind group.</summary>
    public int Set { get; init; }

    /// <summary>Gets the number of the binding in its set.</summary>
    public int Binding { get; init; }

    /// <summary>Gets the kind of resource, and how the shader accesses it.</summary>
    public BindingType Type { get; init; }

    /// <summary>Gets the array size.</summary>
    /// <value>1 in a shader for a binding that isn't an array; 0 for <c>default(ShaderBinding2D)</c>.</value>
    public int Count { get; init; }

    /// <summary>Gets the stages of the entry points that use the binding.</summary>
    public ShaderStages Visibility { get; init; }

    /// <summary>Gets the shader's name for the resource.</summary>
    /// <value>Empty for <c>default(ShaderBinding2D)</c>, never <see langword="null"/>.</value>
    public string Name
    {
        get => _name ?? string.Empty;
        init => _name = value;
    }

    /// <summary>Compares two bindings by every property.</summary>
    /// <param name="other">The binding to compare with.</param>
    /// <returns><see langword="true"/> when every property is equal; an unset name equals an empty one.</returns>
    public bool Equals(ShaderBinding2D other) =>
        Set == other.Set
        && Binding == other.Binding
        && Type == other.Type
        && Count == other.Count
        && Visibility == other.Visibility
        && string.Equals(Name, other.Name, StringComparison.Ordinal);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(ShaderBinding2D)"/>.</summary>
    /// <returns>The hash code. It can differ between runs of the program.</returns>
    public override int GetHashCode() => HashCode.Combine(Set, Binding, Type, Count, Visibility, Name);
}
