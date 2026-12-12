using System;
using System.Drawing;
using System.IO;
using Brutal.ImGuiApi;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>
/// The overlay on real Vulkan devices (docs/design/debug-overlay.md section 8, "GPU (O2d)"): the deterministic frame of
/// <see cref="GoldenFrame"/> against golden images, the sRGB rule, scissor clipping, a target smaller than the window,
/// validation and leaks. Conformance-style (docs/design/graphics.md section 15): every device is validated, and every
/// row fails when a device's validation counters moved.
/// </summary>
/// <remarks>
/// <para>
/// Each row draws on every adapter the backend accepts (<see cref="OverlayGpuFixture"/>): lavapipe, which produced the
/// references, is compared with <see cref="ImageDiff.Default"/>, a real GPU with <see cref="ImageDiff.RealGpu"/>. A
/// failure writes expected, actual and diff images into <c>golden-diffs/&lt;row&gt;-&lt;adapter index&gt;</c> in the
/// output directory, which CI uploads. UNORM targets share <c>Golden/frame-unorm.png</c> and sRGB targets
/// <c>Golden/frame-srgb.png</c>: the two differ only where ImGui blends (anti-aliased edges, the translucent window
/// backgrounds), which an sRGB target does in linear light (docs/design/debug-overlay.md section 4, "sRGB").
/// </para>
/// <para>
/// <b>Regenerating a reference</b> is an explicit opt-in, never a side effect of a failing run: set
/// <c>BRUTAL_OVERLAY_GOLDEN_OUTPUT</c> to a directory and run the rows on a host where lavapipe is an adapter. Each row
/// that compares a whole frame then writes lavapipe's frame there under its reference's name and fails, so the variable
/// can't stay set by accident; copy the files into <c>Gpu/Golden/</c>, rebuild, and run again without it.
/// </para>
/// </remarks>
[Trait("Category", "Gpu")]
public sealed class OverlayGpuTests(OverlayGpuFixture fixture, ITestOutputHelper output) : IClassFixture<OverlayGpuFixture>
{
    /// <summary>The environment variable that opts in to writing references instead of comparing with them.</summary>
    public const string RegenerateVariable = "BRUTAL_OVERLAY_GOLDEN_OUTPUT";

    public static TheoryData<TextureFormat> Formats =>
        [TextureFormat.Bgra8UnormSrgb, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8UnormSrgb, TextureFormat.Rgba8Unorm];

    [Theory]
    [MemberData(nameof(Formats))]
    public void DeterministicFrame_MatchesGolden(TextureFormat format) => fixture.Run(output, adapter =>
    {
        (byte[] pixels, _) = Render(adapter, GoldenTarget.Full(format));
        Compare(adapter, GoldenTarget.IsSrgb(format) ? "frame-srgb.png" : "frame-unorm.png", pixels, _frameSize, $"{nameof(DeterministicFrame_MatchesGolden)}-{format}");
    });

    [Fact]
    public void Frame_ValidationClean_AndLeakFree() => fixture.Run(output, adapter =>
    {
        string logged = fixture.LogText();
        var allocator = new TrackingAllocator(new HeapAllocator(), nameof(Frame_ValidationClean_AndLeakFree));

        (_, OverlayRecordStats stats) = GoldenFrame.Render(
            adapter.Device, fixture.Platform!, fixture.Window!, fixture.Logger, allocator, GoldenTarget.Full(TextureFormat.Bgra8UnormSrgb));

        // The frame drew both panels, so a clean validation run means something; the overlay is disposed by now.
        Assert.True(stats.DrawCalls > 1 && stats.Vertices > 0, stats.ToString());
        adapter.Device.ThrowIfLeaks();
        allocator.ThrowIfLeaks();
        Assert.True(fixture.LogText() == logged, $"Warnings or errors were logged:{Environment.NewLine}{fixture.LogText()}");
    });

