using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal;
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

    // Each bound of the pixel-perfect rules, the value just past it and the non-finite values.
    public static TheoryData<string, float, bool> PixelPerfectBounds
    {
        get
        {
            TheoryData<string, float, bool> rows = [];
            foreach (string name in (string[])["ReferenceSize.X", "ReferenceSize.Y"])
            {
                AddAll(name, true, [1f, 2f, 8191f, 8192f]);
                AddAll(name, false, [0f, -1f, 0.5f, 1.5f, 8191.5f, 8192.001f, 8193f, .. _nonFinite]);
            }

            AddAll("PixelsPerUnit", true, [float.Epsilon, 0.5f, float.MaxValue]);
            AddAll("PixelsPerUnit", false, [0f, -0f, -float.Epsilon, -1f, .. _nonFinite]);
            AddAll("Rotation", true, [0f, -0f]);
            AddAll("Rotation", false, [float.Epsilon, -float.Epsilon, 1f]);
            return rows;

            void AddAll(string name, bool valid, ReadOnlySpan<float> values)
            {
                foreach (float value in values)
                {
                    rows.Add(name, value, valid);
                }
            }
        }
    }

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
    [InlineData(CameraScaling.PixelPerfect)]
    public void ComputeView_AreaWithNoPixel_ShowsNothing(CameraScaling scaling)
    {
        // The left third of a 1 x 2 target: round(1/3 * 1) = 0, so the area has no column. HdLetterbox's and
        // PixelPerfect's rectangle is 0 x 0 there, centred at (0 + 0 / 2, 0 + 2 / 2) = (0, 1); the other modes draw the
        // area itself.
        Camera2D camera = HdCamera(scaling, 1f);
        ScissorRect area = new(0, 0, 0, 2);
        ScissorRect viewport = scaling is CameraScaling.HdLetterbox or CameraScaling.PixelPerfect ? new ScissorRect(0, 1, 0, 0) : area;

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
    [MemberData(nameof(PixelPerfectBounds))]
    public void PixelPerfect_Validation(string field, float value, bool valid)
    {
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        switch (field)
        {
            case "ReferenceSize.X":
                camera.ReferenceSize.X = value;
                break;
            case "ReferenceSize.Y":
                camera.ReferenceSize.Y = value;
                break;
            case "PixelsPerUnit":
                camera.PixelsPerUnit = value;
                break;
            default:
                camera.Rotation = value;
                break;
        }

        if (valid)
        {
            CameraView2D view = camera.ComputeView(800, 600, default);

            Assert.Equal(camera.ReferenceSize, new Vector2(view.VirtualWidth, view.VirtualHeight));
            return;
        }

        ArgumentException exception = Assert.Throws<ArgumentException>(() => camera.ComputeView(800, 600, default));

        string parameter = field.Split('.')[0];
        string rule = parameter switch
        {
            "ReferenceSize" => "whole numbers from 1 to 8,192",
            "PixelsPerUnit" => "finite and greater than 0",
            _ => "0 in PixelPerfect",
        };
        Assert.Equal(parameter, exception.ParamName);
        Assert.Contains($"Camera2D.{parameter} is ", exception.Message, StringComparison.Ordinal);
        Assert.Contains(rule, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    // 1920 / 320 = 1080 / 180 = 6 exactly: no bars.
    [InlineData(1920, 1080, 0f, 1f, 6, 0, 0)]
    // 1366 / 320 = 4.27 and 768 / 180 = 4.27: 1280 x 720, bars of (1366 - 1280) / 2 = 43 and (768 - 720) / 2 = 24.
    [InlineData(1366, 768, 0f, 1f, 4, 43, 24)]
    [InlineData(1366, 768, 0f, 0.5f, 4, 43, 24)]
    // The same window at 200 %, twice the pixels: 2732 / 320 = 8.54 and 1536 / 180 = 8.53, so twice the scale.
    [InlineData(2732, 1536, 0f, 1f, 8, 86, 48)]
    // Odd leftovers, 87 and 49 pixels: the left and top bars round down to 43 and 24.
    [InlineData(1367, 769, 0f, 1f, 4, 43, 24)]
    // The smaller of the two decides: min(6, 2) with 1280 x 40 left over, then min(2, 6) with 60 x 720.
    [InlineData(1920, 400, 0f, 1f, 2, 640, 20)]
    [InlineData(700, 1080, 0f, 1f, 2, 30, 360)]
    // Exactly the virtual resolution, and one pixel short of twice it.
    [InlineData(320, 180, 0f, 1f, 1, 0, 0)]
    [InlineData(639, 359, 0f, 1f, 1, 159, 89)]
    // The right half of 1280 x 720: min(640 / 320, 720 / 180) = 2, centred in the area that starts at column 640.
    [InlineData(1280, 720, 0.5f, 2f, 2, 640, 180)]
    public void PixelPerfect_IntegerScale_HandWorked(int targetWidth, int targetHeight, float left, float zoom, int n, int vx, int vy)
    {
        // 16 * zoom virtual pixels per unit, each n target pixels wide; the position (100, 50) is on the pixel grid.
        CameraView2D view = HdCamera(CameraScaling.PixelPerfect, zoom)
            .ComputeView(targetWidth, targetHeight, new Rect2D(left, 0f, 1f - left, 1f));

        int areaX = (int)(targetWidth * left);
        Assert.Equal(new ScissorRect(areaX, 0, targetWidth - areaX, targetHeight), view.Area);
        AssertCentred(view, new ScissorRect(vx, vy, 320 * n, 180 * n), 16.0 * zoom * n, _hdReference / (16f * zoom));
        Assert.Equal((float)n, view.UpscaleFactor);
        Assert.Equal((320, 180), (view.VirtualWidth, view.VirtualHeight));
        Assert.Equal(Vector2.Zero, view.SubpixelOffset);
    }

    [Theory]
    // 200 / 320 = 0.625 and 100 / 180 = 0.556: 320 * 0.556 = 177.8 -> 178 columns, (200 - 178) / 2 = 11 to the left.
    [InlineData(200, 100, 100.0 / 180.0, 11, 0, 178, 100)]
    // 100 / 320 = 0.3125: 180 * 0.3125 = 56.25 -> 56 rows, (200 - 56) / 2 = 72 above.
    [InlineData(100, 200, 0.3125, 0, 72, 100, 56)]
    // One column short of factor 1: 180 * 319 / 320 = 179.4 -> 179 rows, (1000 - 179) / 2 = 410.5 -> 410 above.
    [InlineData(319, 1000, 319.0 / 320.0, 0, 410, 319, 179)]
    public void PixelPerfect_FractionBelowOne(int targetWidth, int targetHeight, double factor, int vx, int vy, int vw, int vh)
    {
        CameraView2D view = HdCamera(CameraScaling.PixelPerfect, 1f).ComputeView(targetWidth, targetHeight, default);

        ScissorRect viewport = new(vx, vy, vw, vh);
        Assert.Equal(viewport, view.Viewport);
        Assert.Equal((float)factor, view.UpscaleFactor);
        Assert.Equal((320, 180), (view.VirtualWidth, view.VirtualHeight));

        // The whole virtual target, 320 / 16 = 20 by 180 / 16 = 11.25 units around (100, 50), fills the rounded rectangle.
        AssertNear(new Rect2D(90f, 44.375f, 20f, 11.25f), view.VisibleBounds);
        AssertCorners(view, viewport, new Vector2(90f, 44.375f), new Vector2(110f, 55.625f));
    }

    [Fact]
    public void PixelPerfect_RectangleRoundsToNothing_ShowsNothing()
    {
        // As HdLetterbox: 1 / 100 = 0.01, so 1 column by round(0.01) = 0 rows.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.ReferenceSize = new Vector2(100f, 1f);

        CameraView2D view = camera.ComputeView(1, 1, default);

        Assert.Equal(new CameraView2D { Area = new ScissorRect(0, 0, 1, 1), Viewport = new ScissorRect(0, 0, 1, 0) }, view);
    }

    [Theory]
    // 4 virtual pixels per unit, so a pixel is 0.25 units. On the grid:
    [InlineData(3.25f, 3.25f, 0f)]
    [InlineData(-3.25f, -3.25f, 0f)]
    // Halves go away from zero: 0.5 -> 1 leaves -0.5, and 2.5 -> 3 (to even would give 2).
    [InlineData(0.125f, 0.25f, -0.5f)]
    [InlineData(-0.125f, -0.25f, 0.5f)]
    [InlineData(0.625f, 0.75f, -0.5f)]
    [InlineData(-0.625f, -0.75f, 0.5f)]
    // The floats either side of 0.125 are 2^-27 below it and 2^-26 above: 0.5 - 2^-25 -> 0 and 0.5 + 2^-24 -> 1.
    [InlineData(0.12499999f, 0f, 0.49999997f)]
    [InlineData(-0.12499999f, 0f, -0.49999997f)]
    [InlineData(0.12500001f, 0.25f, -0.49999994f)]
    [InlineData(-0.12500001f, -0.25f, 0.49999994f)]
    public void Snapping_Rounding(float position, float snapped, float remainder)
    {
        Assert.Equal(snapped, CameraMath.SnapToPixel(position, 4.0, out double dropped));
        Assert.Equal(remainder, dropped);

        // The same through a view, y mirroring x. The window is 320 / 4 = 80 by 45 units, 80.5 by 45.5 with the margin.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 2f);
        camera.PixelsPerUnit = 2f;
        camera.Position = new Vector2(position, -position);
        CameraView2D sharp = camera.ComputeView(640, 360, default);
        camera.SubpixelSmoothing = true;
        CameraView2D smooth = camera.ComputeView(640, 360, default);

        Vector2 centre = new(320f, 180f);
        Assert.Equal(Vector2.Zero, sharp.SubpixelOffset);
        Assert.Equal(new Rect2D(snapped - 40f, -snapped - 22.5f, 80f, 45f), sharp.VisibleBounds);
        AssertNear(centre, Vector2.Transform(new Vector2(snapped, -snapped), sharp.WorldToPixels));
        AssertNear(Vector2.Zero, Vector2.Transform(new Vector2(snapped, -snapped), sharp.WorldToClip));

        // With smoothing the target is still drawn on the grid, and what is seen follows the position itself.
        Assert.Equal(new Vector2(remainder, -remainder), smooth.SubpixelOffset);
        Assert.Equal(new Rect2D(snapped - 40.25f, -snapped - 22.75f, 80.5f, 45.5f), smooth.VisibleBounds);
        AssertNear(centre, Vector2.Transform(camera.Position, smooth.WorldToPixels));
        AssertNear(Vector2.Zero, Vector2.Transform(new Vector2(snapped, -snapped), smooth.WorldToClip));
    }

    [Fact]
    public void Snapping_FarFromTheOrigin_KeepsTheFraction()
    {
        // 1,000,000.0625 * 100 = 100,000,006.25: the remainder is 0.25. Floats are 8 apart there, so a product in float
        // would have none.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.PixelsPerUnit = 100f;
        camera.Position = new Vector2(1_000_000.0625f, -1_000_000.0625f);
        camera.SubpixelSmoothing = true;

        Assert.Equal(new Vector2(0.25f, -0.25f), camera.ComputeView(640, 360, default).SubpixelOffset);
    }

    [Fact]
    public void Smoothing_VirtualSizePlusTwo()
    {
        // At 16 pixels per unit (1.015625, -2.015625) is pixel (16.25, -32.25): snapped to (16, -32), which is (1, -2) in
        // units, with (0.25, -0.25) left. 640 x 360 is twice the reference size, so a unit is 32 target pixels.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.Position = new Vector2(1.015625f, -2.015625f);
        CameraView2D sharp = camera.ComputeView(640, 360, default);
        camera.SubpixelSmoothing = true;

        CameraView2D view = camera.ComputeView(640, 360, default);

        // One virtual pixel more on each side; the drawn rectangle and its scale stay.
        Assert.Equal((320, 180), (sharp.VirtualWidth, sharp.VirtualHeight));
        Assert.Equal((322, 182), (view.VirtualWidth, view.VirtualHeight));
        Assert.Equal(new ScissorRect(0, 0, 640, 360), view.Viewport);
        Assert.Equal((2f, sharp.Viewport), (view.UpscaleFactor, view.Viewport));
        Assert.Equal(new Vector2(0.25f, -0.25f), view.SubpixelOffset);

        // The virtual target covers 322 / 16 = 20.125 by 182 / 16 = 11.375 units around the snapped (1, -2).
        AssertNear(new Rect2D(-9.0625f, -7.6875f, 20.125f, 11.375f), view.VisibleBounds);
        AssertNear(new Vector2(-1f, 1f), Vector2.Transform(new Vector2(-9.0625f, -7.6875f), view.WorldToClip));
        AssertNear(new Vector2(1f, -1f), Vector2.Transform(new Vector2(11.0625f, 3.6875f), view.WorldToClip));

        // What is seen is 20 by 11.25 units around the position itself. The snapped point shows a quarter of a virtual
        // pixel, half a target pixel, to its left and below it.
        AssertCorners(view, view.Viewport, new Vector2(-8.984375f, -7.640625f), new Vector2(11.015625f, 3.609375f), clip: false);
        AssertNear(new Vector2(319.5f, 180.5f), Vector2.Transform(new Vector2(1f, -2f), view.WorldToPixels));
        AssertNear(new Vector2(320f, 180f), Vector2.Transform(new Vector2(1f, -2f), sharp.WorldToPixels));
    }

    [Theory]
    // The view covers `before` to the left of and above the position and `after` to the right and below. Screen: 1280 x
    // 720 pixels at 4 per unit, all of it right of and below the top-left corner.
    [InlineData(CameraScaling.Screen, 1280, 720, 4f, 0.0, 0f, 0f, 320f, 180f)]
    // The letterboxed 320 x 180 units, not the area with its bars.
    [InlineData(CameraScaling.HdLetterbox, 1024, 768, 1f, 0.0, 160f, 90f, 160f, 90f)]
    // The cut 240 x 180 units, and the expanded 320 x 240 at twice the zoom.
    [InlineData(CameraScaling.HdCrop, 1024, 768, 1f, 0.0, 120f, 90f, 120f, 90f)]
    [InlineData(CameraScaling.HdExpand, 1024, 768, 2f, 0.0, 80f, 60f, 80f, 60f)]
    // Turned views: the bounds are 180 x 320 at 90 degrees and 367.128 x 315.885 at 30, as in the rotation cases.
    [InlineData(CameraScaling.HdExpand, 1280, 720, 1f, 90.0, 90f, 160f, 90f, 160f)]
    [InlineData(CameraScaling.HdExpand, 1280, 720, 1f, 30.0, 183.564f, 157.942f, 183.564f, 157.942f)]
    // 32 virtual pixels per unit: 10 x 5.625 units. Every stop below is on the pixel grid.
    [InlineData(CameraScaling.PixelPerfect, 1280, 720, 2f, 0.0, 5f, 2.8125f, 5f, 2.8125f)]
    public void Limits_PushInside(
        CameraScaling scaling, int targetWidth, int targetHeight, float zoom, double degrees, float beforeX, float beforeY, float afterX, float afterY)
    {
        // The limits run from (-100, -50) to (900, 450). One side at a time, then inside, where nothing moves.
        (Vector2 Position, Vector2 Expected)[] rows =
        [
            (new Vector2(-5000f, 200f), new Vector2(-100f + beforeX, 200f)),
            (new Vector2(5000f, 200f), new Vector2(900f - afterX, 200f)),
            (new Vector2(250f, -5000f), new Vector2(250f, -50f + beforeY)),
            (new Vector2(250f, 5000f), new Vector2(250f, 450f - afterY)),
            (new Vector2(250f, 200f), new Vector2(250f, 200f)),
        ];
        Vector2 origin = scaling == CameraScaling.Screen ? Vector2.Zero : new Vector2(targetWidth / 2f, targetHeight / 2f);
        Camera2D camera = HdCamera(scaling, zoom);
        camera.Rotation = (float)(degrees * Math.PI / 180.0);
        camera.Limits = new Rect2D(-100f, -50f, 1000f, 500f);
        foreach ((Vector2 position, Vector2 expected) in rows)
        {
            camera.Position = position;

            CameraView2D view = camera.ComputeView(targetWidth, targetHeight, default);

            Rect2D bounds = new(expected.X - beforeX, expected.Y - beforeY, beforeX + afterX, beforeY + afterY);
            AssertNear(bounds, view.VisibleBounds);
            AssertNear(origin, Vector2.Transform(expected, view.WorldToPixels));
            AssertNear(expected, Vector2.Transform(origin, view.PixelsToWorld));
            AssertNear(Vector2.Zero, Vector2.Transform(new Vector2(bounds.X + (bounds.Width / 2f), bounds.Y + (bounds.Height / 2f)), view.WorldToClip));
        }
    }

    [Fact]
    public void Limits_Smoothing_HoldTheShownWindow()
    {
        // 16 virtual pixels per unit: the shown window is 20 x 11.25 units and stops at the limits' corner with smoothing
        // on or off. The virtual target's extra pixel, 1 / 16 of a unit, lies past it.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.Position = new Vector2(-5000f, -5000f);
        camera.Limits = new Rect2D(-100f, -50f, 1000f, 500f);
        CameraView2D sharp = camera.ComputeView(640, 360, default);
        camera.SubpixelSmoothing = true;

        CameraView2D smooth = camera.ComputeView(640, 360, default);

        AssertNear(new Rect2D(-100f, -50f, 20f, 11.25f), sharp.VisibleBounds);
        AssertNear(new Vector2(-100f, -50f), Vector2.Transform(Vector2.Zero, sharp.PixelsToWorld));
        AssertNear(new Vector2(-100f, -50f), Vector2.Transform(Vector2.Zero, smooth.PixelsToWorld));
        AssertNear(new Rect2D(-100.0625f, -50.0625f, 20.125f, 11.375f), smooth.VisibleBounds);
        Assert.Equal(Vector2.Zero, smooth.SubpixelOffset);
    }

    [Fact]
    public void Limits_HugeSize_StillHoldTheNearEdges()
    {
        // Limits only to the left and above: the 320 x 180 view stops at (160, 90) however large the rectangle is.
        Camera2D camera = HdCamera(CameraScaling.HdExpand, 1f);
        camera.Position = new Vector2(-5f, -5f);
        camera.Limits = new Rect2D(0f, 0f, float.MaxValue, float.MaxValue);

        AssertNear(new Rect2D(0f, 0f, 320f, 180f), camera.ComputeView(1280, 720, default).VisibleBounds);
    }

    [Theory]
    // The lower right of a 1280 x 720 target, area (640, 180, 640, 540). Screen: 640 x 540 units from the area's corner.
    [InlineData(CameraScaling.Screen, 640f, 180f, 0f, 0f)]
    // min(640 / 320, 540 / 180) = 2 pixels per unit: 640 x 360 at row 180 + (540 - 360) / 2 = 270, centred at (960, 450).
    [InlineData(CameraScaling.HdLetterbox, 960f, 450f, 160f, 90f)]
    public void Limits_SubAreaViewport(CameraScaling scaling, float originX, float originY, float beforeX, float beforeY)
    {
        Camera2D camera = HdCamera(scaling, 1f);
        camera.Position = new Vector2(-5000f, -5000f);
        camera.Limits = new Rect2D(-100f, -50f, 1000f, 1000f);

        CameraView2D view = camera.ComputeView(1280, 720, new Rect2D(0.5f, 0.25f, 0.5f, 0.75f));

        // The view stops at the limits' corner, wherever its area is in the target.
        AssertNear(new Vector2(-100f, -50f), new Vector2(view.VisibleBounds.X, view.VisibleBounds.Y));
        AssertNear(new Vector2(originX, originY), Vector2.Transform(new Vector2(-100f + beforeX, -50f + beforeY), view.WorldToPixels));
    }

    [Fact]
    public void Limits_PixelPerfect_OddSizeWithBars()
    {
        // The lower right quarter of 200 x 120, area (100, 60, 100, 60), for 15 x 9 virtual pixels: n 6, 90 x 54 at (105,
        // 63). At 2 pixels per unit the window is 7.5 x 4.5 units, so the limits stop the position at (10 + 3.75, 20 + 2.25)
        // = (13.75, 22.25), pixel (27.5, 44.5), which snaps to (28, 45) = (14, 22.5) and leaves (-0.5, -0.5).
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.ReferenceSize = new Vector2(15f, 9f);
        camera.PixelsPerUnit = 2f;
        camera.Position = new Vector2(-50f, -50f);
        camera.Limits = new Rect2D(10f, 20f, 100f, 100f);
        Rect2D quarter = new(0.5f, 0.5f, 0.5f, 0.5f);
        CameraView2D sharp = camera.ComputeView(200, 120, quarter);
        camera.SubpixelSmoothing = true;

        CameraView2D smooth = camera.ComputeView(200, 120, quarter);

        // The bounds are 15 x 9 virtual pixels around (14, 22.5), and 17 x 11 with the margin.
        Assert.Equal(new ScissorRect(105, 63, 90, 54), sharp.Viewport);
        Assert.Equal(new Rect2D(10.25f, 20.25f, 7.5f, 4.5f), sharp.VisibleBounds);
        Assert.Equal(new Rect2D(9.75f, 19.75f, 8.5f, 5.5f), smooth.VisibleBounds);
        Assert.Equal(new Vector2(-0.5f, -0.5f), smooth.SubpixelOffset);
        AssertNear(new Vector2(10f, 20f), Vector2.Transform(new Vector2(105f, 63f), smooth.PixelsToWorld));
    }

    [Theory]
    // 320 units shown on limits 100 wide, from 10: centred on 60. The other axis is pushed to 20 + 90.
    [InlineData(CameraScaling.HdExpand, 10f, 20f, 100f, 1000f, 60f, 110f, -100f, 20f, 320f, 180f)]
    // The other way round: 180 units on 100 rows from 20, centred on 70.
    [InlineData(CameraScaling.HdExpand, 10f, 20f, 1000f, 100f, 500f, 70f, 340f, -20f, 320f, 180f)]
    // Exactly the view's size leaves one position.
    [InlineData(CameraScaling.HdExpand, 10f, 20f, 320f, 180f, 170f, 110f, 10f, 20f, 320f, 180f)]
    // Screen shows 1280 x 720 units from its top-left corner: 60 - 640 = -580.
    [InlineData(CameraScaling.Screen, 10f, 20f, 100f, 2000f, -580f, 20f, -580f, 20f, 1280f, 720f)]
    // 20 x 11.25 units on limits 8 wide: centred on 14; the other axis is pushed to 20 + 5.625.
    [InlineData(CameraScaling.PixelPerfect, 10f, 20f, 8f, 100f, 14f, 25.625f, 4f, 20f, 20f, 11.25f)]
    public void Limits_LargerAxisCentred(
        CameraScaling scaling, float x, float y, float width, float height, float expectedX, float expectedY, float boundsX, float boundsY, float boundsWidth, float boundsHeight)
    {
        Camera2D camera = HdCamera(scaling, 1f);
        camera.Position = new Vector2(500f, 0f);
        camera.Limits = new Rect2D(x, y, width, height);

        CameraView2D view = camera.ComputeView(1280, 720, default);

        Vector2 origin = scaling == CameraScaling.Screen ? Vector2.Zero : new Vector2(640f, 360f);
        AssertNear(origin, Vector2.Transform(new Vector2(expectedX, expectedY), view.WorldToPixels));
        AssertNear(new Rect2D(boundsX, boundsY, boundsWidth, boundsHeight), view.VisibleBounds);
    }

    [Fact]
    public void Limits_BeforeSnapping()
    {
        // 4 virtual pixels per unit: the window is 80 x 45 units, so the limits stop the position at (0.1875 + 40, 0.0625 +
        // 22.5) = (40.1875, 22.5625), pixel (160.75, 90.25). Snapping then gives (161, 90), which is (40.25, 22.5): the view
        // starts at (0.25, 0), a quarter of a pixel past the upper limit. Snapping first would leave it on the limits.
        Camera2D camera = HdCamera(CameraScaling.PixelPerfect, 1f);
        camera.PixelsPerUnit = 4f;
        camera.Position = new Vector2(-50f, -50f);
        camera.Limits = new Rect2D(0.1875f, 0.0625f, 1000f, 1000f);
        CameraView2D sharp = camera.ComputeView(640, 360, default);
        camera.SubpixelSmoothing = true;

        CameraView2D smooth = camera.ComputeView(640, 360, default);

        Assert.Equal(new Rect2D(0.25f, 0f, 80f, 45f), sharp.VisibleBounds);
        Assert.Equal(new Vector2(-0.25f, 0.25f), smooth.SubpixelOffset);
        AssertNear(new Vector2(0.25f, 0f), Vector2.Transform(Vector2.Zero, sharp.PixelsToWorld));
        AssertNear(new Vector2(0.1875f, 0.0625f), Vector2.Transform(Vector2.Zero, smooth.PixelsToWorld));
    }

    [Theory]
    [InlineData(CameraScaling.Screen)]
    [InlineData(CameraScaling.HdLetterbox)]
    [InlineData(CameraScaling.HdCrop)]
    [InlineData(CameraScaling.HdExpand)]
    [InlineData(CameraScaling.PixelPerfect)]
    public void Limits_EmptyIgnored(CameraScaling scaling)
    {
        Camera2D camera = HdCamera(scaling, 1f);
        CameraView2D expected = camera.ComputeView(1280, 720, default);
        foreach ((float width, float height) in ((float, float)[])[(0f, 10f), (10f, 0f), (-10f, 10f), (10f, -10f), (0f, 0f)])
        {
            // Far from the camera, so limits that counted would move it.
            camera.Limits = new Rect2D(5000f, 5000f, width, height);

            Assert.Equal(expected, camera.ComputeView(1280, 720, default));
        }
    }

    [Fact]
    public void Validation_MessagesUseTheInvariantCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = "@";
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NaNSymbol = "?";
        Camera2D pixelsPerUnit = HdCamera(CameraScaling.PixelPerfect, 1f);
        pixelsPerUnit.PixelsPerUnit = -0.5f;
        Camera2D referenceSize = HdCamera(CameraScaling.PixelPerfect, 1f);
        referenceSize.ReferenceSize = new Vector2(-1.5f, 180f);
        Camera2D limits = Camera2D.Default;
        limits.Limits = new Rect2D(float.NaN, 0f, 1f, 1f);
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Contains("is -0.5:", Assert.Throws<ArgumentException>(() => pixelsPerUnit.ComputeView(8, 8, default)).Message, StringComparison.Ordinal);
            Assert.Contains("is <-1.5, 180>:", Assert.Throws<ArgumentException>(() => referenceSize.ComputeView(8, 8, default)).Message, StringComparison.Ordinal);
            Assert.Contains("is NaN:", Assert.Throws<ArgumentException>(() => limits.ComputeView(8, 8, default)).Message, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void PixelPerfectAndFollow_DoNotAllocate()
    {
        // Smoothing and limits on, off the pixel grid; the viewports add a fraction below 1 and an area with no column.
        Camera2D smooth = HdCamera(CameraScaling.PixelPerfect, 1.3f);
        smooth.SubpixelSmoothing = true;
        smooth.Limits = new Rect2D(150f, 0f, 200f, 100f);
        Camera2D centred = HdCamera(CameraScaling.PixelPerfect, 1f);
        centred.Limits = new Rect2D(150f, 0f, 1f, 1f);
        Camera2D limitedHd = HdCamera(CameraScaling.HdExpand, 1f);
        limitedHd.Limits = smooth.Limits;
        Camera2D[] cameras = [smooth, centred, limitedHd];
        Rect2D[] viewports = [default, new(0.25f, 0.1f, 0.5f, 0.8f), new(0f, 0f, 0.1f, 0.1f), new(0f, 0f, 1f / 3f, 1f)];
        CameraFollowSettings follow = new(0.25f, new Vector2(2f, 4f));
        float checksum = Exercise(cameras, viewports) + Follow(follow);

        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        for (int i = 0; i < 100; i++)
        {
            checksum += Exercise(cameras, viewports) + Follow(follow);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.True(float.IsFinite(checksum));

        // Outside the dead zone, then inside it.
        static float Follow(in CameraFollowSettings settings) =>
            settings.Follow(Vector2.Zero, new Vector2(10f, -20f), 0.016f).X + settings.Follow(Vector2.Zero, Vector2.One, 0.016f).Y;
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
        AssertCentred(view, expectedViewport, scale, visibleSize);
        AssertNoPixelPerfectFields(view);
    }

    private static void AssertCentred(in CameraView2D view, ScissorRect expectedViewport, double scale, Vector2 visibleSize)
    {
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
    }

    // The world points `min` and `max` are the viewport's top-left and bottom-right corners, both ways, and (with `clip`)
    // the corners of clip space.
    private static void AssertCorners(in CameraView2D view, ScissorRect viewport, Vector2 min, Vector2 max, bool clip = true)
    {
        Vector2 topLeft = new(viewport.X, viewport.Y);
        Vector2 bottomRight = new(viewport.X + viewport.Width, viewport.Y + viewport.Height);
        AssertNear(topLeft, Vector2.Transform(min, view.WorldToPixels));
        AssertNear(bottomRight, Vector2.Transform(max, view.WorldToPixels));
        AssertNear(min, Vector2.Transform(topLeft, view.PixelsToWorld));
        AssertNear(max, Vector2.Transform(bottomRight, view.PixelsToWorld));
        if (clip)
        {
            AssertNear(new Vector2(-1f, 1f), Vector2.Transform(min, view.WorldToClip));
            AssertNear(new Vector2(1f, -1f), Vector2.Transform(max, view.WorldToClip));
        }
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

        if (scaling == CameraScaling.PixelPerfect)
        {
            camera.PixelsPerUnit = 16f;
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
        Camera2D pixel = HdCamera(CameraScaling.PixelPerfect, 1f);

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

        foreach ((string label, Camera2D baseCamera) in ((string, Camera2D)[])[("Screen", screen), ("HdCrop", hd), ("PixelPerfect", pixel)])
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

        // Limits in every mode, each field alone: the other three are 0, so the rectangle would otherwise count as empty.
        foreach (CameraScaling scaling in Enum.GetValues<CameraScaling>())
        {
            foreach (float value in _nonFinite)
            {
                foreach ((string field, Rect2D limits) in ((string, Rect2D)[])
                    [("X", new(value, 0f, 0f, 0f)), ("Y", new(0f, value, 0f, 0f)), ("Width", new(0f, 0f, value, 0f)), ("Height", new(0f, 0f, 0f, value))])
                {
                    Camera2D camera = HdCamera(scaling, 1f);
                    camera.Limits = limits;
                    rows.Add(
                        $"{scaling} Limits.{field} {value:R}",
                        new(camera, 800, 600, default, typeof(ArgumentException), "Limits", $"Camera2D.Limits.{field} is ", "must be finite"));
                }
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

        foreach (CameraScaling scaling in Enum.GetValues<CameraScaling>())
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

            // The position far outside the largest limits, and the smallest limits that aren't empty.
            camera.Limits = new Rect2D(-float.MaxValue, -float.MaxValue, float.MaxValue, float.MaxValue);
            rows.Add($"{scaling} largest Limits", new(camera, 800, 600, default, whole));
            camera.Limits = new Rect2D(0f, 0f, float.Epsilon, float.Epsilon);
            rows.Add($"{scaling} smallest Limits", new(camera, 800, 600, default, whole));
            camera = HdCamera(scaling, 1f);
            camera.SubpixelSmoothing = true;
            camera.PixelsPerUnit = scaling == CameraScaling.PixelPerfect ? 16f : float.NaN;
            rows.Add($"{scaling} smoothing, unused PixelsPerUnit", new(camera, 800, 600, default, whole));
        }

        foreach (float extreme in (float[])[float.Epsilon, float.MaxValue])
        {
            // The virtual pixels per unit are the product, which leaves float's range at both ends.
            Camera2D camera = HdCamera(CameraScaling.PixelPerfect, extreme);
            camera.PixelsPerUnit = extreme;
            camera.Position = new Vector2(-float.MaxValue, float.MaxValue);
            camera.SubpixelSmoothing = true;
            rows.Add($"PixelPerfect Zoom and PixelsPerUnit {extreme:R}", new(camera, 800, 600, default, whole));
            camera.ReferenceSize = extreme < 1f ? Vector2.One : new Vector2(8192f, 8192f);
            rows.Add($"PixelPerfect ReferenceSize {camera.ReferenceSize.X}", new(camera, 800, 600, default, whole));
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
