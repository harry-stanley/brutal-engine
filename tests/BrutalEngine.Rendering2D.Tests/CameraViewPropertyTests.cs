using System;
using System.Numerics;
using CsCheck;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.Rendering2D.Tests;

/// <summary>
/// Properties of <see cref="Camera2D.ComputeView"/> and <see cref="CameraFollowSettings.Follow"/>
/// (docs/design/rendering2d.md, section 2). Each property runs a
/// fixed seed over pinned PCG streams, one stream per sample, so every run checks the same inputs and a failure names
/// its stream.
/// </summary>
public sealed class CameraViewPropertyTests
{
    private const ulong Seed = 0x2D_CA3E_7A41;
    private const uint Samples = 2000;

    // The inverse and clip properties compare each result with the size of the terms that produced it (both steps of a
    // round trip, see Chain): a float affine transform is exact to a few ulps of its largest term, so 1e-4 of that is
    // far above rounding and far below what a wrong matrix gives.
    private const double RelativeTolerance = 1e-4;

    private static readonly CameraScaling[] _modes =
        [CameraScaling.Screen, CameraScaling.HdLetterbox, CameraScaling.HdCrop, CameraScaling.HdExpand, CameraScaling.PixelPerfect];

    private static readonly Gen<int> _size = Gen.OneOf(Gen.Int[1, 8], Gen.Int[1, 4096]);
    private static readonly Gen<float> _unit = Gen.OneOf(Gen.Float[0f, 1f], Gen.Int[0, 12].Select(i => i / 12f));

    [Fact]
    public void SharedEdges_Exact()
    {
        // Every width (and height) from 1 to 4,096 split at a third: the left view's right edge is the right view's left
        // edge, the outer edges are the target's, and the edge is round(1/3 * size), halves away from zero.
        const float Third = 1f / 3f;
        for (int size = 1; size <= 4096; size++)
        {
            AssertSplit(size, Third);
        }

        // Random split points, including ones on twelfths, on random sizes.
        int interior = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            int size = _size.Generate(pcg, null, out _);
            float split = _unit.Generate(pcg, null, out _);
            try
            {
                interior += AssertSplit(size, split) ? 1 : 0;
            }
            catch (Exception exception)
            {
                throw new XunitException($"PCG stream {stream} (seed 0x{Seed:X}): size {size}, split {split:R}: {exception.Message}", exception);
            }
        }

