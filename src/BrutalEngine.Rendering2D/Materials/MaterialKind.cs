namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// Which fragment shader a 2D material draws with: a game's own or one of the built-in text shaders
/// (docs/design/rendering2d-materials.md, section 1).
/// </summary>
/// <remarks>
/// <see cref="Custom"/> is <c>default(MaterialKind)</c>, and the only kind that <see cref="MaterialSet2D.CreateMaterial"/>
/// makes for now. Nothing draws materials yet. The values are fixed: new members are only ever added, never renumbered.
/// </remarks>
public enum MaterialKind
{
    /// <summary>The default (value 0): a fragment shader the game supplies.</summary>
    Custom = 0,

    /// <summary>The built-in shader for text drawn from bitmap glyphs.</summary>
    BitmapText = 1,

    /// <summary>The built-in shader for text drawn from signed distance fields, which stays sharp at any scale.</summary>
    SdfText = 2,
}
