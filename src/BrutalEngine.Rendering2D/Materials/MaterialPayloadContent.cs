using System.Collections.Generic;
using BrutalEngine.Assets;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// What a cooked 2D material holds (docs/design/rendering2d-materials.md, section 4, "The cooked payload").
/// </summary>
/// <remarks>
/// This type checks nothing and stores every value as given. Equality compares every property, but the two lists by
/// reference, as records do: contents with equal entries in different lists aren't equal. Immutable as long as the lists it
/// was given don't change; then any thread may use it.
/// </remarks>
internal sealed record MaterialPayloadContent
{
    /// <summary>Gets which shader the material draws with.</summary>
    public required MaterialKind Kind { get; init; }

    /// <summary>Gets the shader asset of a custom material; none for a built-in kind.</summary>
    /// <value>None (<see cref="AssetId.IsNone"/>) by default.</value>
    public AssetId Shader { get; init; }

    /// <summary>Gets the name of a custom material's fragment entry point; empty for a built-in kind.</summary>
    /// <value>Empty by default.</value>
    public string EntryPoint { get; init; } = "";

    /// <summary>Gets how the output combines with the target.</summary>
    /// <value><see cref="MaterialBlend.PremultipliedAlpha"/> by default.</value>
    public MaterialBlend Blend { get; init; }

    /// <summary>Gets how the textures are sampled.</summary>
    /// <value><see cref="Filter.Linear"/> by default, and always for a built-in kind.</value>
    public Filter Filter { get; init; } = Filter.Linear;

    /// <summary>Gets the parameters, at most 16; for a built-in kind any of its own, in any order.</summary>
    /// <value>Empty by default.</value>
    public IReadOnlyList<MaterialParameter2D> Parameters { get; init; } = [];

    /// <summary>Gets the textures, at most 4, each with its name and its asset's id; none for a built-in kind.</summary>
    /// <value>Empty by default.</value>
    public IReadOnlyList<MaterialTextureEntry> Textures { get; init; } = [];
}
