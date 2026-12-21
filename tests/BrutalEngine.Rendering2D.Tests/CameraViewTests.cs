using System;
using System.Collections.Generic;
using System.Numerics;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

/// <summary>
/// Hand-worked cases for <see cref="Camera2D.ComputeView"/> (docs/design/rendering2d.md, section 2). Every expected
/// value below is worked out by hand from the note's formulas, not computed by the code under test.
/// </summary>
public sealed class CameraViewTests
{
    // Hand-worked values are given to 3 decimals: an absolute 0.002 covers that, plus 1e-5 relative for float rounding.
    private const float AbsoluteTolerance = 2e-3f;
    private const float RelativeTolerance = 1e-5f;

    // The HD cases' camera: a 16:9 reference size of 320 x 180 world units, centred on (100, 50).
    private static readonly Vector2 _hdReference = new(320f, 180f);
    private static readonly Vector2 _hdPosition = new(100f, 50f);

    private static readonly float[] _nonFinite = [float.NaN, float.PositiveInfinity, float.NegativeInfinity];

    private static readonly CameraScaling[] _hdModes = [CameraScaling.HdLetterbox, CameraScaling.HdCrop, CameraScaling.HdExpand];

    // Built after the arrays above, which the builders read (static fields initialise in declaration order).
    private static readonly Dictionary<string, InvalidCase> _invalid = BuildInvalid();

    private static readonly Dictionary<string, EdgeCase> _edges = BuildEdges();

    public static TheoryData<float, float, float, float> EmptyViewports => new()
    {
        { 0f, 0f, 0f, 0f },
        { 0.25f, 0.5f, 0f, 0.5f },
        { 0.3f, 0.2f, 0.4f, 0f },
        { 1f, 1f, 0f, 0f },
    };

    public static TheoryData<string> InvalidCases => new(_invalid.Keys);

    public static TheoryData<string> EdgeCases => new(_edges.Keys);

    [Theory]
    [MemberData(nameof(EmptyViewports))]
    public void Area_EmptyViewportIsWholeTarget(float x, float y, float width, float height)
    {
        CameraView2D view = Camera2D.Default.ComputeView(800, 600, new Rect2D(x, y, width, height));

        Assert.Equal(new ScissorRect(0, 0, 800, 600), view.Area);
        Assert.Equal(view.Area, view.Viewport);
    }

    [Fact]
    public void Area_HalfPixelRoundsAway()
    {
        // 0.25 * 10 = 2.5 -> 3, 0.75 * 10 = 7.5 -> 8; 0.25 * 6 = 1.5 -> 2, 0.75 * 6 = 4.5 -> 5. Every product is exact in
        // binary, so these are true halves: truncation gives (2, 1, 5, 3) and rounding to even (2, 2, 6, 3).
        CameraView2D view = Camera2D.Default.ComputeView(10, 6, new Rect2D(0.25f, 0.25f, 0.5f, 0.5f));

        Assert.Equal(new ScissorRect(3, 2, 5, 3), view.Area);
    }

