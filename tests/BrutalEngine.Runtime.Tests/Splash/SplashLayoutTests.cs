using System;
using BrutalEngine.Runtime.Splash;
using CsCheck;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>Tests of <see cref="SplashLayout"/>, ported unchanged from M0's HelloWindow tests (docs/design/runtime.md
/// section 5), plus ParamName checks and the minimum-input row.</summary>
public sealed class SplashLayoutTests
{
    // The official logo's size (BRUTAL/docs/branding/LOGO_BRUTAL_WHT.png).
    private static PixelSize Logo => new(712, 168);

    [Fact]
    public void Fit_LogoSmallerThanTarget_CentredAtScaleOne()
    {
        PixelRect rect = SplashLayout.Fit(Logo, new PixelSize(1280, 720), margin: 32);

        Assert.Equal(new PixelRect((1280 - 712) / 2, (720 - 168) / 2, 712, 168), rect);
    }

    [Fact]
    public void Fit_TargetSmallerThanLogo_ScalesDownPreservingAspect()
    {
        // 360x260 inside the margins: width-limited, so 360 x floor(360 * 168 / 712) = 360x84.
        PixelRect rect = SplashLayout.Fit(Logo, new PixelSize(400, 300), margin: 20);

        Assert.Equal(new PixelRect(20, (300 - 84) / 2, 360, 84), rect);
    }

    [Fact]
    public void Fit_TallNarrowLogo_IsHeightLimited()
    {
        // 100x50 inside the margins: height-limited, so floor(50 * 40 / 200) x 50 = 10x50.
        PixelRect rect = SplashLayout.Fit(new PixelSize(40, 200), new PixelSize(120, 70), margin: 10);

        Assert.Equal(new PixelRect(55, 10, 10, 50), rect);
    }

    [Fact]
    public void Fit_LogoExactlyFillsSpaceInsideMargins_KeepsItsSize()
    {
        PixelRect rect = SplashLayout.Fit(Logo, new PixelSize(712 + 64, 168 + 64), margin: 32);

        Assert.Equal(new PixelRect(32, 32, 712, 168), rect);
    }

    [Fact]
    public void Fit_MarginLargerThanTarget_ShrinksMarginAndStillFits()
    {
        PixelRect rect = SplashLayout.Fit(Logo, new PixelSize(9, 9), margin: 100);

        // One pixel is left inside the shrunk margins on each axis: 1 x max(1, floor(168 / 712)) = 1x1, centred.
        Assert.Equal(new PixelRect(4, 4, 1, 1), rect);
    }

    [Fact]
    public void Fit_AnySizes_StaysInsideTargetAndKeepsAspect()
    {
        Gen.Select(Gen.Int[1, 4096], Gen.Int[1, 4096], Gen.Int[1, 16384], Gen.Int[1, 16384], Gen.Int[0, 512])
            .Sample((logoWidth, logoHeight, targetWidth, targetHeight, margin) =>
            {
                var logo = new PixelSize(logoWidth, logoHeight);
                var target = new PixelSize(targetWidth, targetHeight);
                PixelRect rect = SplashLayout.Fit(logo, target, margin);
                string context = $"logo {logo}, target {target}, margin {margin}: {rect}";

                // Inside the target, at least one pixel, never upscaled.
                Assert.True(rect.X >= 0 && rect.Y >= 0, context);
                Assert.True(rect.X + rect.Width <= targetWidth && rect.Y + rect.Height <= targetHeight, context);
                Assert.True(rect.Width >= 1 && rect.Height >= 1, context);
                Assert.True(rect.Width <= logoWidth && rect.Height <= logoHeight, context);

                // Centred, to within the half pixel lost to integer division.
                Assert.Equal((targetWidth - rect.Width) / 2, rect.X);
                Assert.Equal((targetHeight - rect.Height) / 2, rect.Y);

                // Same aspect ratio, to within one source pixel of rounding: w/h = lw/lh exactly would make this 0.
                long aspectError = Math.Abs(((long)rect.Width * logoHeight) - ((long)rect.Height * logoWidth));
                Assert.True(aspectError < Math.Max(logoWidth, logoHeight), context);

                // A logo that fits inside the margins keeps its size.
                if (logoWidth + (2L * margin) <= targetWidth && logoHeight + (2L * margin) <= targetHeight)
                {
                    Assert.Equal(logo, rect.Size);
                }
            });
    }

    [Theory]
    [InlineData(0, 168)]
    [InlineData(712, 0)]
    [InlineData(-1, 168)]
    public void Fit_EmptyLogo_Throws(int width, int height)
    {
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => SplashLayout.Fit(new PixelSize(width, height), new PixelSize(1280, 720), 0));

