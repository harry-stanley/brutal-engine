using System;
using BrutalEngine.Assets;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// A texture a 2D material gives its shader: the shader's name for it, and the texture as an asset or as a view
/// (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <para>
/// This type checks nothing and stores every value as given. An entry names its texture by <see cref="Id"/> or by
/// <see cref="View"/>, not both; with neither, the material uses a white texture. That is checked when a material is made
/// from it, which can't use an <see cref="Id"/> yet.
/// </para>
/// <para>
/// <c>default(MaterialTextureEntry)</c> has empty texts, no asset and no view.
/// </para>
/// <para>
/// Equality compares every property, the texts case-sensitively. An immutable value: every member is safe to call from
/// any thread. No member allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct MaterialTextureEntry
{
    private readonly string? _name;
    private readonly string? _path;

    /// <summary>Gets the name of the texture binding in the material's shader.</summary>
    /// <value>Empty for <c>default(MaterialTextureEntry)</c>, never <see langword="null"/>.</value>
    public string Name
    {
        get => _name ?? string.Empty;
        init => _name = value;
    }

    /// <summary>Gets the texture's path as a material source file gives it.</summary>
    /// <value>Empty for an entry that doesn't come from a source file, never <see langword="null"/>.</value>
    public string Path
    {
        get => _path ?? string.Empty;
        init => _path = value;
    }

    /// <summary>Gets the id of the texture asset to use.</summary>
    /// <value>None (<see cref="AssetId.IsNone"/>) by default.</value>
    public AssetId Id { get; init; }

    /// <summary>Gets the texture view to use, for a texture that isn't an asset.</summary>
    /// <value>Null (<see cref="TextureViewHandle.IsNull"/>) by default. The caller owns the view.</value>
    public TextureViewHandle View { get; init; }

    /// <summary>Compares two entries by every property.</summary>
    /// <param name="other">The entry to compare with.</param>
    /// <returns><see langword="true"/> when every property is equal; an unset text equals an empty one.</returns>
    public bool Equals(MaterialTextureEntry other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal)
        && string.Equals(Path, other.Path, StringComparison.Ordinal)
        && Id == other.Id
        && View == other.View;

    /// <summary>Returns a hash code that agrees with <see cref="Equals(MaterialTextureEntry)"/>.</summary>
    /// <returns>The hash code. It can differ between runs of the program.</returns>
    public override int GetHashCode() => HashCode.Combine(Name, Path, Id, View);
}
