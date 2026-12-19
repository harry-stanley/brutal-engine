using System.Numerics;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// One camera's view of a render target: the transforms between world units and pixels, the world bounds the view
/// shows and the target pixels it covers (docs/design/rendering2d.md, section 2, "Cameras"). It holds the result of
/// computing a view from a <see cref="Camera2D"/>, the target's size in pixels and the view's viewport; this type
/// doesn't compute it, and the computation isn't part of the engine yet.
/// </summary>
/// <remarks>
/// <para>
/// The matrices use the <see cref="System.Numerics"/> row-vector convention
/// (<see cref="Vector2.Transform(Vector2, Matrix3x2)"/>). Pixel coordinates have their origin at the target's top-left
/// corner and grow right and down.
/// </para>
/// <para>
/// <c>default(CameraView2D)</c> has every field zero: all-zero matrices (not <see cref="Matrix3x2.Identity"/>), zero
/// rectangles and zero sizes.
/// </para>
/// <para>
/// An immutable value: every member is safe to call from any thread. Equality compares every field. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct CameraView2D
{
    /// <summary>
    /// Gets the transform from world units to the clip space of the pass that draws the view: the virtual target's in
    /// <see cref="CameraScaling.PixelPerfect"/>, the final target's otherwise.
    /// </summary>
    /// <value>A row-vector matrix.</value>
    public Matrix3x2 WorldToClip { get; init; }

    /// <summary>Gets the transform from world units to the final target's pixels.</summary>
    /// <value>A row-vector matrix; pixels have a top-left origin.</value>
    public Matrix3x2 WorldToPixels { get; init; }

    /// <summary>
    /// Gets the transform from the final target's pixels back to world units: the inverse of
    /// <see cref="WorldToPixels"/>, for picking.
    /// </summary>
    /// <value>A row-vector matrix.</value>
    public Matrix3x2 PixelsToWorld { get; init; }

    /// <summary>Gets the axis-aligned world bounds of what the view shows: the culling bounds.</summary>
    /// <value>A rectangle in world units.</value>
    public Rect2D VisibleBounds { get; init; }

    /// <summary>Gets the area the view draws, in the final target's pixels: inside any letterbox bars.</summary>
    /// <value>A rectangle in whole pixels.</value>
    public ScissorRect Viewport { get; init; }

    /// <summary>Gets the view's whole area, in the final target's pixels, letterbox bars included.</summary>
    /// <value>A rectangle in whole pixels.</value>
    public ScissorRect Area { get; init; }

    /// <summary>Gets the virtual target's width in pixels in <see cref="CameraScaling.PixelPerfect"/>.</summary>
    /// <value>The width in <see cref="CameraScaling.PixelPerfect"/>; 0 in the other modes.</value>
    public int VirtualWidth { get; init; }

    /// <summary>Gets the virtual target's height in pixels in <see cref="CameraScaling.PixelPerfect"/>.</summary>
    /// <value>The height in <see cref="CameraScaling.PixelPerfect"/>; 0 in the other modes.</value>
    public int VirtualHeight { get; init; }

    /// <summary>
    /// Gets the factor by which <see cref="CameraScaling.PixelPerfect"/> upscales the virtual target into
    /// <see cref="Viewport"/>.
    /// </summary>
    /// <value>
    /// A whole number from 1 up, or a fraction below 1 when the area is smaller than the virtual resolution. Only
    /// <see cref="CameraScaling.PixelPerfect"/> uses it.
    /// </value>
    public float UpscaleFactor { get; init; }

    /// <summary>
    /// Gets the camera's rounding remainder that <see cref="CameraScaling.PixelPerfect"/> with
    /// <see cref="Camera2D.SubpixelSmoothing"/> shifts the upscale by, so a slow camera pans smoothly.
    /// </summary>
    /// <value>Virtual pixels, each component in [-0.5, 0.5).</value>
    public Vector2 SubpixelOffset { get; init; }
}