        // Reach: most splits fall strictly inside the target.
        Assert.True(interior > Samples / 2, $"only {interior} splits inside the target");
    }

    [Fact]
    public void PixelsToWorld_InvertsWorldToPixels()
    {
        int reached = RunCameras(static (view, camera, pcg) =>
        {
            // Pixels to world and back: the viewport's corners and a random point in the area.
            Vector2 areaPoint = new(
                view.Area.X + (Gen.Float[0f, 1f].Generate(pcg, null, out _) * view.Area.Width),
                view.Area.Y + (Gen.Float[0f, 1f].Generate(pcg, null, out _) * view.Area.Height));
            foreach (Vector2 pixel in (Vector2[])[.. Corners(view), areaPoint])
            {
                Vector2 back = Chain(view.PixelsToWorld, view.WorldToPixels, pixel, out Vector2 terms);
                AssertRelative(pixel, back, terms, "pixel round trip");
            }

            // World to pixels and back: the camera's position and a random point near the visible bounds.
            Rect2D bounds = view.VisibleBounds;
            Vector2 worldPoint = new(
                bounds.X + (Gen.Float[-0.5f, 1.5f].Generate(pcg, null, out _) * bounds.Width),
                bounds.Y + (Gen.Float[-0.5f, 1.5f].Generate(pcg, null, out _) * bounds.Height));
            foreach (Vector2 world in (Vector2[])[camera.Position, worldPoint])
            {
                Vector2 back = Chain(view.WorldToPixels, view.PixelsToWorld, world, out Vector2 terms);
                AssertRelative(world, back, terms, "world round trip");
            }
        });

        Assert.True(reached > Samples * 7 / 10, $"only {reached} views had pixels");
    }

    [Fact]
    public void WorldToClip_ViewportCornersAreUnit()
    {
        // Clip space is y-up (docs/design/graphics.md, section 7): the viewport's top-left corner goes to (-1, 1).
        Vector2[] expected = [new(-1f, 1f), new(1f, 1f), new(-1f, -1f), new(1f, -1f)];
        int reached = RunCameras((view, camera, _) =>
        {
            // In PixelPerfect the viewport shows a window of the reference size: all of the virtual target, or with
            // smoothing its centre, 2 pixels smaller and shifted by the offset (which grows down, unlike clip space).
            bool smooth = camera.Scaling == CameraScaling.PixelPerfect && camera.SubpixelSmoothing;
            Vector2 scale = smooth ? camera.ReferenceSize / (camera.ReferenceSize + new Vector2(2f)) : Vector2.One;
            Vector2 shift = smooth ? new Vector2(2f, -2f) * view.SubpixelOffset / (camera.ReferenceSize + new Vector2(2f)) : Vector2.Zero;
            Vector2[] corners = Corners(view);
            for (int i = 0; i < corners.Length; i++)
            {
                Vector2 clip = Chain(view.PixelsToWorld, view.WorldToClip, corners[i], out Vector2 terms);
                AssertRelative((expected[i] * scale) + shift, clip, terms, $"corner {i}");
            }
        });

        Assert.True(reached > Samples * 7 / 10, $"only {reached} views had pixels");
    }

    [Fact]
    public void SubpixelOffset_InRangeAndRemainder()
    {
        // Positions in 1/256ths and pixels per unit in 1/128ths are exact, so round(p * k) and its remainder come from
        // integers here: p * k = i * a * b / 32768. Coarse values are mixed in to reach the halves.
        const long Denominator = 256 * 16 * 8;
        var position = Gen.OneOf(Gen.Int[-(1 << 20), 1 << 20], Gen.Int[-4096, 4096].Select(i => i * 128));
        var perUnit = Gen.OneOf(Gen.Int[1, 1024], Gen.Int[1, 64].Select(i => i * 16));
        var zoom = Gen.OneOf(Gen.Int[1, 64], Gen.Int[8, 8]);
        int halves = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            int x = position.Generate(pcg, null, out _);
            int y = position.Generate(pcg, null, out _);
            int a = perUnit.Generate(pcg, null, out _);
            int b = zoom.Generate(pcg, null, out _);
            Camera2D camera = Camera2D.Default;
            camera.Scaling = CameraScaling.PixelPerfect;
            camera.ReferenceSize = new Vector2(320f, 180f);
            camera.Position = new Vector2(x / 256f, y / 256f);
            camera.PixelsPerUnit = a / 16f;
            camera.Zoom = b / 8f;

            CameraView2D sharp = camera.ComputeView(1280, 720, default);
            camera.SubpixelSmoothing = true;
            CameraView2D smooth = camera.ComputeView(1280, 720, default);

            (long roundedX, float remainderX) = Round((long)x * a * b);
            (long roundedY, float remainderY) = Round((long)y * a * b);
            halves += MathF.Abs(remainderX) >= 0.5f ? 1 : 0;
            string sample = $"PCG stream {stream} (seed 0x{Seed:X}): position {camera.Position}, {camera.PixelsPerUnit} pixels per unit, zoom {camera.Zoom}";
            Vector2 offset = smooth.SubpixelOffset;
            Assert.True(MathF.Abs(offset.X) <= 0.5f && MathF.Abs(offset.Y) <= 0.5f, $"{sample}: offset {offset} is out of range");
            Assert.True(offset == new Vector2(remainderX, remainderY), $"{sample}: offset {offset}, expected <{remainderX}, {remainderY}>");
            Assert.True(sharp.SubpixelOffset == Vector2.Zero, $"{sample}: offset {sharp.SubpixelOffset} without smoothing");

            // The virtual target is centred on the rounded pixel in both: clip x is 0 there, 2 / width to a pixel.
            Assert.Equal(-2.0 * roundedX / 320.0, sharp.WorldToClip.M31, 1e-6 * Math.Max(1.0, Math.Abs(roundedX)));
            Assert.Equal(2.0 * roundedY / 180.0, sharp.WorldToClip.M32, 1e-6 * Math.Max(1.0, Math.Abs(roundedY)));
            Assert.Equal(-2.0 * roundedX / 322.0, smooth.WorldToClip.M31, 1e-6 * Math.Max(1.0, Math.Abs(roundedX)));
            Assert.Equal(2.0 * roundedY / 182.0, smooth.WorldToClip.M32, 1e-6 * Math.Max(1.0, Math.Abs(roundedY)));
        }

        Assert.True(halves >= 20, $"only {halves} halves");

        // Halves away from zero, on integers.
        static (long Rounded, float Remainder) Round(long numerator)
        {
            long rounded = Math.Sign(numerator) * (((2 * Math.Abs(numerator)) + Denominator) / (2 * Denominator));
            long remainder = numerator - (rounded * Denominator);
            return (rounded, remainder / (float)Denominator);
        }
    }

    [Fact]
    public void Follow_FrameRateIndependent()
    {
        // The target stays outside the dead zone on both axes, so both steps move. Every value is below 64, where a float
        // is within 2e-6: the two roundings of the split step and the one of the whole step stay under 1e-5.
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            CameraFollowSettings settings = new(
                Gen.Float[0.05f, 2f].Generate(pcg, null, out _),
                new Vector2(Gen.Float[0f, 8f].Generate(pcg, null, out _), Gen.Float[0f, 8f].Generate(pcg, null, out _)));
            Vector2 position = new(Gen.Float[-32f, 32f].Generate(pcg, null, out _), Gen.Float[-32f, 32f].Generate(pcg, null, out _));
            Vector2 distance = new(Gen.Float[1f, 20f].Generate(pcg, null, out _), Gen.Float[1f, 20f].Generate(pcg, null, out _));
            Vector2 side = new(Gen.Bool.Generate(pcg, null, out _) ? 1f : -1f, Gen.Bool.Generate(pcg, null, out _) ? 1f : -1f);
            Vector2 target = position + (side * (settings.DeadZone + distance));
            float delta = Gen.Float[0.005f, 0.25f].Generate(pcg, null, out _);

            Vector2 half = settings.Follow(position, target, delta);
            Vector2 twoSteps = settings.Follow(half, target, delta);
            Vector2 oneStep = settings.Follow(position, target, 2f * delta);

            string sample = $"PCG stream {stream} (seed 0x{Seed:X}): {settings}, from {position} to {target} in {delta:R} s: {twoSteps} and {oneStep}";
            Assert.True(Vector2.Abs(twoSteps - oneStep) is { X: <= 1e-5f, Y: <= 1e-5f }, sample);

            // Each step moves both axes, and the second moves them further.
            Vector2 first = side * (half - position);
            Vector2 second = side * (twoSteps - half);
            Assert.True(first is { X: > 1e-4f, Y: > 1e-4f } && second is { X: > 0f, Y: > 0f }, sample);
        }
    }

    private static bool AssertSplit(int size, float split)
    {
        Camera2D camera = Camera2D.Default;
        int expectedEdge = (int)Math.Round((double)split * size, MidpointRounding.AwayFromZero);

        CameraView2D left = camera.ComputeView(size, 7, new Rect2D(0f, 0f, split, 1f));
        CameraView2D right = camera.ComputeView(size, 7, new Rect2D(split, 0f, 1f - split, 1f));
        CameraView2D top = camera.ComputeView(7, size, new Rect2D(0f, 0f, 1f, split));
        CameraView2D bottom = camera.ComputeView(7, size, new Rect2D(0f, split, 1f, 1f - split));

        // An empty viewport (split 0 or 1 gives one) is the whole target; otherwise the edges meet exactly.
        if (split is > 0f and < 1f)
        {
            Assert.Equal(0, left.Area.X);
            Assert.Equal(expectedEdge, left.Area.X + left.Area.Width);
            Assert.Equal(expectedEdge, right.Area.X);
            Assert.Equal(size, right.Area.X + right.Area.Width);
            Assert.Equal(0, top.Area.Y);
            Assert.Equal(expectedEdge, top.Area.Y + top.Area.Height);
            Assert.Equal(expectedEdge, bottom.Area.Y);
            Assert.Equal(size, bottom.Area.Y + bottom.Area.Height);
            Assert.Equal((0, 7), (left.Area.Y, left.Area.Height));
            Assert.Equal((0, 7), (top.Area.X, top.Area.Width));
            return true;
        }

        return false;
    }

    // Runs `check` on a random valid camera per stream and returns how many views had pixels to check.
    private static int RunCameras(Action<CameraView2D, Camera2D, PCG> check)
    {
        int reached = 0;
        for (uint stream = 0; stream < Samples; stream++)
        {
            PCG pcg = new(stream, Seed);
            Camera2D camera = Camera2D.Default;
            camera.Scaling = _modes[Gen.Int[0, _modes.Length - 1].Generate(pcg, null, out _)];
            camera.Position = new Vector2(Gen.Float[-1000f, 1000f].Generate(pcg, null, out _), Gen.Float[-1000f, 1000f].Generate(pcg, null, out _));
            camera.Zoom = Gen.Float[1f / 16f, 16f].Generate(pcg, null, out _);
            camera.ReferenceSize = new Vector2(Gen.Float[1f, 4096f].Generate(pcg, null, out _), Gen.Float[1f, 4096f].Generate(pcg, null, out _));
            float rotation = Gen.Float[-7f, 7f].Generate(pcg, null, out _);
            camera.Rotation = camera.Scaling is CameraScaling.Screen or CameraScaling.PixelPerfect ? 0f : rotation;
            if (camera.Scaling == CameraScaling.PixelPerfect)
            {
                camera.ReferenceSize = new Vector2(MathF.Ceiling(camera.ReferenceSize.X), MathF.Ceiling(camera.ReferenceSize.Y));
                camera.PixelsPerUnit = Gen.Float[0.25f, 64f].Generate(pcg, null, out _);
                camera.SubpixelSmoothing = Gen.Bool.Generate(pcg, null, out _);
            }

            int width = _size.Generate(pcg, null, out _);
            int height = _size.Generate(pcg, null, out _);
            Rect2D viewport = Viewport(pcg);

            CameraView2D view = camera.ComputeView(width, height, viewport);
            if (view.Viewport.Width == 0 || view.Viewport.Height == 0)
            {
                continue;
            }

            reached++;
            try
            {
                check(view, camera, pcg);
            }
            catch (Exception exception)
            {
                throw new XunitException(
                    $"PCG stream {stream} (seed 0x{Seed:X}): {camera.Scaling}, position {camera.Position}, zoom {camera.Zoom:R}, " +
                    $"reference {camera.ReferenceSize}, rotation {camera.Rotation:R}, target {width} x {height}, viewport {viewport}: {exception.Message}",
                    exception);
            }
        }

        return reached;
    }

    private static Rect2D Viewport(PCG pcg)
    {
        // A tenth are empty (the whole target); the rest a random sub-rectangle with edges in 0..1.
        if (Gen.Int[0, 9].Generate(pcg, null, out _) == 0)
        {
            return default;
        }

        float x0 = _unit.Generate(pcg, null, out _);
        float x1 = _unit.Generate(pcg, null, out _);
        float y0 = _unit.Generate(pcg, null, out _);
        float y1 = _unit.Generate(pcg, null, out _);
        float x = MathF.Min(x0, x1);
        float y = MathF.Min(y0, y1);
        return new Rect2D(x, y, MathF.Min(MathF.Max(x0, x1) - x, 1f - x), MathF.Min(MathF.Max(y0, y1) - y, 1f - y));
    }

    // The viewport's corners in pixels: top-left, top-right, bottom-left, bottom-right.
    private static Vector2[] Corners(in CameraView2D view)
    {
        float left = view.Viewport.X;
        float top = view.Viewport.Y;
        float right = view.Viewport.X + view.Viewport.Width;
        float bottom = view.Viewport.Y + view.Viewport.Height;
        return [new(left, top), new(right, top), new(left, bottom), new(right, bottom)];
    }

    // Applies a row-vector matrix in double from the float elements, and reports the largest term per component.
    private static Vector2 Apply(in Matrix3x2 m, Vector2 v, out Vector2 terms)
    {
        double x = ((double)v.X * m.M11) + ((double)v.Y * m.M21) + m.M31;
        double y = ((double)v.X * m.M12) + ((double)v.Y * m.M22) + m.M32;
        terms = new Vector2(
            (float)Math.Max(Math.Max(Math.Abs((double)v.X * m.M11), Math.Abs((double)v.Y * m.M21)), Math.Abs(m.M31)),
            (float)Math.Max(Math.Max(Math.Abs((double)v.X * m.M12), Math.Abs((double)v.Y * m.M22)), Math.Abs(m.M32)));
        return new Vector2((float)x, (float)y);
    }

    // Applies `first`, then `second`. The first step's rounding (a few ulps of its largest term) carries through the
    // second step's linear part, so the reported term size is the larger of that and the second step's own terms.
    private static Vector2 Chain(in Matrix3x2 first, in Matrix3x2 second, Vector2 v, out Vector2 terms)
    {
        Vector2 middle = Apply(first, v, out Vector2 firstTerms);
        Vector2 result = Apply(second, middle, out Vector2 secondTerms);
        terms = new Vector2(
            MathF.Max(secondTerms.X, (firstTerms.X * MathF.Abs(second.M11)) + (firstTerms.Y * MathF.Abs(second.M21))),
            MathF.Max(secondTerms.Y, (firstTerms.X * MathF.Abs(second.M12)) + (firstTerms.Y * MathF.Abs(second.M22))));
        return result;
    }

    private static void AssertRelative(Vector2 expected, Vector2 actual, Vector2 terms, string what)
    {
        double toleranceX = RelativeTolerance * Math.Max(1.0, Math.Max(terms.X, Math.Abs(expected.X)));
        double toleranceY = RelativeTolerance * Math.Max(1.0, Math.Max(terms.Y, Math.Abs(expected.Y)));
        bool near = Math.Abs((double)expected.X - actual.X) <= toleranceX;
        near &= Math.Abs((double)expected.Y - actual.Y) <= toleranceY;
        Assert.True(near, $"{what}: expected {expected}, got {actual} (tolerance {toleranceX:G3}, {toleranceY:G3})");
    }
}
