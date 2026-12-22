using System;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using BrutalEngine.Rendering2D.Internal;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// A 2D camera: the data a game sets to choose what part of the world a view shows and how it maps to pixels
/// (docs/design/rendering2d.md, section 2, "Cameras"). World space is y-down, like <see cref="Rect2D"/>.
/// </summary>
/// <remarks>
/// <para>
/// Plain unmanaged data with public fields, so a component or a scene can hold it. Start from <see cref="Default"/>:
/// <c>default(Camera2D)</c> has a <see cref="Zoom"/> of 0, for which <see cref="ComputeView"/> throws an
/// <see cref="ArgumentException"/>.
/// </para>
/// <para>
/// The ranges in the field docs are what each field means. The fields store any value, and
/// <see cref="ComputeView"/> checks the ones its mode uses.
/// </para>
/// <para>
/// A mutable value type with no synchronisation: concurrent writes to one instance race. No member allocates,
/// except <see cref="ComputeView"/> for the exception when it throws.
/// </para>
/// </remarks>
public struct Camera2D
{
    /// <summary>
    /// The camera's position in world units: the centre of the view in the HD and <see cref="CameraScaling.PixelPerfect"/>
    /// modes, and the area's top-left corner in <see cref="CameraScaling.Screen"/>. Every mode uses it.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public Vector2 Position;

    /// <summary>
    /// The rotation in radians, clockwise on screen (world space is y-down). Only the HD modes rotate: in
    /// <see cref="CameraScaling.Screen"/> and <see cref="CameraScaling.PixelPerfect"/> it must be 0.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public float Rotation;

    /// <summary>
    /// The magnification, greater than 0, in every mode: 2 shows half as much of the world along each axis and 0.5
    /// twice as much. In <see cref="CameraScaling.Screen"/> one world unit is <see cref="Zoom"/> pixels.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public float Zoom;

    /// <summary>How world units map to the pixels of the view's area; see <see cref="CameraScaling"/>.</summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public CameraScaling Scaling;

    /// <summary>
    /// In the HD modes, the world units seen at <see cref="Zoom"/> 1, both components greater than 0. In
    /// <see cref="CameraScaling.PixelPerfect"/>, the virtual resolution in pixels: whole numbers from 1 to 8,192.
    /// <see cref="CameraScaling.Screen"/> doesn't use it.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public Vector2 ReferenceSize;

    /// <summary>
    /// In <see cref="CameraScaling.PixelPerfect"/> only, the virtual pixels per world unit at <see cref="Zoom"/> 1,
    /// greater than 0. The other modes don't use it.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public float PixelsPerUnit;

    /// <summary>
    /// The rectangle, in world units, that the view stays inside, in every mode, with every field finite. An empty
    /// rectangle (<see cref="Rect2D.IsEmpty"/>, as in <see cref="Default"/>) means no limits.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public Rect2D Limits;

