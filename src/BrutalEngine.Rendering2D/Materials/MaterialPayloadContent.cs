using System.Collections.Generic;
using BrutalEngine.Assets;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// What a cooked 2D material holds (docs/design/rendering2d-materials.md, section 4, "The cooked payload").
/// </summary>
/// <remarks>
/// This type checks nothing and stores every value as given; <see cref="MaterialPayload.Write"/> checks what the properties
/// say. Equality compares every property, but the two lists by reference, as records do: contents with equal entries in
/// different lists aren't equal. Immutable as long as the lists it was given don't change; then any thread may use it.
/// </remarks>
public sealed record MaterialPayloadContent
{
    /// <summary>Gets which shader the material draws with.</summary>
    public required MaterialKind Kind { get; init; }

    /// <summary>Gets the shader asset that a custom material draws with.</summary>
    /// <value>None (<see cref="AssetId.IsNone"/>) by default, which only a built-in kind may have, and must have.</value>
    public AssetId Shader { get; init; }

    /// <summary>Gets the name of the shader's fragment entry point.</summary>
    /// <value>
    /// Empty by default. For a custom material 1 to 64 ASCII letters, digits and underscores, not starting with a digit; for a
    /// built-in kind empty.
    /// </value>
    public string EntryPoint { get; init; } = "";

    /// <summary>Gets how the output combines with the target.</summary>
    /// <value><see cref="MaterialBlend.PremultipliedAlpha"/> by default.</value>
    public MaterialBlend Blend { get; init; }

    /// <summary>Gets how the textures are sampled.</summary>
    /// <value><see cref="Filter.Linear"/> by default, which a built-in kind must have.</value>
    public Filter Filter { get; init; } = Filter.Linear;

    /// <summary>Gets the parameters and their values.</summary>
    /// <value>
    /// Empty by default. At most 16 with different names, each valid as <see cref="MaterialParameter2D"/> describes. For a
    /// built-in kind any of its own, in any order, with their types and ranges.
    /// </value>
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];

    /// <summary>Gets the textures, each with its name and its asset's id, but no path and no view.</summary>
    /// <value>Empty by default. At most 4 with different names and ids; none for a built-in kind.</value>
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];
}
