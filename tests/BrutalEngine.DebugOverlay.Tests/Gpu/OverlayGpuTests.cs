using System;
using System.Drawing;
using System.IO;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>
/// The overlay on real Vulkan devices (docs/design/debug-overlay.md section 8, "GPU (O2d)"): the deterministic frame of
/// <see cref="GoldenFrame"/> against golden images, validation and leaks. Conformance-style (docs/design/graphics.md
/// section 15): every device is validated, and every row fails when a device's validation counters moved.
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
        Compare(adapter, GoldenTarget.IsSrgb(format) ? "frame-srgb.png" : "frame-unorm.png", pixels, $"{nameof(DeterministicFrame_MatchesGolden)}-{format}");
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

    private (byte[] Pixels, OverlayRecordStats Stats) Render(GpuAdapter adapter, GoldenTarget target) =>
        GoldenFrame.Render(adapter.Device, fixture.Platform!, fixture.Window!, fixture.Logger, fixture.Allocator, target);

    private void Compare(GpuAdapter adapter, string golden, byte[] actual, string name)
    {
        var size = new Size(GoldenFrame.Width, GoldenFrame.Height);
        string? regenerate = Environment.GetEnvironmentVariable(RegenerateVariable);
        if (!string.IsNullOrEmpty(regenerate))
        {
            if (adapter.Info.Type == AdapterType.Cpu)
            {
                File.WriteAllBytes(Path.Combine(regenerate, golden), Png.Encode(size, actual));
            }

            Assert.Fail($"{RegenerateVariable} is set: wrote {adapter}'s frame as {golden} into {regenerate} instead of comparing.");
        }

        byte[] reference = Golden(golden);
        ImageDiffResult result = adapter.Tolerance.Compare(size, reference, actual);
        output.WriteLine($"{adapter}, {golden}: {result}");
        string? written = result.WriteImagesOnFailure($"{name}-{adapter.Info.Index}");
        Assert.True(written is null, $"{golden}: {result}; images in {written}");
    }

    // A reference image's pixels, which must be GoldenFrame's size.
    private static byte[] Golden(string name)
    {
        using Stream? stream = typeof(OverlayGpuTests).Assembly.GetManifestResourceStream($"Gpu/Golden/{name}");
        Assert.True(stream is not null, $"The reference Gpu/Golden/{name} isn't embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] reference = Png.Decode(memory.ToArray(), out Size size);
        Assert.Equal(new Size(GoldenFrame.Width, GoldenFrame.Height), size);
        return reference;
    }
}