        Assert.Equal("logo", exception.ParamName);
    }

    [Theory]
    [InlineData(0, 720)]
    [InlineData(1280, 0)]
    [InlineData(1280, -5)]
    public void Fit_ZeroAreaTarget_Throws(int width, int height)
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => SplashLayout.Fit(Logo, new PixelSize(width, height), 0));

        Assert.Equal("target", exception.ParamName);
    }

    [Fact]
    public void Fit_NegativeMargin_Throws()
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => SplashLayout.Fit(Logo, new PixelSize(1280, 720), -1));

        Assert.Equal("margin", exception.ParamName);
    }

    [Fact]
    public void Fit_SmallestValidInputs_ReturnsTheWholeTarget()
    {
        // The first accepted value of each check: a 1x1 logo, a 1x1 target and a zero margin.
        PixelRect rect = SplashLayout.Fit(new PixelSize(1, 1), new PixelSize(1, 1), margin: 0);

        Assert.Equal(new PixelRect(0, 0, 1, 1), rect);
    }
}

/// <summary>
/// Property test of <see cref="SplashLayout.Fit"/> over a fixed sequence of random logos, targets and margins, with
/// small targets and margins over-sampled so the margin often has to shrink: the logo stays inside the (shrunk) margins,
/// keeps its size when it fits, and otherwise fills the tighter axis with the other rounded down to the logo's aspect.
/// </summary>
public sealed class SplashLayoutProperties
{
    private const int Iterations = 4_000;
    private const ulong Seed = 0x0373_5EED_0000_0001;

    [Fact]
    public void Fit_InsideMarginAndAspectKept()
    {
        Gen<(int LogoWidth, int LogoHeight, int TargetWidth, int TargetHeight, int Margin)> gen = Gen.Select(
            Gen.OneOf(Gen.Int[1, 64], Gen.Int[1, 4096]),
            Gen.OneOf(Gen.Int[1, 64], Gen.Int[1, 4096]),
            Gen.OneOf(Gen.Int[1, 96], Gen.Int[1, 16384]),
            Gen.OneOf(Gen.Int[1, 96], Gen.Int[1, 16384]),
            Gen.OneOf(Gen.Int[0, 48], Gen.Int[0, 512]));
        int shrunk = 0;
        int kept = 0;
        int scaled = 0;
        int clamped = 0;

        for (uint stream = 0; stream < Iterations; stream++)
        {
            (int logoWidth, int logoHeight, int targetWidth, int targetHeight, int margin) =
                gen.Generate(new PCG(stream, Seed), null, out _);
            var logo = new PixelSize(logoWidth, logoHeight);
            var target = new PixelSize(targetWidth, targetHeight);
            PixelRect rect = SplashLayout.Fit(logo, target, margin);
            string context = $"sample {stream} (seed 0x{Seed:X}): logo {logo}, target {target}, margin {margin}: {rect}";

            // The margin shrinks only as far as it must to leave one pixel on that axis.
            int marginX = Math.Min(margin, (targetWidth - 1) / 2);
            int marginY = Math.Min(margin, (targetHeight - 1) / 2);
            long availableWidth = targetWidth - (2L * marginX);
            long availableHeight = targetHeight - (2L * marginY);
            Assert.True(rect.X >= marginX && rect.X + rect.Width <= targetWidth - marginX, context);
            Assert.True(rect.Y >= marginY && rect.Y + rect.Height <= targetHeight - marginY, context);
            Assert.True(rect.Width >= 1 && rect.Height >= 1, context);
            Assert.True(rect.X == (targetWidth - rect.Width) / 2 && rect.Y == (targetHeight - rect.Height) / 2, context);

            if (marginX < margin || marginY < margin)
            {
                shrunk++;
            }

            if (logoWidth <= availableWidth && logoHeight <= availableHeight)
            {
                Assert.True(rect.Size == logo, context);
                kept++;
                continue;
            }

            // Scaled down: one axis fills its space and the other is the largest whole size within the logo's aspect,
            // but at least 1.
            bool widthFills = rect.Width == availableWidth && IsRoundedDown(rect.Height, rect.Width, logoHeight, logoWidth);
            bool heightFills = rect.Height == availableHeight && IsRoundedDown(rect.Width, rect.Height, logoWidth, logoHeight);
            Assert.True(widthFills || heightFills, context);
            scaled++;
            if (rect.Width == 1 || rect.Height == 1)
            {
                clamped++;
            }
        }

        // Every branch was reached, so no assertion above is vacuous.
        Assert.True(shrunk > 0 && kept > 0 && scaled > 0 && clamped > 0, $"shrunk {shrunk}, kept {kept}, scaled {scaled}, clamped {clamped}");
    }

    // True when minor = max(1, floor(major * logoMinor / logoMajor)): minor * logoMajor <= major * logoMinor <
    // (minor + 1) * logoMajor, where a minor of 1 may also sit below the aspect (the at-least-one-pixel floor).
    private static bool IsRoundedDown(long minor, long major, long logoMinor, long logoMajor) =>
        (minor == 1 || minor * logoMajor <= major * logoMinor) && major * logoMinor < (minor + 1) * logoMajor;
}
