using System.Numerics;
using BrutalEngine.Assets;

namespace BrutalEngine.Rendering2D.Atlases;

/// <summary>
/// One sprite packed into a page of an atlas: where its texels are, and where they belong in the image they were cut
/// from (docs/design/rendering2d.md, section 5, "Atlases and sprite regions").
/// </summary>
/// <remarks>
/// <para>
/// The <em>source frame</em> is the whole image or animation frame before packing. When its transparent border is
/// trimmed, <see cref="Texels"/> is only the part that was kept, and <see cref="OffsetX"/> and <see cref="OffsetY"/>
/// say where that part lies in the frame. <see cref="Pivot"/> and <see cref="NineSlice"/> are in source-frame texels,
/// so trimming doesn't change them. All texel coordinates are y-down from the top-left corner.
/// </para>
/// <para>
/// This type checks nothing and stores every value as given: checking a region is left to the atlas reader, the code
/// that fills it from a file. <c>default(SpriteRegion)</c> has every member zero: a
/// <see cref="SpriteRegionKind.Member"/> region without a member id or any texels.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread. Equality compares every member. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct SpriteRegion
{
    /// <summary>Gets the key made from the region's name.</summary>
    /// <value>What <see cref="SpriteRegionKey.FromName"/> gives for the name.</value>
    public SpriteRegionKey Key { get; init; }

    /// <summary>Gets what the region was made from.</summary>
    /// <value><see cref="SpriteRegionKind.Member"/> by default.</value>
    public SpriteRegionKind Kind { get; init; }

    /// <summary>Gets the asset id of the image a <see cref="SpriteRegionKind.Member"/> region was made from.</summary>
    /// <value>The image's own id, not the atlas's; none (<see cref="AssetId.IsNone"/>) for the other kinds.</value>
    public AssetId Member { get; init; }

    /// <summary>Gets the atlas page that holds the region's texels.</summary>
    /// <value>An index from 0.</value>
    public int Page { get; init; }

    /// <summary>Gets the rectangle the region covers in its page, after trimming.</summary>
    /// <value>A rectangle in page texels; empty when the whole source frame was transparent.</value>
    public TexelRect Texels { get; init; }

    /// <summary>Gets the rectangle the region covers in its page, in texture coordinates.</summary>
    /// <value><see cref="Texels"/> divided by the page's size, so from 0 to 1 along each axis.</value>
    public Rect2D Uv { get; init; }

    /// <summary>Gets the left edge of the trimmed rectangle in the source frame.</summary>
    /// <value>Texels from the source frame's left edge.</value>
    public int OffsetX { get; init; }

    /// <summary>Gets the top edge of the trimmed rectangle in the source frame.</summary>
    /// <value>Texels from the source frame's top edge.</value>
    public int OffsetY { get; init; }

    /// <summary>Gets the source frame's width, before trimming.</summary>
    /// <value>A width in texels.</value>
    public int SourceWidth { get; init; }

    /// <summary>Gets the source frame's height, before trimming.</summary>
    /// <value>A height in texels.</value>
    public int SourceHeight { get; init; }

    /// <summary>Gets the point of the source frame that a sprite is placed and turned by.</summary>
    /// <value>Source-frame texels from the top-left corner; it can lie outside the frame.</value>
    public Vector2 Pivot { get; init; }

    /// <summary>Gets the centre rectangle of a nine-slice, the part that stretches both ways.</summary>
    /// <value>A rectangle in source-frame texels; empty (<see cref="TexelRect.IsEmpty"/>) when there is none.</value>
    public TexelRect NineSlice { get; init; }

    /// <summary>Gets how long an Aseprite frame shows.</summary>
    /// <value>Milliseconds; 0 for a region that isn't an animation frame.</value>
    public int DurationMs { get; init; }
}
