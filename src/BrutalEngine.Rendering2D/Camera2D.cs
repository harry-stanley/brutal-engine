using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// A 2D camera: the data a game sets to choose what part of the world a view shows and how it maps to pixels
/// (docs/design/rendering2d.md, section 2, "Cameras"). World space is y-down, like <see cref="Rect2D"/>.
/// </summary>
/// <remarks>
/// <para>
/// Plain unmanaged data with public fields, so a component or a scene can hold it. Start from <see cref="Default"/>:
/// <c>default(Camera2D)</c> has a <see cref="Zoom"/> of 0, which shows nothing.
/// </para>
/// <para>
/// The ranges in the field docs are what each field means. The type itself stores any value and checks nothing.
/// </para>
/// <para>
/// A mutable value type with no synchronisation: concurrent writes to one instance race. No member allocates.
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
    /// <see cref="CameraScaling.Screen"/> and <see cref="CameraScaling.PixelPerfect"/> it is meant to be 0.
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
    /// The rectangle, in world units, that the view stays inside, in every mode. An empty rectangle
    /// (<see cref="Rect2D.IsEmpty"/>, as in <see cref="Default"/>) means no limits.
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
}
