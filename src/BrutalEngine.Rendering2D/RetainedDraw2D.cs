using System.Numerics;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// How a frame draws a whole <see cref="RetainedBatch2D"/>: where, in which place among the sprites, and with which texture
/// (docs/design/rendering2d.md, section 8). <see cref="FramePacket2D.AddRetained"/> takes it.
/// </summary>
/// <remarks>
/// <para>
/// <c>default(RetainedDraw2D)</c>, and any value whose <see cref="Transform"/> isn't set, draws nothing: the zero matrix
/// leaves the batch without an area. Set <see cref="Matrix3x2.Identity"/> to draw a batch where its instances are.
/// </para>
/// <para>An immutable value that stores what it's given and checks nothing; safe to use from any thread.</para>
/// </remarks>
public readonly record struct RetainedDraw2D
{
    /// <summary>
    /// The texture view that every instance of the batch samples, as <see cref="Sprite2D.Texture"/> is for a sprite.
    /// </summary>
    public required TextureViewHandle Texture { get; init; }

    /// <summary>The transform from the batch's space to world space.</summary>
    /// <value>
    /// The zero matrix when it isn't set, which draws nothing. A matrix with a NaN or an infinity draws nothing either.
    /// </value>
    public Matrix3x2 Transform { get; init; }

    /// <summary>The render layer the whole batch is drawn in.</summary>
    /// <value>Layer 0, the back-most, when it isn't set.</value>
    public RenderLayer Layer { get; init; }

    /// <summary>The batch's order within its layer, from <see cref="short.MinValue"/> to <see cref="short.MaxValue"/>.</summary>
    /// <value>0 when it isn't set.</value>
    public short Order { get; init; }

    /// <summary>
    /// The colour that every instance's own is multiplied with: <c>0xRRGGBBAA</c>, sRGB, straight alpha.
    /// </summary>
    /// <value>
    /// 0 when it isn't set, which counts as white, the colour that changes nothing. To hide a batch, leave it out of the
    /// packet, or give a colour with an alpha of 0 that isn't black, such as <c>0xFFFFFF00</c>.
    /// </value>
    public uint Color { get; init; }

    /// <summary>The material that draws the batch.</summary>
    /// <value>The built-in sprite material (<see cref="MaterialHandle.IsDefault"/>) when it isn't set.</value>
    public MaterialHandle Material { get; init; }

    /// <summary>
    /// An id for the batch, reserved for picking, as <see cref="Sprite2D.PickId"/> is for a sprite: the id picking is to
    /// report for a pixel that any of the instances covers.
    /// </summary>
    /// <value>0 when it isn't set.</value>
    public ulong PickId { get; init; }
}