    /// <summary>
    /// In <see cref="CameraScaling.PixelPerfect"/> only, whether a camera position between virtual pixels pans
    /// smoothly at the output resolution while the scene stays on its pixel grid. The other modes don't use it.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1051:Do not declare visible instance fields",
        Justification = "Cameras are plain data a component or a scene can hold (docs/design/rendering2d.md, section 2).")]
    public bool SubpixelSmoothing;

    /// <summary>
    /// Gets the starting camera: <see cref="CameraScaling.Screen"/> at <see cref="Zoom"/> 1, with every other field 0
    /// (position at the origin, no rotation, empty <see cref="Limits"/>, smoothing off).
    /// </summary>
    /// <value>A new value on every read, built from constants, so every read is equal.</value>
    public static Camera2D Default => new() { Zoom = 1f, Scaling = CameraScaling.Screen };

    /// <summary>
    /// Computes the camera's view of a render target: the area it covers in the target's pixels, the transforms
    /// between world units and pixels, and the world bounds it shows (docs/design/rendering2d.md, section 2).
    /// </summary>
    /// <param name="targetWidth">The render target's width in pixels, at least 1.</param>
    /// <param name="targetHeight">The render target's height in pixels, at least 1.</param>
    /// <param name="normalizedViewport">
    /// The part of the target the view covers, as fractions of its size: every field from 0 to 1, with
    /// <c>X + Width</c> and <c>Y + Height</c> at most 1. An empty rectangle (<see cref="Rect2D.IsEmpty"/>, such as
    /// <c>default</c>) is the whole target.
    /// </param>
    /// <returns>
    /// <para>
    /// The view. <see cref="CameraView2D.Area"/> is the viewport times the target size with each edge rounded to the
    /// nearest pixel, halves away from zero (<c>x0 = round(X * targetWidth)</c>,
    /// <c>x1 = round((X + Width) * targetWidth)</c>, the same for y), so two views that share an edge share it exactly.
    /// </para>
    /// <para>
    /// <see cref="CameraScaling.Screen"/>: one world unit is <see cref="Zoom"/> pixels, <see cref="Position"/> is the
    /// area's top-left corner and <see cref="CameraView2D.Viewport"/> is the area. The HD modes use
    /// <c>s = min(areaWidth / ReferenceSize.X, areaHeight / ReferenceSize.Y) * Zoom</c> pixels per world unit
    /// (<c>max</c> in <see cref="CameraScaling.HdCrop"/>), put <see cref="Position"/> at the centre of the viewport and
    /// turn the view by <see cref="Rotation"/>: the rectangle of world the view shows turns clockwise on screen, so
    /// the world appears to turn the other way. <see cref="CameraScaling.HdLetterbox"/>'s viewport is a
    /// <c>round(ReferenceSize.X * s / Zoom)</c> by <c>round(ReferenceSize.Y * s / Zoom)</c> pixel rectangle centred in
    /// the area, its left and top offsets rounded down, with bars around it; <see cref="CameraScaling.HdCrop"/> and
    /// <see cref="CameraScaling.HdExpand"/> draw the whole area.
    /// </para>
    /// <para>
    /// <see cref="CameraScaling.PixelPerfect"/>: the scene is drawn into a virtual target of <see cref="ReferenceSize"/>
    /// pixels at <c>k = PixelsPerUnit * Zoom</c> virtual pixels per world unit, which is then upscaled into the viewport.
    /// <see cref="CameraView2D.UpscaleFactor"/> is the largest whole number of target pixels per virtual pixel that fits
    /// the area, or the fraction that fits when the area is smaller than the virtual resolution; the image is then no
    /// longer pixel-exact. The viewport is <see cref="ReferenceSize"/> times that factor, rounded and centred as in
    /// <see cref="CameraScaling.HdLetterbox"/>, and the shown pixels fill it, so with a fraction the scales along the two
    /// axes can differ by the rounding. The position is snapped to the nearest virtual pixel,
    /// <c>round(p * k) / k</c> with halves away from zero. With <see cref="SubpixelSmoothing"/> the virtual target is one
    /// pixel larger on each side and <see cref="CameraView2D.SubpixelOffset"/> is what the rounding dropped,
    /// <c>p * k - round(p * k)</c>: the upscale shows the target's centred <see cref="ReferenceSize"/> window shifted by
    /// it, so what is seen follows the position before snapping.
    /// </para>
    /// <para>
    /// <see cref="Limits"/>: before snapping, the position moves the least distance that keeps what the view shows inside
    /// them. An axis on which the view shows more than the limits hold is centred on them. They hold the shown window, not
    /// the extra pixels of <see cref="SubpixelSmoothing"/>, so smoothing doesn't change where the camera stops. Without
    /// smoothing, snapping can then move a <see cref="CameraScaling.PixelPerfect"/> view up to half a virtual pixel past a
    /// limit.
    /// </para>
    /// <para>
    /// <see cref="CameraView2D.WorldToPixels"/> maps world units to the target's pixels (top-left origin),
    /// <see cref="CameraView2D.PixelsToWorld"/> is its inverse, and <see cref="CameraView2D.WorldToClip"/> maps world
    /// units to the clip space of a pass whose viewport is <see cref="CameraView2D.Viewport"/>: its top-left corner
    /// goes to (-1, 1) and its bottom-right corner to (1, -1), because clip space is y-up
    /// (docs/design/graphics.md, section 7). <see cref="CameraView2D.VisibleBounds"/> is the world bounds of the
    /// viewport's corners. In <see cref="CameraScaling.PixelPerfect"/> the clip space and the bounds are those of the whole
    /// virtual target instead, its extra pixels included. In the other modes <see cref="CameraView2D.VirtualWidth"/>,
    /// <see cref="CameraView2D.VirtualHeight"/>, <see cref="CameraView2D.UpscaleFactor"/> and
    /// <see cref="CameraView2D.SubpixelOffset"/> are 0.
    /// </para>
    /// <para>
    /// A viewport with no pixels along an axis (an area narrower than half a pixel, or a centred rectangle that
    /// rounds to nothing) shows nothing: only <see cref="CameraView2D.Area"/> and <see cref="CameraView2D.Viewport"/>
    /// are set, and every other field is zero, as in <c>default(CameraView2D)</c>. Extreme but valid values (a
    /// <see cref="Position"/>, <see cref="Zoom"/>, <see cref="ReferenceSize"/>, <see cref="PixelsPerUnit"/> or
    /// <see cref="Limits"/> field near the ends of <see cref="float"/>'s range) can give infinite or zero matrix entries
    /// and <see cref="CameraView2D.VisibleBounds"/> fields. With a very small <see cref="Zoom"/> or
    /// <see cref="PixelsPerUnit"/> the bounds can start at minus infinity with an infinite size, and
    /// <see cref="Rect2D.Intersects"/> is then false for every rectangle.
    /// </para>
    /// </returns>
    /// <remarks>
    /// <para>
    /// Only the fields the mode uses are checked: <see cref="Position"/>, <see cref="Rotation"/>, <see cref="Zoom"/>,
    /// <see cref="Scaling"/> and <see cref="Limits"/> always, <see cref="ReferenceSize"/> in the HD modes and
    /// <see cref="CameraScaling.PixelPerfect"/>, <see cref="PixelsPerUnit"/> in
    /// <see cref="CameraScaling.PixelPerfect"/>.
    /// </para>
    /// <para>
    /// A pure function of the camera and the arguments, safe to call from any thread while nothing writes the camera.
    /// Allocates nothing, except the exception when it throws.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="targetWidth"/> or <paramref name="targetHeight"/> is less than 1.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A field of <paramref name="normalizedViewport"/> is NaN, infinite or outside 0 to 1, or its right or bottom
    /// edge is past 1 (the parameter is <paramref name="normalizedViewport"/>); or a camera field is invalid, and the
    /// exception names it: <see cref="Scaling"/> isn't a defined <see cref="CameraScaling"/>; <see cref="Position"/>
    /// or <see cref="Rotation"/> isn't finite; <see cref="Zoom"/> isn't finite and greater than 0; a field of
    /// <see cref="Limits"/> isn't finite, even when another field makes the rectangle empty; <see cref="Rotation"/> isn't
    /// 0 in <see cref="CameraScaling.Screen"/> or <see cref="CameraScaling.PixelPerfect"/>; in an HD mode, a component of
    /// <see cref="ReferenceSize"/> isn't finite and greater than 0; or, in <see cref="CameraScaling.PixelPerfect"/>, a
    /// component of <see cref="ReferenceSize"/> isn't a whole number from 1 to 8,192, or <see cref="PixelsPerUnit"/> isn't
    /// finite and greater than 0.
    /// </exception>
    public readonly CameraView2D ComputeView(int targetWidth, int targetHeight, in Rect2D normalizedViewport) =>
        CameraMath.ComputeView(this, targetWidth, targetHeight, normalizedViewport);
}
