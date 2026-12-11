using BrutalEngine.World;

namespace SpriteStress.Components;

/// <summary>A sprite's colour. Its <c>IComponent</c> implementation is generated from <see cref="ComponentAttribute"/>.</summary>
[Component]
internal partial struct SpriteTint
{
    /// <summary>The colour as 8-bit sRGB channels packed <c>0xRRGGBBAA</c>.</summary>
    public uint Rgba;
}