    // The target is cleared to the window background's own colour, so its translucency (alpha 0.94) blends that colour
    // with itself in either colour space: what reads back is the colour the shader wrote. The title bar's colour is
    // opaque.
    [Theory]
    [MemberData(nameof(Formats))]
    public void PanelBackground_EqualsStyleColour(TextureFormat format) => fixture.Run(output, adapter =>
    {
        (byte R, byte G, byte B, byte A) background = StyleColour(ImGuiCol.WindowBg);
        (byte R, byte G, byte B, byte A) title = StyleColour(ImGuiCol.TitleBgActive);
        Assert.Equal(255, title.A);
        int tolerance = GoldenTarget.IsSrgb(format) ? 1 : 0;

        (byte[] pixels, _) = Render(adapter, GoldenTarget.Sized(format, GoldenFrame.Width, GoldenFrame.Height, (background.R, background.G, background.B)));

        AssertBlock(pixels, _panelBody, (background.R, background.G, background.B), tolerance);
        AssertBlock(pixels, _activeTitleBar, (title.R, title.G, title.B), tolerance);
    });

    // ImGui drops the glyphs wholly outside a clip rectangle and leaves the scissor to cut the ones across its edge.
    // The log lines longer than the panel cross the right edge of the panel's list, so the band from there to the
    // panel's border shows only what the reference shows there, background and border, when each draw's scissor is its
    // clip rectangle. The golden comparison's differing-pixel allowance would let a few cut glyphs through.
    [Fact]
    public void Scissor_CutsTextAtClipEdge() => fixture.Run(output, adapter =>
    {
        byte[] reference = Golden("frame-unorm.png", _frameSize);

        (byte[] pixels, _) = Render(adapter, GoldenTarget.Full(TextureFormat.Rgba8Unorm));

        for (int y = _clipBand.Top; y < _clipBand.Bottom; y++)
        {
            for (int x = _clipBand.Left; x < _clipBand.Right; x++)
            {
                int offset = ((y * GoldenFrame.Width) + x) * 4;
                Assert.True(
                    ImageDiffPixel(reference, pixels, offset) <= adapter.Tolerance.ChannelThreshold,
                    $"pixel ({x}, {y}) is ({pixels[offset]}, {pixels[offset + 1]}, {pixels[offset + 2]}), the reference ({reference[offset]}, {reference[offset + 1]}, {reference[offset + 2]})");
            }
        }
    });

    // The overlay is given the texture's top-left 600 x 300 pixels of a 960 x 440 window: every pixel right of or below
    // that keeps the clear colour, exactly, and the target itself matches Golden/small-target.png, the panels at their
    // full size cut at the target's edges.
    [Fact]
    public void SmallTarget_ClipsToTarget() => fixture.Run(output, adapter =>
    {
        var target = GoldenTarget.Sized(TextureFormat.Rgba8Unorm, SmallWidth, SmallHeight, GoldenTarget.Background);

        (byte[] pixels, OverlayRecordStats stats) = Render(adapter, target);

        Assert.True(stats.DrawCalls > 1, stats.ToString());
        for (int y = 0; y < GoldenFrame.Height; y++)
        {
            for (int x = y < SmallHeight ? SmallWidth : 0; x < GoldenFrame.Width; x++)
            {
                AssertPixel(pixels, x, y, GoldenTarget.Background, 0);
            }
        }

        byte[] inside = new byte[SmallWidth * SmallHeight * 4];
        for (int y = 0; y < SmallHeight; y++)
        {
            pixels.AsSpan(y * GoldenFrame.Width * 4, SmallWidth * 4).CopyTo(inside.AsSpan(y * SmallWidth * 4));
        }

        Compare(adapter, "small-target.png", inside, new Size(SmallWidth, SmallHeight), nameof(SmallTarget_ClipsToTarget));
    });

    // The golden frame's size: the window's.
    private static readonly Size _frameSize = new(GoldenFrame.Width, GoldenFrame.Height);

    // Smaller than the window on both sides, and cutting through both panels.
    private const int SmallWidth = 600;
    private const int SmallHeight = 300;

