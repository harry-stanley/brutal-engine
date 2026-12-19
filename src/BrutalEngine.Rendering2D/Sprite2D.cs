using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// One entry of a 2D frame packet: a textured quad to draw (docs/design/rendering2d.md, section 3, "Sprites and sort
/// keys").
/// </summary>
/// <remarks>
/// <para>
/// Plain unmanaged data of 88 bytes with public fields, laid out in declaration order, which is part of the format:
/// <see cref="Transform"/> at offset 0, <see cref="Texture"/> at 24, <see cref="Uv"/> at 32, <see cref="Quad"/> at 48,
/// <see cref="Color"/> at 64, <see cref="Flags"/> at 68, <see cref="Layer"/> at 69, <see cref="Order"/> at 70,
/// <see cref="Material"/> at 72, <see cref="MaterialData"/> at 76 and <see cref="PickId"/> at 80. There is no padding.
/// </para>
/// <para>
/// <c>default(Sprite2D)</c> has the built-in material, layer 0, order 0, no flags and the null texture, but also a
/// <see cref="Color"/> of 0 (transparent black) and the zero <see cref="Transform"/>: callers set <see cref="Color"/>
/// to <c>0xFFFFFFFF</c> to draw the texture as is, and <see cref="Transform"/> to <see cref="Matrix3x2.Identity"/> or
/// the sprite's own transform.
/// </para>
/// <para>
/// The type stores any value and checks nothing. A mutable value type with no synchronisation: concurrent writes to
/// one instance race. Reading or writing a field allocates nothing.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct Sprite2D
{
    /// <summary>
    /// The transform from the sprite's pivot space to world space: the pivot is the origin of <see cref="Quad"/>.
    /// </summary>
    /// <remarks>Offset 0, 24 bytes. <c>default</c> is the zero matrix, which collapses the quad onto the world origin.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public Matrix3x2 Transform;

    /// <summary>The texture view the quad samples: meant to be <c>Rgba8UnormSrgb</c> with premultiplied alpha.</summary>
    /// <remarks>Offset 24, 8 bytes. <c>default</c> is the null handle.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public TextureViewHandle Texture;

    /// <summary>
    /// The texture coordinates of the quad's top-left corner (<see cref="Rect2D.X"/>, <see cref="Rect2D.Y"/>) and its
    /// size, as fractions of the texture's size (texels divided by the texture's size in texels).
    /// </summary>
    /// <remarks>Offset 32, 16 bytes.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public Rect2D Uv;

    /// <summary>The quad in pivot space, in world units, y-down: the pivot is the origin.</summary>
    /// <remarks>Offset 48, 16 bytes.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public Rect2D Quad;

    /// <summary>
    /// The colour the texel is multiplied with: <c>0xRRGGBBAA</c>, sRGB, straight alpha. <c>0xFFFFFFFF</c> (white) draws
    /// the texture as is.
    /// </summary>
    /// <remarks>Offset 64, 4 bytes. <c>default</c> is 0, transparent black: set white to see the texture.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public uint Color;

    /// <summary>The sprite's flips; see <see cref="SpriteFlags"/>.</summary>
    /// <remarks>Offset 68, 1 byte. <c>default</c> is <see cref="SpriteFlags.None"/>.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public SpriteFlags Flags;

    /// <summary>The render layer the sprite draws in.</summary>
    /// <remarks>Offset 69, 1 byte. <c>default</c> is layer 0, the back-most.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public RenderLayer Layer;

    /// <summary>The sprite's order within its layer, from <see cref="short.MinValue"/> to <see cref="short.MaxValue"/>.</summary>
    /// <remarks>Offset 70, 2 bytes. <c>default</c> is 0.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public short Order;

    /// <summary>The material that draws the sprite.</summary>
    /// <remarks>
    /// Offset 72, 4 bytes. <c>default</c> is the built-in sprite material (<see cref="MaterialHandle.IsDefault"/>).
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public MaterialHandle Material;

    /// <summary>One word of per-instance data for the sprite's material; 0 for the built-in material.</summary>
    /// <remarks>Offset 76, 4 bytes. Its meaning for other materials is reserved for the material set.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public uint MaterialData;

    /// <summary>
    /// An id for the sprite, such as an entity's raw value, reserved for picking: the id picking is to report for the
    /// sprite under a pixel.
    /// </summary>
    /// <remarks>Offset 80, 8 bytes. <c>default</c> is 0.</remarks>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "A packet entry is plain data a game or the extractor fills (docs/design/rendering2d.md, section 3).")]
    public ulong PickId;
}
