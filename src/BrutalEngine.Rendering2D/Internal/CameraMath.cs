using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D.Internal;

/// <summary>
/// The view computation behind <see cref="Camera2D.ComputeView"/> (docs/design/rendering2d.md, section 2, "Cameras").
/// </summary>
/// <remarks>
/// Pure and allocation-free except on the throwing paths. It works in <see cref="double"/> and rounds each output
/// field to <see cref="float"/> once, so the matrices and bounds don't collect rounding from intermediate products.
/// </remarks>
internal static class CameraMath
{
    /// <summary>The largest side of a pixel-perfect camera's virtual resolution, in pixels.</summary>
    private const float MaxVirtualSize = 8192f;

    /// <summary>Validates the input and computes the view; <see cref="Camera2D.ComputeView"/> documents the rules.</summary>
    internal static CameraView2D ComputeView(
        in Camera2D camera, int targetWidth, int targetHeight, in Rect2D normalizedViewport)
    {
        if (targetWidth < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(targetWidth), targetWidth, "The target width must be at least 1 pixel.");
        }

        if (targetHeight < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(targetHeight), targetHeight, "The target height must be at least 1 pixel.");
        }

        ValidateViewport(normalizedViewport);
        ValidateCamera(camera);

        ScissorRect area = Area(targetWidth, targetHeight, normalizedViewport);
        if (camera.Scaling == CameraScaling.Screen)
        {
            // One world unit is Zoom pixels and the position is the area's top-left corner.
            return Build(camera, area, area, camera.Zoom, 1.0, 0.0, area.X, area.Y);
        }

        double fitX = area.Width / (double)camera.ReferenceSize.X;
        double fitY = area.Height / (double)camera.ReferenceSize.Y;
        double fit = camera.Scaling == CameraScaling.HdCrop ? Math.Max(fitX, fitY) : Math.Min(fitX, fitY);
        if (camera.Scaling == CameraScaling.PixelPerfect)
        {
            // The largest whole factor that fits, or the fraction itself when the area is smaller than the virtual
            // resolution.
            double factor = fit >= 1.0 ? Math.Floor(fit) : fit;
            return BuildPixelPerfect(camera, area, Letterbox(area, camera.ReferenceSize, factor), factor);
        }

        ScissorRect viewport = camera.Scaling == CameraScaling.HdLetterbox ? Letterbox(area, camera.ReferenceSize, fit) : area;

        // The position is the viewport's centre, and the view turns by Rotation about it.
        return Build(
            camera,
            area,
            viewport,
            fit * camera.Zoom,
            Math.Cos(camera.Rotation),
            Math.Sin(camera.Rotation),
            viewport.X + (viewport.Width * 0.5),
            viewport.Y + (viewport.Height * 0.5));
    }

    /// <summary>
    /// The viewport times the target size, each edge rounded to the nearest pixel with halves away from zero; an empty
    /// viewport is the whole target.
    /// </summary>
    private static ScissorRect Area(int targetWidth, int targetHeight, in Rect2D viewport)
    {
        if (viewport.IsEmpty)
        {
            return new ScissorRect(0, 0, targetWidth, targetHeight);
        }

        // Each edge comes from its own normalised value, so a view whose X + Width equals the next view's X gets the
        // same pixel edge. A float times an int is exact in double for any target size a GPU can have.
        int x0 = RoundEdge(viewport.X, targetWidth);
        int y0 = RoundEdge(viewport.Y, targetHeight);
        int x1 = RoundEdge(viewport.MaxX, targetWidth);
        int y1 = RoundEdge(viewport.MaxY, targetHeight);
        return new ScissorRect(x0, y0, x1 - x0, y1 - y0);
    }

    // `normalized` is in 0..1 (validated), so the result is in 0..size.
    private static int RoundEdge(float normalized, int size) =>
        (int)Math.Round(normalized * (double)size, MidpointRounding.AwayFromZero);

    /// <summary>
    /// The drawn rectangle of HdLetterbox and PixelPerfect: the reference size at <paramref name="fit"/> pixels per unit,
    /// rounded, centred in the area with its left and top offsets rounded down.
    /// </summary>
    private static ScissorRect Letterbox(in ScissorRect area, Vector2 referenceSize, double fit)
    {
        // `fit` is at most the smaller of the two fits, so each product is at most the area's side; the Min only absorbs
        // rounding in the division that made `fit`.
        int width = (int)Math.Min(Math.Round(referenceSize.X * fit, MidpointRounding.AwayFromZero), area.Width);
        int height = (int)Math.Min(Math.Round(referenceSize.Y * fit, MidpointRounding.AwayFromZero), area.Height);
        return new ScissorRect(area.X + ((area.Width - width) / 2), area.Y + ((area.Height - height) / 2), width, height);
    }

    /// <summary>
    /// The snapping rule (section 2, "Snapping"): a world coordinate rounded to the nearest whole pixel,
    /// <c>round(value * pixelsPerUnit) / pixelsPerUnit</c> with halves away from zero.
    /// </summary>
    /// <param name="value">The world coordinate, finite.</param>
    /// <param name="pixelsPerUnit">Pixels per world unit, finite and greater than 0.</param>
    /// <param name="remainder">What the rounding dropped, in pixels, from -0.5 to 0.5 with both ends included.</param>
    /// <returns>The snapped coordinate in world units.</returns>
    internal static double SnapToPixel(double value, double pixelsPerUnit, out double remainder)
    {
        double pixels = value * pixelsPerUnit;
        double rounded = Math.Round(pixels, MidpointRounding.AwayFromZero);
        remainder = pixels - rounded;
        return rounded / pixelsPerUnit;
    }

    /// <summary>
    /// The camera's position moved the least distance that brings what it shows inside its limits, per axis; an axis that
    /// shows more than the limits hold is centred on them, and empty limits move nothing. What it shows is centred
    /// (<paramref name="offsetX"/>, <paramref name="offsetY"/>) from the position, with these half-extents in world units.
    /// </summary>
    private static (double X, double Y) Limit(in Camera2D camera, double offsetX, double offsetY, double extentX, double extentY)
    {
        Rect2D limits = camera.Limits;
        return limits.IsEmpty
            ? (camera.Position.X, camera.Position.Y)
            : (Axis(camera.Position.X, offsetX, extentX, limits.X, limits.Width), Axis(camera.Position.Y, offsetY, extentY, limits.Y, limits.Height));

        static double Axis(double position, double offset, double extent, double start, double size)
        {
            // The positions that put the near edge and the far edge on the limits'. They cross when the span is larger than
            // the limits, and their middle is then the position that centres it.
            double low = start + extent - offset;
            double high = start + size - extent - offset;
            return low <= high ? Math.Clamp(position, low, high) : (low + high) * 0.5;
        }
    }

    /// <summary>
    /// Builds a pixel-perfect view from its viewport and upscale factor: the limits, then the snapping, then two mappings.
    /// The virtual target is centred on the snapped position, with a pixel more on each side when smoothing. The shown
    /// window, always the reference size, fills the viewport and is centred on the snapped position, or on the position
    /// before snapping when smoothing.
    /// </summary>
    private static CameraView2D BuildPixelPerfect(in Camera2D camera, ScissorRect area, ScissorRect viewport, double factor)
    {
        if (viewport.Width == 0 || viewport.Height == 0)
        {
            return NothingShown(area, viewport);
        }

        // Whole numbers from 1 to 8,192 (validated).
        int width = (int)camera.ReferenceSize.X;
        int height = (int)camera.ReferenceSize.Y;
        bool smoothing = camera.SubpixelSmoothing;
        int virtualWidth = smoothing ? width + 2 : width;
        int virtualHeight = smoothing ? height + 2 : height;
        double perUnit = (double)camera.PixelsPerUnit * camera.Zoom;

        // The limits hold the shown window, so smoothing doesn't change where the camera stops.
        (double px, double py) = Limit(camera, 0.0, 0.0, width / (2.0 * perUnit), height / (2.0 * perUnit));
        double snappedX = SnapToPixel(px, perUnit, out double remainderX);
        double snappedY = SnapToPixel(py, perUnit, out double remainderY);
        double shownX = smoothing ? px : snappedX;
        double shownY = smoothing ? py : snappedY;

        // World to pixels: the window's sides are the viewport's. The two scales differ only when a factor below 1 rounded
        // the viewport.
        double scaleX = perUnit * viewport.Width / width;
        double scaleY = perUnit * viewport.Height / height;
        double originX = viewport.X + (viewport.Width * 0.5);
        double originY = viewport.Y + (viewport.Height * 0.5);

        // World to the virtual target's clip space, y-up.
        double clipX = 2.0 * perUnit / virtualWidth;
        double clipY = -2.0 * perUnit / virtualHeight;

        return new CameraView2D
        {
            WorldToPixels = new Matrix3x2(
                (float)scaleX, 0f, 0f, (float)scaleY, (float)(originX - (shownX * scaleX)), (float)(originY - (shownY * scaleY))),
            PixelsToWorld = new Matrix3x2(
                (float)(1.0 / scaleX), 0f, 0f, (float)(1.0 / scaleY), (float)(shownX - (originX / scaleX)), (float)(shownY - (originY / scaleY))),
            WorldToClip = new Matrix3x2((float)clipX, 0f, 0f, (float)clipY, (float)(-snappedX * clipX), (float)(-snappedY * clipY)),
            VisibleBounds = new Rect2D(
                (float)(snappedX - (virtualWidth / (2.0 * perUnit))),
                (float)(snappedY - (virtualHeight / (2.0 * perUnit))),
                (float)(virtualWidth / perUnit),
                (float)(virtualHeight / perUnit)),
            Viewport = viewport,
            Area = area,
            VirtualWidth = virtualWidth,
            VirtualHeight = virtualHeight,
            UpscaleFactor = (float)factor,
            SubpixelOffset = smoothing ? new Vector2((float)remainderX, (float)remainderY) : Vector2.Zero,
        };
    }

    // No pixel to draw or pick.
    private static CameraView2D NothingShown(ScissorRect area, ScissorRect viewport) => new() { Area = area, Viewport = viewport };

    /// <summary>
    /// Builds a Screen or HD view: world to pixels is "subtract the position, turn by -rotation, scale, add the origin",
    /// pixels to world is its exact inverse, and world to clip maps the viewport onto (-1, 1)..(1, -1), y-up.
    /// </summary>
    private static CameraView2D Build(
        in Camera2D camera,
        ScissorRect area,
        ScissorRect viewport,
        double scale,
        double cos,
        double sin,
        double originX,
        double originY)
    {
        if (viewport.Width == 0 || viewport.Height == 0)
        {
            return NothingShown(area, viewport);
        }

        // Pixels to world: the inverse of world to pixels, built directly rather than by inverting a float matrix.
        double n11 = cos / scale;
        double n12 = sin / scale;
        double n21 = -sin / scale;
        double n22 = cos / scale;

        // The visible bounds: the viewport's centre in world units from the position, and the half-extents of the turned
        // viewport.
        double halfWidth = viewport.Width / (2.0 * scale);
        double halfHeight = viewport.Height / (2.0 * scale);
        double centreX = viewport.X + (viewport.Width * 0.5) - originX;
        double centreY = viewport.Y + (viewport.Height * 0.5) - originY;
        double offsetX = (centreX * n11) + (centreY * n21);
        double offsetY = (centreX * n12) + (centreY * n22);
        double extentX = (Math.Abs(cos) * halfWidth) + (Math.Abs(sin) * halfHeight);
        double extentY = (Math.Abs(sin) * halfWidth) + (Math.Abs(cos) * halfHeight);

        // The position the limits allow is the one every output uses.
        (double px, double py) = Limit(camera, offsetX, offsetY, extentX, extentY);

        // World to pixels (row vectors): the rotation by -Rotation, times the scale, then the translation that puts
        // the position on the origin.
        double m11 = scale * cos;
        double m12 = -scale * sin;
        double m21 = scale * sin;
        double m22 = scale * cos;
        double m31 = originX - ((px * m11) + (py * m21));
        double m32 = originY - ((px * m12) + (py * m22));
        double n31 = px - ((originX * n11) + (originY * n21));
        double n32 = py - ((originX * n12) + (originY * n22));

        // World to clip: pixels relative to the viewport, scaled to 2 / size, with y flipped because clip space is
        // y-up (docs/design/graphics.md, section 7) while pixels grow down.
        double clipX = 2.0 / viewport.Width;
        double clipY = -2.0 / viewport.Height;

        return new CameraView2D
        {
            WorldToPixels = new Matrix3x2((float)m11, (float)m12, (float)m21, (float)m22, (float)m31, (float)m32),
            PixelsToWorld = new Matrix3x2((float)n11, (float)n12, (float)n21, (float)n22, (float)n31, (float)n32),
            WorldToClip = new Matrix3x2(
                (float)(m11 * clipX),
                (float)(m12 * clipY),
                (float)(m21 * clipX),
                (float)(m22 * clipY),
                (float)(((m31 - viewport.X) * clipX) - 1.0),
                (float)(((m32 - viewport.Y) * clipY) + 1.0)),
            VisibleBounds = new Rect2D(
                (float)(px + offsetX - extentX), (float)(py + offsetY - extentY), (float)(2.0 * extentX), (float)(2.0 * extentY)),
            Viewport = viewport,
            Area = area,
        };
    }

    private static void ValidateViewport(in Rect2D normalizedViewport)
    {
        ReadOnlySpan<float> values = [normalizedViewport.X, normalizedViewport.Y, normalizedViewport.Width, normalizedViewport.Height];
        for (int i = 0; i < values.Length; i++)
        {
            // Written so that NaN fails it.
            if (!(values[i] is >= 0f and <= 1f))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"normalizedViewport.{RectField(i)} is {values[i]}: it must be a finite value from 0 to 1."),
                    nameof(normalizedViewport));
            }
        }

        // The sums are taken in float, as Rect2D.MaxX and MaxY are, so (x, 1 - x) always passes.
        if (normalizedViewport.MaxX > 1f)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"normalizedViewport.X + Width is {normalizedViewport.MaxX}: the viewport's right edge must be at most 1."),
                nameof(normalizedViewport));
        }

        if (normalizedViewport.MaxY > 1f)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"normalizedViewport.Y + Height is {normalizedViewport.MaxY}: the viewport's bottom edge must be at most 1."),
                nameof(normalizedViewport));
        }
    }

    [SuppressMessage(
        "Usage",
        "CA2208:Instantiate argument exceptions correctly",
        Justification = "The camera is the instance Camera2D.ComputeView runs on, not a parameter: each exception names the invalid field as its ParamName, as the design note asks.")]
    private static void ValidateCamera(in Camera2D camera)
    {
        if ((uint)camera.Scaling > (uint)CameraScaling.PixelPerfect)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.Scaling is {(int)camera.Scaling}: not a defined CameraScaling."), nameof(Camera2D.Scaling));
        }

        if (!float.IsFinite(camera.Position.X) || !float.IsFinite(camera.Position.Y))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.Position is {camera.Position}: both components must be finite."), nameof(Camera2D.Position));
        }

        if (!float.IsFinite(camera.Rotation))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.Rotation is {camera.Rotation}: it must be finite."), nameof(Camera2D.Rotation));
        }

        if (!(camera.Zoom > 0f && float.IsFinite(camera.Zoom)))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.Zoom is {camera.Zoom}: it must be finite and greater than 0."), nameof(Camera2D.Zoom));
        }

        // Before the emptiness test, so that a non-finite field never counts as "no limits".
        ReadOnlySpan<float> limits = [camera.Limits.X, camera.Limits.Y, camera.Limits.Width, camera.Limits.Height];
        for (int i = 0; i < limits.Length; i++)
        {
            if (!float.IsFinite(limits[i]))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Camera2D.Limits.{RectField(i)} is {limits[i]}: it must be finite."), nameof(Camera2D.Limits));
            }
        }

        // Exactly 0 (either sign) is required; the rotation is finite here, so a non-zero magnitude is the test.
        if (camera.Scaling is CameraScaling.Screen or CameraScaling.PixelPerfect && MathF.Abs(camera.Rotation) > 0f)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.Rotation is {camera.Rotation}: it must be 0 in {camera.Scaling}, which doesn't rotate."),
                nameof(Camera2D.Rotation));
        }

        if (camera.Scaling == CameraScaling.Screen)
        {
            return;
        }

        Vector2 reference = camera.ReferenceSize;
        if (camera.Scaling == CameraScaling.PixelPerfect)
        {
            if (!(IsVirtualSize(reference.X) && IsVirtualSize(reference.Y)))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Camera2D.ReferenceSize is {reference}: in PixelPerfect both components must be whole numbers from 1 to 8,192."),
                    nameof(Camera2D.ReferenceSize));
            }

            if (!(camera.PixelsPerUnit > 0f && float.IsFinite(camera.PixelsPerUnit)))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Camera2D.PixelsPerUnit is {camera.PixelsPerUnit}: it must be finite and greater than 0."),
                    nameof(Camera2D.PixelsPerUnit));
            }

            return;
        }

        if (!(reference.X > 0f && reference.Y > 0f && float.IsFinite(reference.X) && float.IsFinite(reference.Y)))
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Camera2D.ReferenceSize is {reference}: in the HD modes both components must be finite and greater than 0."),
                nameof(Camera2D.ReferenceSize));
        }
    }

    // False for NaN, which fails both comparisons.
    private static bool IsVirtualSize(float value) => value is >= 1f and <= MaxVirtualSize && float.IsInteger(value);

    private static string RectField(int index) => index switch
    {
        0 => "X",
        1 => "Y",
        2 => "Width",
        _ => "Height",
    };
}
