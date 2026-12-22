using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// One view of a frame: a camera that draws a packet's sprites into a part of a target
/// (docs/design/rendering2d.md, section 6). Split screen, a minimap and a user interface on top are several views.
/// </summary>
/// <remarks>
/// <para>
/// Plain data that a game fills each frame. Setting a property checks nothing, and <c>default(RenderView2D)</c> has no
/// packet and no target. Nothing takes a view yet: that is the renderer's <c>Prepare</c> call, which the package doesn't
/// have.
/// </para>
/// <para>
/// An immutable value, safe to use from any thread; its <see cref="Packet"/> stays bound to its own thread. The properties
/// allocate nothing. The compiler-generated members do: equality and the hash code because <see cref="Camera2D"/> has none
/// of its own, and <c>ToString</c> always. Equality compares every property, the packet by reference.
/// </para>
/// </remarks>
public readonly record struct RenderView2D
{
    /// <summary>Gets the camera: which part of the world the view shows and how it maps to pixels.</summary>
    /// <value>Required, with the values <see cref="Camera2D.ComputeView"/> accepts.</value>
    public required Camera2D Camera { get; init; }

    /// <summary>Gets what the view draws into. Several views can share a target.</summary>
    /// <value>Required; <c>default(RenderTarget2D)</c> is no target.</value>
    public required RenderTarget2D Target { get; init; }

    /// <summary>Gets the sprites to draw. Several views can share a packet.</summary>
    /// <value>Required; must not be <see langword="null"/>. Not owned.</value>
    public required FramePacket2D Packet { get; init; }

    /// <summary>Gets the part of the target the view covers, as fractions of the target's size.</summary>
    /// <value>
    /// Inside 0 to 1 on both axes. An empty rectangle (<see cref="Rect2D.IsEmpty"/>), the default, is the whole target.
    /// </value>
    public Rect2D Viewport { get; init; }

    /// <summary>Gets the render layers the view draws, one bit each: bit n is layer n.</summary>
    /// <value>0, the default, draws every layer, as all 64 bits do.</value>
    public ulong Layers { get; init; }

    /// <summary>Gets the colour the view's area is cleared to before it draws, letterbox bars included.</summary>
    /// <value>Linear, not sRGB. <see langword="null"/>, the default, keeps what the target holds.</value>
    public ColorValue? Clear { get; init; }

    /// <summary>
    /// Gets the view's place among the frame's views: a lower order is drawn first, so a higher one ends up on top. Views
    /// with equal orders are drawn in the order they are given in.
    /// </summary>
    /// <value>0 by default; any value.</value>
    public int Order { get; init; }

    /// <summary>Gets the name of the view's passes in graphics debuggers.</summary>
    /// <value>The null label by default, for no name.</value>
    public DebugLabel Label { get; init; }
}
