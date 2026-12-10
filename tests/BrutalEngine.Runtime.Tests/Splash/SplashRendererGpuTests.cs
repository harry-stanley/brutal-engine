using System;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.Runtime.Tests.Gpu;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>
/// The splash drawn on a real device into offscreen targets and read back (docs/design/runtime.md sections 5 and 11):
/// validation on, every row ending with zero validation messages and clean leak reports.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class SplashRendererGpuTests(ITestOutputHelper output)
{
    // Two opaque colours whose channels all differ, and their average, which every channel holds exactly.
    private static readonly byte[] _even = [200, 100, 50, 255];
    private static readonly byte[] _odd = [100, 50, 250, 255];
    private static readonly byte[] _average = [150, 75, 150, 255];

    [Theory]
    [InlineData(TextureFormat.Bgra8UnormSrgb)]
    [InlineData(TextureFormat.Bgra8Unorm)]
    [InlineData(TextureFormat.Rgba8UnormSrgb)]
    [InlineData(TextureFormat.Rgba8Unorm)]
    public void FullSize_MatchesComposite(TextureFormat format)
    {
        using OffscreenDevice gpu = new();
        output.WriteLine($"Adapter: {gpu.Device.Adapter.Name}");
        bool srgb = format is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb;
        LogoPixelOrder order = format is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb ? LogoPixelOrder.Bgra : LogoPixelOrder.Rgba;

        // The BRUTAL logo (white on transparent), and one with distinct, partly transparent colours.
        foreach (SplashLogo logo in new[] { BuiltInLogos.Brutal, SplashRendererTests.Logo() })
        {
            // The logo's size plus the margins: drawn 1:1 at (32, 32), black around it.
            int width = logo.Width + (2 * SplashRenderer.Margin);
            int height = logo.Height + (2 * SplashRenderer.Margin);
            byte[] expected = Black(width, height);
            byte[] composited = new byte[logo.Rgba.Length];
            LogoCompositor.Composite(logo.Rgba, composited, Rgb8.Black, order);
            for (int y = 0; y < logo.Height; y++)
            {
                composited.AsSpan(y * logo.Width * 4, logo.Width * 4).CopyTo(expected.AsSpan((((y + SplashRenderer.Margin) * width) + SplashRenderer.Margin) * 4));
            }

            using SplashRenderer renderer = SplashRenderer.Create(gpu.Device, logo, format).Value;
            byte[] actual = gpu.Render(format, width, height, (commands, view) => renderer.Record(commands, view, new PixelSize(width, height), format));

            // Precision policy (docs/design/runtime.md section 5): byte for byte on UNORM targets. On sRGB targets the
            // Vulkan specification allows a small error in the sRGB decode and encode, so at most 1 per channel; no
            // other tolerance.
            AssertPixels(expected, actual, width, srgb ? 1 : 0);
        }

        gpu.AssertClean();
    }

    [Fact]
    public void SmallTarget_InsideFittedRect()
    {
        using OffscreenDevice gpu = new();
        output.WriteLine($"Adapter: {gpu.Device.Adapter.Name}");
        byte[] rgba = new byte[64 * 32 * 4];
        for (int i = 0; i < rgba.Length; i++)
        {
            rgba[i] = (i / 4 % 2 == 0 ? _even : _odd)[i % 4];
        }

        // Made for an sRGB target first, then drawn into a UNORM one: a second pipeline and a replaced texture. A 100x80
        // target leaves 36x16 inside the margins, so the 64x32 logo, columns alternating between two colours, scales to
        // 32x16 at (34, 32). At exactly 2:1 each pixel centre falls halfway between an even and an odd column, so the
        // linear sampler gives their average exactly, everywhere inside the rectangle; everything outside it is black.
        using SplashRenderer renderer = SplashRenderer.Create(gpu.Device, SplashLogo.FromRgba(64, 32, rgba), TextureFormat.Bgra8UnormSrgb).Value;
        byte[] actual = gpu.Render(TextureFormat.Rgba8Unorm, 100, 80, (commands, view) => renderer.Record(commands, view, new PixelSize(100, 80), TextureFormat.Rgba8Unorm));

        byte[] expected = Black(100, 80);
        for (int y = 32; y < 48; y++)
        {
            for (int x = 34; x < 66; x++)
            {
                _average.CopyTo(expected, ((y * 100) + x) * 4);
            }
        }

        AssertPixels(expected, actual, 100, 0);
        renderer.Dispose();
        gpu.AssertClean();
    }

    // Opaque black RGBA or BGRA texels.
    private static byte[] Black(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = byte.MaxValue;
        }

        return pixels;
    }

    // Every channel of every texel within the tolerance; the message names the first texel that isn't.
    private static void AssertPixels(byte[] expected, byte[] actual, int width, int tolerance)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (Math.Abs(expected[i] - actual[i]) > tolerance)
            {
                int texel = i / 4 * 4;
                Assert.Fail($"texel ({i / 4 % width}, {i / 4 / width}) is [{string.Join(", ", actual[texel..(texel + 4)])}], expected [{string.Join(", ", expected[texel..(texel + 4)])}] within {tolerance}");
            }
        }
    }
}
