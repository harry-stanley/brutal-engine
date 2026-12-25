using System.Collections.Generic;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// The description a 2D material is made from (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// Setting a property checks nothing; the set checks what the properties say when it makes a material. Equality compares every
/// property, but the shader and the two lists by reference: options with equal entries in different lists aren't equal.
/// Immutable as long as the lists it was given don't change. Any thread may then read it; the shader it names stays bound to
/// its own thread.
/// </remarks>
public sealed record MaterialOptions2D
{
    /// <summary>Gets which fragment shader the material draws with.</summary>
    /// <value>Required; must be a defined value.</value>
    public required MaterialKind Kind { get; init; }

    /// <summary>Gets the shader of a custom material. Not owned.</summary>
    /// <value>
    /// <see langword="null"/> by default, which only a built-in kind may have, and must have. Otherwise a shader that isn't
    /// disposed and that the same set made.
    /// </value>
    public Shader2D? Shader { get; init; }

    /// <summary>Gets the name of the shader's fragment entry point.</summary>
    /// <value>Empty by default. 1 to 64 characters for a custom material; empty for a built-in kind.</value>
    public string EntryPoint { get; init; } = "";

    /// <summary>Gets how the output combines with the target.</summary>
    /// <value><see cref="MaterialBlend.PremultipliedAlpha"/> by default; must be a defined value.</value>
    public MaterialBlend Blend { get; init; }

    /// <summary>Gets how a custom material samples its textures.</summary>
    /// <value>
    /// <see cref="Filter.Linear"/> by default; must be a defined value. A built-in kind samples in its own way, whatever this
    /// says.
    /// </value>
    public Filter Filter { get; init; } = Filter.Linear;

    /// <summary>Gets the parameters and their values. The material copies the list.</summary>
    /// <value>
    /// Empty by default. At most 16 with different names, each valid as <see cref="MaterialParameter2D"/> describes. For a
    /// built-in kind any of its own, in any order, with their types and ranges; those left out are 0.
    /// </value>
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];

    /// <summary>Gets the textures of a custom material. The material copies the list.</summary>
    /// <value>
    /// Empty by default, as it must be for a built-in kind. At most 4, each with a name of its own and with a view, or with
    /// nothing for a white texture. A path is only for material source files, and an asset's id can't be used yet.
    /// </value>
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];

    /// <summary>Gets the material's name, for messages.</summary>
    /// <value><c>Material</c> by default; 1 to 64 characters, none of them a control character. It needn't be unique.</value>
    public string Name { get; init; } = "Material";
}
