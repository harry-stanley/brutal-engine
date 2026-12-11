using System.Linq;
using BrutalEngine.Runtime.Splash;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Splash;

/// <summary>The game logos' area cap (docs/design/runtime.md section 5): never more pixels than the BRUTAL logo's.</summary>
public sealed class GameLogoScalingTests
{
    // The BRUTAL logo's size and the splash margin.
    private static readonly PixelSize _brutal = new(712, 168);

    // Expected rectangles worked by hand. In 1280x720 the BRUTAL logo fits unscaled: 712 x 168 = 119,616 pixels.
    [Theory]
    [InlineData(40, 20, 1280, 720, 620, 350, 40, 20)] // small: Fit's rectangle unchanged
    [InlineData(356, 336, 1280, 720, 462, 192, 356, 336)] // exactly 119,616 pixels: the cap is inclusive
    [InlineData(2000, 100, 1280, 720, 32, 330, 1216, 60)] // Fit scales it to 1216 x 60 = 72,960: under the cap
    [InlineData(1000, 1000, 1280, 720, 467, 187, 345, 345)] // Fit gives 656 x 656; 345^2 = 119,025 <= 119,616 < 346^2
    [InlineData(400, 100, 200, 100, 34, 34, 131, 32)] // BRUTAL fits to 136 x 32 = 4,352; Fit's 136 x 34 cut to 131 x 32
    [InlineData(1000, 2, 1064, 66, 524, 32, 16, 1)] // BRUTAL fits to 8 x 2 = 16; a side held at 1 pixel cuts the other to 16
    [InlineData(50, 50, 1, 1, 0, 0, 1, 1)] // a 1x1 target
    // Portrait (taller than wide): the search runs over the height, and the width follows it.
    [InlineData(168, 356, 1280, 720, 556, 182, 168, 356)] // 59,808 pixels: under the cap, Fit's rectangle unchanged
    [InlineData(336, 356, 1280, 720, 472, 182, 336, 356)] // exactly 119,616 pixels: the cap is inclusive
    // Fit gives 309 x 656 (656 * 336 / 712 = 309.6) = 202,704, over the cap. A height of 504 gives a width of
    // 309 * 504 / 656 = 237.4 -> 237, and 237 x 504 = 119,448 <= 119,616; 505 gives 237 x 505 = 119,685, over.
    [InlineData(336, 712, 1280, 720, 521, 108, 237, 504)]
    public void AreaCap(int logoWidth, int logoHeight, int targetWidth, int targetHeight, int x, int y, int width, int height)
    {
        PixelSize target = new(targetWidth, targetHeight);
        PixelRect rect = GameLogoScaling.Fit(new PixelSize(logoWidth, logoHeight), _brutal, target, SplashRenderer.Margin);

        Assert.Equal(new PixelRect(x, y, width, height), rect);
        PixelRect brutal = SplashLayout.Fit(_brutal, target, SplashRenderer.Margin);
        Assert.True((long)rect.Width * rect.Height <= (long)brutal.Width * brutal.Height);
    }

    [Fact]
    public void Host_DrawsGameLogoWithinCap()
    {
        // A 1000x1000 game logo after the BRUTAL logo in the 1280x720 window; the run ends in its third frame.
        using SplashRig rig = new(options => options with
        {
            Splash = new SplashOptions { GameLogos = [SplashRig.Logo(1000, 1000)] },
        });

        _ = rig.Run(SplashRig.DefaultFirstRunning + 3);

        float[][] drawn = [.. rig.Drawn()];
        Assert.Equal([284f, 276f, 712f, 168f, 1280f, 720f], drawn[SplashRig.DefaultFirstRunning - 1]);
        Assert.All(drawn.Skip(SplashRig.DefaultFirstRunning), push => Assert.Equal([467f, 187f, 345f, 345f, 1280f, 720f], push));
    }
}