    // Pixel blocks (x, y, width, height) of one flat colour in the golden frame: the log panel's body below its last
    // line, and the log panel's title bar right of its title (the log panel is focused: ImGui focuses the newest
    // window).
    private static readonly Rectangle _panelBody = new(400, 280, 16, 16);
    private static readonly Rectangle _activeTitleBar = new(700, 13, 16, 12);

    // From the right edge of the log panel's list (x 931) to the panel's border, over the list's lines.
    private static readonly Rectangle _clipBand = new(931, 60, 9, 80);

    private (byte[] Pixels, OverlayRecordStats Stats) Render(GpuAdapter adapter, GoldenTarget target) =>
        GoldenFrame.Render(adapter.Device, fixture.Platform!, fixture.Window!, fixture.Logger, fixture.Allocator, target);

    // ImGui's colour for an element, as the vertices carry it: read from a new overlay's context, on the fake backend.
    private static (byte R, byte G, byte B, byte A) StyleColour(ImGuiCol colour)
    {
        using var host = new OverlayFixture();
        using Overlay overlay = host.Create();
        uint packed = OverlayFixture.ReadContext(overlay, _ => (uint)ImGui.GetColorU32(colour));
        return ((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16), (byte)(packed >> 24));
    }

    private static void AssertBlock(byte[] pixels, Rectangle block, (byte R, byte G, byte B) expected, int tolerance)
    {
        for (int y = block.Top; y < block.Bottom; y++)
        {
            for (int x = block.Left; x < block.Right; x++)
            {
                AssertPixel(pixels, x, y, expected, tolerance);
            }
        }
    }

    private static void AssertPixel(byte[] pixels, int x, int y, (byte R, byte G, byte B) expected, int tolerance)
    {
        ReadOnlySpan<byte> pixel = pixels.AsSpan(((y * GoldenFrame.Width) + x) * 4, 4);
        bool equal = Math.Abs(pixel[0] - expected.R) <= tolerance && Math.Abs(pixel[1] - expected.G) <= tolerance
            && Math.Abs(pixel[2] - expected.B) <= tolerance && pixel[3] == 255;
        Assert.True(equal, $"pixel ({x}, {y}) is ({pixel[0]}, {pixel[1]}, {pixel[2]}, {pixel[3]}), expected ({expected.R}, {expected.G}, {expected.B}, 255) within {tolerance}");
    }

    private void Compare(GpuAdapter adapter, string golden, byte[] actual, Size size, string name)
    {
        string? regenerate = Environment.GetEnvironmentVariable(RegenerateVariable);
        if (!string.IsNullOrEmpty(regenerate))
        {
            if (adapter.Info.Type == AdapterType.Cpu)
            {
                File.WriteAllBytes(Path.Combine(regenerate, golden), Png.Encode(size, actual));
            }

            Assert.Fail($"{RegenerateVariable} is set: wrote {adapter}'s frame as {golden} into {regenerate} instead of comparing.");
        }

        byte[] reference = Golden(golden, size);
        ImageDiffResult result = adapter.Tolerance.Compare(size, reference, actual);
        output.WriteLine($"{adapter}, {golden}: {result}");
        string? written = result.WriteImagesOnFailure($"{name}-{adapter.Info.Index}");
        Assert.True(written is null, $"{golden}: {result}; images in {written}");
    }

    // The largest channel difference of one pixel, as the image diff measures it.
    private static int ImageDiffPixel(byte[] expected, byte[] actual, int offset)
    {
        int largest = 0;
        for (int channel = 0; channel < 4; channel++)
        {
            largest = Math.Max(largest, Math.Abs(expected[offset + channel] - actual[offset + channel]));
        }

        return largest;
    }

    // A reference image's pixels, which must be of the given size.
    private static byte[] Golden(string name, Size expected)
    {
        using Stream? stream = typeof(OverlayGpuTests).Assembly.GetManifestResourceStream($"Gpu/Golden/{name}");
        Assert.True(stream is not null, $"The reference Gpu/Golden/{name} isn't embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] reference = Png.Decode(memory.ToArray(), out Size size);
        Assert.Equal(expected, size);
        return reference;
    }
}
