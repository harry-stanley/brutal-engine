using BrutalEngine.Assets;

namespace BrutalEngine.Rendering2D.Atlases.Internal;

/// <summary>A page of a cooked sprite atlas: the texture that regions lie on (docs/design/rendering2d.md, section 5).</summary>
/// <param name="Texture">The texture's id, one of the atlas's dependencies.</param>
/// <param name="Width">The width in texels, 1 to 16,384.</param>
/// <param name="Height">The height in texels, 1 to 16,384.</param>
/// <remarks>Immutable; any thread may use it.</remarks>
internal readonly record struct AtlasPage(AssetId Texture, int Width, int Height)
{
    /// <summary>The size of a page's entry in bytes.</summary>
    internal const int EntrySize = 24;
}