    [Fact]
    public void Area_NonHalfRoundsToNearest()
    {
        // 0.4 * 10 = 4.0000000596 -> 4 and 0.9 * 10 = 8.9999997616 -> 9 (both floats as stored); 0.35 * 20 = 6.9999998808
        // -> 7 and 0.95 * 20 = 18.999999762 -> 19. Truncation would give (3, 6, 5, 12).
        CameraView2D view = Camera2D.Default.ComputeView(10, 20, new Rect2D(0.4f, 0.35f, 0.5f, 0.6f));

        Assert.Equal(new ScissorRect(4, 7, 5, 12), view.Area);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2f)]
    public void Screen_HandWorked(float zoom)
    {
        // 800 x 600 target, viewport (0.25, 0.5, 0.5, 0.5): area (200, 300) to (600, 600). The camera's position
        // (10, -20) is the area's top-left; the area shows 400 / zoom by 300 / zoom world units.
        Camera2D camera = Camera2D.Default;
        camera.Zoom = zoom;
        camera.Position = new Vector2(10f, -20f);

        CameraView2D view = camera.ComputeView(800, 600, new Rect2D(0.25f, 0.5f, 0.5f, 0.5f));

        Assert.Equal(new ScissorRect(200, 300, 400, 300), view.Area);
        Assert.Equal(view.Area, view.Viewport);
        Assert.Equal(new Matrix3x2(zoom, 0f, 0f, zoom, 200f - (10f * zoom), 300f + (20f * zoom)), view.WorldToPixels);
        Assert.Equal(new Rect2D(10f, -20f, 400f / zoom, 300f / zoom), view.VisibleBounds);

        // Each corner of the area: (world, pixel, clip).
        (Vector2 World, Vector2 Pixel, Vector2 Clip)[] corners =
        [
            (new Vector2(10f, -20f), new Vector2(200f, 300f), new Vector2(-1f, 1f)),
            (new Vector2(10f + (400f / zoom), -20f), new Vector2(600f, 300f), new Vector2(1f, 1f)),
            (new Vector2(10f, -20f + (300f / zoom)), new Vector2(200f, 600f), new Vector2(-1f, -1f)),
            (new Vector2(10f + (400f / zoom), -20f + (300f / zoom)), new Vector2(600f, 600f), new Vector2(1f, -1f)),
        ];
        foreach ((Vector2 world, Vector2 pixel, Vector2 clip) in corners)
        {
            AssertNear(pixel, Vector2.Transform(world, view.WorldToPixels));
            AssertNear(world, Vector2.Transform(pixel, view.PixelsToWorld));
            AssertNear(clip, Vector2.Transform(world, view.WorldToClip));
        }

        AssertNoPixelPerfectFields(view);
    }

    [Theory]
    // 16:9 target: the reference fits exactly, 4 pixels per unit at zoom 1.
    [InlineData(1280, 720, 1f, 0, 0, 1280, 720, 4.0, 320f, 180f)]
    [InlineData(1280, 720, 2f, 0, 0, 1280, 720, 8.0, 160f, 90f)]
    // 4:3 target: 1024 / 320 = 3.2 < 768 / 180; 180 * 3.2 = 576 rows, bars of (768 - 576) / 2 = 96 above and below.
    [InlineData(1024, 768, 1f, 0, 96, 1024, 576, 3.2, 320f, 180f)]
    [InlineData(1024, 768, 2f, 0, 96, 1024, 576, 6.4, 160f, 90f)]
    // An odd leftover: (767 - 576) / 2 = 95.5, so the top bar is 95 rows and the bottom one 96.
    [InlineData(1024, 767, 1f, 0, 95, 1024, 576, 3.2, 320f, 180f)]
    // 1000 / 320 = 3.125; 180 * 3.125 = 562.5 rounds away to 563 rows; (1000 - 563) / 2 = 218.5 floors to 218.
    [InlineData(1000, 1000, 1f, 0, 218, 1000, 563, 3.125, 320f, 180.16f)]
    // Wider than 16:9: 400 / 180 = 2.222 < 1000 / 320; 320 * 2.222 = 711.1 -> 711 columns, (1000 - 711) / 2 = 144.5 -> 144.
    [InlineData(1000, 400, 1f, 144, 0, 711, 400, 400.0 / 180.0, 319.95f, 180f)]
    public void HdLetterbox_HandWorked(
        int targetWidth, int targetHeight, float zoom, int vx, int vy, int vw, int vh, double scale, float visibleWidth, float visibleHeight) =>
        AssertHd(
            CameraScaling.HdLetterbox, targetWidth, targetHeight, zoom, new ScissorRect(vx, vy, vw, vh), scale, new Vector2(visibleWidth, visibleHeight));

    [Theory]
    [InlineData(1280, 720, 1f, 4.0, 320f, 180f)]
    [InlineData(1280, 720, 2f, 8.0, 160f, 90f)]
    // 4:3: 768 / 180 = 4.267 > 1024 / 320, so the height fills and the width is cut: 1024 / 4.267 = 240 units of 320.
    [InlineData(1024, 768, 1f, 768.0 / 180.0, 240f, 180f)]
    [InlineData(1024, 768, 2f, 2.0 * 768.0 / 180.0, 120f, 90f)]
    public void HdCrop_HandWorked(int targetWidth, int targetHeight, float zoom, double scale, float visibleWidth, float visibleHeight) =>
        AssertHd(
            CameraScaling.HdCrop, targetWidth, targetHeight, zoom, new ScissorRect(0, 0, targetWidth, targetHeight), scale, new Vector2(visibleWidth, visibleHeight));

    [Theory]
    [InlineData(1280, 720, 1f, 4.0, 320f, 180f)]
    [InlineData(1280, 720, 2f, 8.0, 160f, 90f)]
    // 4:3: 1024 / 320 = 3.2 fits the width, and 768 / 3.2 = 240 units show vertically, 60 more than the reference.
    [InlineData(1024, 768, 1f, 3.2, 320f, 240f)]
    [InlineData(1024, 768, 2f, 6.4, 160f, 120f)]
    public void HdExpand_HandWorked(int targetWidth, int targetHeight, float zoom, double scale, float visibleWidth, float visibleHeight) =>
        AssertHd(
            CameraScaling.HdExpand, targetWidth, targetHeight, zoom, new ScissorRect(0, 0, targetWidth, targetHeight), scale, new Vector2(visibleWidth, visibleHeight));

    [Fact]
    public void Hd_SubAreaViewport_CentresOnTheViewport()
    {
        // The right half of a 1280 x 720 target: area (640, 0, 640, 720). Letterboxed: 640 / 320 = 2 < 720 / 180, so the
        // viewport is 640 x 360 at y = (720 - 360) / 2 = 180, centred at pixel (960, 360).
        Camera2D camera = HdCamera(CameraScaling.HdLetterbox, 1f);

        CameraView2D view = camera.ComputeView(1280, 720, new Rect2D(0.5f, 0f, 0.5f, 1f));

        Assert.Equal(new ScissorRect(640, 0, 640, 720), view.Area);
        Assert.Equal(new ScissorRect(640, 180, 640, 360), view.Viewport);
        AssertNear(new Vector2(960f, 360f), Vector2.Transform(_hdPosition, view.WorldToPixels));
        AssertNear(new Vector2(-1f, 1f), Vector2.Transform(new Vector2(-60f, -40f), view.WorldToClip));
        AssertNear(new Vector2(1f, -1f), Vector2.Transform(new Vector2(260f, 140f), view.WorldToClip));
        AssertNear(new Rect2D(-60f, -40f, 320f, 180f), view.VisibleBounds);
    }

    [Theory]
    // 90 degrees: the 320 x 180 view stands on end, so its bounds are 180 x 320 around (100, 50). A world step right
    // (+x) shows as a step up on screen and a step down (+y) as a step right: the view turns clockwise, the world the
    // other way. 10 units are 40 pixels at 4 pixels per unit.
    [InlineData(90.0, 10f, -110f, 180f, 320f, 640f, 320f, 680f, 360f)]
    // 30 degrees: bounds 320 cos 30 + 180 sin 30 = 367.128 by 320 sin 30 + 180 cos 30 = 315.885. A step right shows as
    // 40 * (cos 30, -sin 30) = (34.641, -20) from the centre and a step down as 40 * (sin 30, cos 30) = (20, 34.641).
    [InlineData(30.0, -83.564f, -107.942f, 367.128f, 315.885f, 674.641f, 340f, 660f, 394.641f)]
    // -30 degrees mirrors it: the same bounds, and the steps turn the other way.
    [InlineData(-30.0, -83.564f, -107.942f, 367.128f, 315.885f, 674.641f, 380f, 620f, 394.641f)]
    public void Rotation_VisibleBoundsHandWorked(
        double degrees, float x, float y, float width, float height, float rightX, float rightY, float downX, float downY)
    {
        Camera2D camera = HdCamera(CameraScaling.HdLetterbox, 1f);
        camera.Rotation = (float)(degrees * Math.PI / 180.0);

        CameraView2D view = camera.ComputeView(1280, 720, default);

        Assert.Equal(new ScissorRect(0, 0, 1280, 720), view.Viewport);
        AssertNear(new Rect2D(x, y, width, height), view.VisibleBounds);
        AssertNear(new Vector2(640f, 360f), Vector2.Transform(_hdPosition, view.WorldToPixels));
        AssertNear(new Vector2(rightX, rightY), Vector2.Transform(_hdPosition + new Vector2(10f, 0f), view.WorldToPixels));
        AssertNear(new Vector2(downX, downY), Vector2.Transform(_hdPosition + new Vector2(0f, 10f), view.WorldToPixels));
        AssertNear(_hdPosition + new Vector2(10f, 0f), Vector2.Transform(new Vector2(rightX, rightY), view.PixelsToWorld));
        AssertNear(_hdPosition + new Vector2(0f, 10f), Vector2.Transform(new Vector2(downX, downY), view.PixelsToWorld));
    }

    [Theory]
    [InlineData(CameraScaling.Screen)]
    [InlineData(CameraScaling.HdLetterbox)]
    [InlineData(CameraScaling.HdCrop)]
    [InlineData(CameraScaling.HdExpand)]
    public void ComputeView_AreaWithNoPixel_ShowsNothing(CameraScaling scaling)
    {
        // The left third of a 1 x 2 target: round(1/3 * 1) = 0, so the area has no column. HdLetterbox's rectangle is
        // 0 x 0 there, centred at (0 + 0 / 2, 0 + 2 / 2) = (0, 1); the other modes draw the area itself.
        Camera2D camera = HdCamera(scaling, 1f);
        ScissorRect area = new(0, 0, 0, 2);
        ScissorRect viewport = scaling == CameraScaling.HdLetterbox ? new ScissorRect(0, 1, 0, 0) : area;

        CameraView2D view = camera.ComputeView(1, 2, new Rect2D(0f, 0f, 1f / 3f, 1f));

        Assert.Equal(new CameraView2D { Area = area, Viewport = viewport }, view);
    }

    [Fact]
    public void HdLetterbox_RectangleRoundsToNothing_ShowsNothing()
    {
        // A 1 x 1 target with a 100 x 1 reference: 1 / 100 = 0.01 pixels per unit, so the rectangle is 1 column by
        // round(0.01) = 0 rows, at (0, floor(1 / 2) = 0).
        Camera2D camera = HdCamera(CameraScaling.HdLetterbox, 1f);
        camera.ReferenceSize = new Vector2(100f, 1f);

        CameraView2D view = camera.ComputeView(1, 1, default);

        Assert.Equal(new CameraView2D { Area = new ScissorRect(0, 0, 1, 1), Viewport = new ScissorRect(0, 0, 1, 0) }, view);
    }

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void Validation_Throws(string name)
    {
        InvalidCase row = _invalid[name];

        Exception exception = Assert.ThrowsAny<ArgumentException>(
            () => row.Camera.ComputeView(row.TargetWidth, row.TargetHeight, row.Viewport));

        Assert.Equal(row.ExceptionType, exception.GetType());
        Assert.Equal(row.ParamName, ((ArgumentException)exception).ParamName);
        Assert.Contains(row.Field, exception.Message, StringComparison.Ordinal);
        Assert.Contains(row.Rule, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EdgeCases))]
    public void Validation_Edges_Pass(string name)
    {
        EdgeCase row = _edges[name];

        CameraView2D view = row.Camera.ComputeView(row.TargetWidth, row.TargetHeight, row.Viewport);

        Assert.Equal(row.ExpectedArea, view.Area);

        // Extreme values may overflow a field to infinity, but never to NaN.
        float[] fields =
        [
            .. Entries(view.WorldToClip), .. Entries(view.WorldToPixels), .. Entries(view.PixelsToWorld),
            view.VisibleBounds.X, view.VisibleBounds.Y, view.VisibleBounds.Width, view.VisibleBounds.Height,
            view.UpscaleFactor, view.SubpixelOffset.X, view.SubpixelOffset.Y,
        ];
        Assert.False(Array.Exists(fields, float.IsNaN), $"a field is NaN: {view}");
    }

    [Fact]
    public void Validation_SmallestZoom_PassesWithThatScale()
    {
        Camera2D camera = Camera2D.Default;
        camera.Zoom = float.Epsilon;

        CameraView2D view = camera.ComputeView(4, 4, default);

        Assert.Equal(float.Epsilon, view.WorldToPixels.M11);
        Assert.Equal(float.Epsilon, view.WorldToPixels.M22);
    }

    [Theory]
    [InlineData(CameraScaling.Screen)]
    [InlineData(CameraScaling.HdExpand)]
    public void Limits_NotAppliedOrCheckedYet(CameraScaling scaling)
    {
        // Limits arrive with issue #755: until then a camera far outside its limits, or with NaN limits, gives the same
        // view as one without limits.
        Camera2D camera = HdCamera(scaling, 1f);
        CameraView2D expected = camera.ComputeView(1280, 720, default);

        camera.Limits = new Rect2D(5000f, 5000f, 10f, 10f);
        CameraView2D outside = camera.ComputeView(1280, 720, default);
        camera.Limits = new Rect2D(float.NaN, float.NaN, float.NaN, float.NaN);
        CameraView2D notANumber = camera.ComputeView(1280, 720, default);

        Assert.Equal(expected, outside);
        Assert.Equal(expected, notANumber);
    }

    [Fact]
    public void PixelPerfect_NotSupportedYet()
    {
        // A camera that is valid for the pixel-perfect rules: a whole virtual resolution and positive pixels per unit.
        Camera2D camera = Camera2D.Default;
        camera.Scaling = CameraScaling.PixelPerfect;
        camera.ReferenceSize = new Vector2(320f, 180f);
        camera.PixelsPerUnit = 16f;

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => camera.ComputeView(1280, 720, default));

        Assert.Contains("PixelPerfect", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ComputeView_DoesNotAllocate()
    {
        Camera2D screen = Camera2D.Default;
        screen.Position = new Vector2(3f, 4f);
        screen.Zoom = 2f;
        Camera2D[] cameras =
        [
            screen,
            HdCamera(CameraScaling.HdLetterbox, 1.5f),
            HdCamera(CameraScaling.HdCrop, 0.5f),
            HdCamera(CameraScaling.HdExpand, 2f),
        ];
        Rect2D[] viewports = [default, new(0.25f, 0.1f, 0.5f, 0.8f), new(0f, 0f, 1f / 3f, 1f)];
        float checksum = Exercise(cameras, viewports);

        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 100; i++)
        {
            checksum += Exercise(cameras, viewports);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(float.IsFinite(checksum));
    }

    private static float Exercise(Camera2D[] cameras, Rect2D[] viewports)
    {
        // Every mode on a whole target, a sub-area and (on a 1-pixel target) an area with no column, so the
        // shows-nothing path is measured too.
        float sum = 0f;
        foreach (Camera2D camera in cameras)
        {
            foreach (Rect2D viewport in viewports)
            {
                CameraView2D view = camera.ComputeView(1280, 720, viewport);
                CameraView2D tiny = camera.ComputeView(1, 1, viewport);
                sum += view.WorldToClip.M31 + view.PixelsToWorld.M32 + view.VisibleBounds.Width + view.Viewport.Height + tiny.Area.Width;
            }
        }

        return sum;
    }

    private static void AssertHd(
        CameraScaling scaling, int targetWidth, int targetHeight, float zoom, ScissorRect expectedViewport, double scale, Vector2 visibleSize)
    {
        Camera2D camera = HdCamera(scaling, zoom);

        CameraView2D view = camera.ComputeView(targetWidth, targetHeight, default);

        Assert.Equal(new ScissorRect(0, 0, targetWidth, targetHeight), view.Area);
        Assert.Equal(expectedViewport, view.Viewport);

        // The camera's position is the viewport's centre, and one world unit is `scale` pixels along each axis.
        Vector2 centre = new(
            expectedViewport.X + (expectedViewport.Width / 2f), expectedViewport.Y + (expectedViewport.Height / 2f));
        AssertNear(centre, Vector2.Transform(_hdPosition, view.WorldToPixels));
        AssertNear(centre + new Vector2((float)scale, 0f), Vector2.Transform(_hdPosition + Vector2.UnitX, view.WorldToPixels));
        AssertNear(centre + new Vector2(0f, (float)scale), Vector2.Transform(_hdPosition + Vector2.UnitY, view.WorldToPixels));
        AssertNear(_hdPosition, Vector2.Transform(centre, view.PixelsToWorld));

        // The visible world is the viewport's size in world units, centred on the position.
        AssertNear(new Rect2D(100f - (visibleSize.X / 2f), 50f - (visibleSize.Y / 2f), visibleSize.X, visibleSize.Y), view.VisibleBounds);
        AssertNear(new Vector2(-1f, 1f), Vector2.Transform(new Vector2(view.VisibleBounds.X, view.VisibleBounds.Y), view.WorldToClip));
        AssertNear(new Vector2(1f, -1f), Vector2.Transform(new Vector2(view.VisibleBounds.MaxX, view.VisibleBounds.MaxY), view.WorldToClip));
        AssertNoPixelPerfectFields(view);
    }

    private static Camera2D HdCamera(CameraScaling scaling, float zoom)
    {
        Camera2D camera = Camera2D.Default;
        camera.Scaling = scaling;
        camera.Zoom = zoom;
        camera.ReferenceSize = _hdReference;
        if (scaling != CameraScaling.Screen)
        {
            camera.Position = _hdPosition;
        }

        return camera;
    }

    private static float[] Entries(Matrix3x2 matrix) =>
        [matrix.M11, matrix.M12, matrix.M21, matrix.M22, matrix.M31, matrix.M32];

    private static void AssertNoPixelPerfectFields(in CameraView2D view)
    {
        Assert.Equal(0, view.VirtualWidth);
        Assert.Equal(0, view.VirtualHeight);
        Assert.Equal(0f, view.UpscaleFactor);
        Assert.Equal(Vector2.Zero, view.SubpixelOffset);
    }

    private static void AssertNear(Vector2 expected, Vector2 actual)
    {
        Assert.True(
            Near(expected.X, actual.X) && Near(expected.Y, actual.Y), $"expected {expected}, got {actual}");
    }

    private static void AssertNear(Rect2D expected, Rect2D actual)
    {
        bool near = Near(expected.X, actual.X);
        near &= Near(expected.Y, actual.Y);
        near &= Near(expected.Width, actual.Width);
        near &= Near(expected.Height, actual.Height);
        Assert.True(near, $"expected {expected}, got {actual}");
    }

    private static bool Near(float expected, float actual) =>
        MathF.Abs(expected - actual) <= AbsoluteTolerance + (RelativeTolerance * MathF.Abs(expected));

    private static Dictionary<string, InvalidCase> BuildInvalid()
    {
        Dictionary<string, InvalidCase> rows = [];
        Camera2D screen = Camera2D.Default;
        Camera2D hd = HdCamera(CameraScaling.HdCrop, 1f);

        void Target(int width, int height, string param)
        {
            rows.Add(
                $"{param} {width}x{height}",
                new(screen, width, height, default, typeof(ArgumentOutOfRangeException), param, param, "at least 1"));
        }

        Target(0, 600, "targetWidth");
        Target(-1, 600, "targetWidth");
        Target(int.MinValue, 600, "targetWidth");
        Target(800, 0, "targetHeight");
        Target(800, -1, "targetHeight");
        Target(800, int.MinValue, "targetHeight");

        // Each viewport field outside 0..1, one at a time, from an otherwise empty (whole-target) viewport. The
        // smallest steps past each end are included: -float.Epsilon and the float just above 1.
        float[] badUnits = [float.NaN, float.PositiveInfinity, float.NegativeInfinity, -float.Epsilon, -0.5f, MathF.BitIncrement(1f), 2f];
        foreach (string field in (string[])["X", "Y", "Width", "Height"])
        {
            foreach (float value in badUnits)
            {
                Rect2D viewport = field switch
                {
                    "X" => new Rect2D(value, 0f, 0f, 0f),
                    "Y" => new Rect2D(0f, value, 0f, 0f),
                    "Width" => new Rect2D(0f, 0f, value, 0f),
                    _ => new Rect2D(0f, 0f, 0f, value),
                };
                rows.Add(
                    $"viewport {field} {value:R}",
                    new(screen, 800, 600, viewport, typeof(ArgumentException), "normalizedViewport", $"normalizedViewport.{field}", "from 0 to 1"));
            }
        }

        // The right and bottom edges one float past 1, with every field in range: 0.5 + (0.5 + 2^-23) = 1 + 2^-23. (A
        // single step above 0.5, 2^-24, is a tie that rounds back to 1.)
        float justOverHalf = MathF.BitIncrement(MathF.BitIncrement(0.5f));
        rows.Add(
            "viewport right edge past 1",
            new(screen, 800, 600, new Rect2D(0.5f, 0f, justOverHalf, 1f), typeof(ArgumentException), "normalizedViewport", "normalizedViewport.X + Width", "at most 1"));
        rows.Add(
            "viewport bottom edge past 1",
            new(screen, 800, 600, new Rect2D(0f, 0.5f, 1f, justOverHalf), typeof(ArgumentException), "normalizedViewport", "normalizedViewport.Y + Height", "at most 1"));

        foreach (int value in (int[])[-1, 5, int.MaxValue])
        {
            Camera2D camera = screen;
            camera.Scaling = (CameraScaling)value;
            rows.Add($"Scaling {value}", new(camera, 800, 600, default, typeof(ArgumentException), "Scaling", "Camera2D.Scaling", "not a defined"));
        }

        foreach ((string label, Camera2D baseCamera) in ((string, Camera2D)[])[("Screen", screen), ("HdCrop", hd)])
        {
            foreach (float value in _nonFinite)
            {
                Camera2D camera = baseCamera;
                camera.Position = new Vector2(value, 0f);
                Add($"{label} Position.X {value:R}", camera, "Position", "finite");
                camera.Position = new Vector2(0f, value);
                Add($"{label} Position.Y {value:R}", camera, "Position", "finite");
                camera = baseCamera;
                camera.Rotation = value;
                Add($"{label} Rotation {value:R}", camera, "Rotation", "finite");
            }

            foreach (float value in (float[])[float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, -0f, -float.Epsilon, -1f])
            {
                Camera2D camera = baseCamera;
                camera.Zoom = value;
                Add($"{label} Zoom {value:R}", camera, "Zoom", "finite and greater than 0");
            }
        }

        foreach (float value in (float[])[float.Epsilon, -float.Epsilon, 1f])
        {
            Camera2D camera = screen;
            camera.Rotation = value;
            Add($"Screen Rotation {value:R}", camera, "Rotation", "0 in Screen");
        }

        foreach (CameraScaling scaling in _hdModes)
        {
            foreach (float value in (float[])[float.NaN, float.PositiveInfinity, float.NegativeInfinity, 0f, -0f, -float.Epsilon, -1f])
            {
                Camera2D camera = HdCamera(scaling, 1f);
                camera.ReferenceSize = new Vector2(value, 180f);
                Add($"{scaling} ReferenceSize.X {value:R}", camera, "ReferenceSize", "finite and greater than 0");
                camera.ReferenceSize = new Vector2(320f, value);
                Add($"{scaling} ReferenceSize.Y {value:R}", camera, "ReferenceSize", "finite and greater than 0");
            }
        }

        return rows;

        void Add(string name, Camera2D camera, string field, string rule) =>
            rows.Add(name, new(camera, 800, 600, default, typeof(ArgumentException), field, $"Camera2D.{field}", rule));
    }

    private static Dictionary<string, EdgeCase> BuildEdges()
    {
        Dictionary<string, EdgeCase> rows = [];
        Camera2D screen = Camera2D.Default;
        ScissorRect whole = new(0, 0, 800, 600);

        foreach (CameraScaling scaling in (CameraScaling[])[CameraScaling.Screen, .. _hdModes])
        {
            Camera2D camera = HdCamera(scaling, 1f);
            rows.Add($"{scaling} 1x1 target", new(camera, 1, 1, default, new ScissorRect(0, 0, 1, 1)));
            camera.Zoom = float.Epsilon;
            rows.Add($"{scaling} smallest Zoom", new(camera, 800, 600, default, whole));
            camera.Zoom = float.MaxValue;
            rows.Add($"{scaling} largest Zoom", new(camera, 800, 600, default, whole));
            camera = HdCamera(scaling, 1f);
            camera.Position = new Vector2(-float.MaxValue, float.MaxValue);
            rows.Add($"{scaling} largest Position", new(camera, 800, 600, default, whole));
            camera = HdCamera(scaling, 1f);
            camera.PixelsPerUnit = float.NaN;
            camera.SubpixelSmoothing = true;
            rows.Add($"{scaling} unused PixelPerfect fields", new(camera, 800, 600, default, whole));
        }

        foreach (CameraScaling scaling in _hdModes)
        {
            Camera2D camera = HdCamera(scaling, 1f);
            camera.ReferenceSize = new Vector2(float.Epsilon, float.Epsilon);
            rows.Add($"{scaling} smallest ReferenceSize", new(camera, 800, 600, default, whole));
            camera.ReferenceSize = new Vector2(float.MaxValue, float.MaxValue);
            rows.Add($"{scaling} largest ReferenceSize", new(camera, 800, 600, default, whole));
            camera = HdCamera(scaling, 1f);
            camera.Rotation = -1000f;
            rows.Add($"{scaling} large Rotation", new(camera, 800, 600, default, whole));

            // The position's two terms in a translation overflow float with opposite signs: in x at the first
            // rotation, in y at the second.
            camera.Position = new Vector2(-float.MaxValue, float.MaxValue);
            foreach (float rotation in (float[])[0.75f, -0.75f])
            {
                camera.Rotation = rotation;
                rows.Add($"{scaling} largest Position, Rotation {rotation:R}", new(camera, 800, 600, default, whole));
            }
        }

        Camera2D negativeZeroRotation = screen;
        negativeZeroRotation.Rotation = -0f;
        rows.Add("Screen Rotation -0", new(negativeZeroRotation, 800, 600, default, whole));
        Camera2D unusedReference = screen;
        unusedReference.ReferenceSize = new Vector2(float.NaN, -1f);
        rows.Add("Screen unused ReferenceSize", new(unusedReference, 800, 600, default, whole));

        rows.Add("viewport whole", new(screen, 800, 600, new Rect2D(0f, 0f, 1f, 1f), whole));
        rows.Add("viewport right half", new(screen, 800, 600, new Rect2D(0.5f, 0f, 0.5f, 1f), new ScissorRect(400, 0, 400, 600)));
        rows.Add("viewport bottom half", new(screen, 800, 600, new Rect2D(0f, 0.5f, 1f, 0.5f), new ScissorRect(0, 300, 800, 300)));
        rows.Add("viewport thirds sum to 1", new(screen, 800, 600, new Rect2D(1f / 3f, 1f / 3f, 2f / 3f, 2f / 3f), new ScissorRect(267, 200, 533, 400)));
        rows.Add("viewport zero size at 1", new(screen, 800, 600, new Rect2D(1f, 1f, 0f, 0f), whole));
        rows.Add("largest target", new(screen, int.MaxValue, int.MaxValue, default, new ScissorRect(0, 0, int.MaxValue, int.MaxValue)));
        return rows;
    }

    private sealed record InvalidCase(
        Camera2D Camera, int TargetWidth, int TargetHeight, Rect2D Viewport, Type ExceptionType, string ParamName, string Field, string Rule);

    private sealed record EdgeCase(Camera2D Camera, int TargetWidth, int TargetHeight, Rect2D Viewport, ScissorRect ExpectedArea);
}
