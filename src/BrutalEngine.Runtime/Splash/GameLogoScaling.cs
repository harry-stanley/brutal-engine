using System;

namespace BrutalEngine.Runtime.Splash;

/// <summary>
/// Places a game logo on the splash: fitted like the BRUTAL logo (<see cref="SplashLayout.Fit"/>), then scaled down
/// further when needed so that it covers no more pixels than the BRUTAL logo does in the same target, which keeps the
/// BRUTAL logo never less prominent than another party's (BRUTAL LICENSE 2.2, docs/design/runtime.md section 5).
/// </summary>
/// <remarks>Stateless and thread-safe; allocates nothing.</remarks>
internal static class GameLogoScaling
{
    /// <summary>Computes where a game logo goes.</summary>
    /// <param name="logo">The game logo's size in pixels (at least 1x1).</param>
    /// <param name="reference">The BRUTAL logo's size in pixels (at least 1x1), whose fitted area is the cap.</param>
    /// <param name="target">The target image's size in pixels (at least 1x1).</param>
    /// <param name="margin">The margin both logos are fitted with (0 or more).</param>
    /// <returns>
    /// <see cref="SplashLayout.Fit"/>'s rectangle for <paramref name="logo"/> when its area is at most that of
    /// <paramref name="reference"/>'s; otherwise the largest rectangle with the same aspect ratio (each side rounded
    /// down, at least 1 pixel) whose area is at most the cap, centred. Never larger than <see cref="SplashLayout.Fit"/>'s.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">A size is less than 1x1, or <paramref name="margin"/> is negative.</exception>
    public static PixelRect Fit(PixelSize logo, PixelSize reference, PixelSize target, int margin)
    {
        PixelRect fit = SplashLayout.Fit(logo, target, margin);
        PixelRect brutal = SplashLayout.Fit(reference, target, margin);
        long cap = (long)brutal.Width * brutal.Height;

        // The longer side, searched for its largest length whose rectangle fits the cap; the shorter follows it, rounded
        // down and at least 1 pixel. The area grows with the length, and a length of 1 gives 1 x 1, which always fits.
        // A rectangle already within the cap keeps Fit's length.
        bool wide = fit.Width >= fit.Height;
        int longer = wide ? fit.Width : fit.Height;
        int shorter = wide ? fit.Height : fit.Width;
        int low = 1;
        int high = longer;
        while (low < high)
        {
            int length = low + ((high - low + 1) / 2);
            if ((long)length * Shorter(length, longer, shorter) <= cap)
            {
                low = length;
            }
            else
            {
                high = length - 1;
            }
        }

        int other = Shorter(low, longer, shorter);
        (int width, int height) = wide ? (low, other) : (other, low);
        return new PixelRect((target.Width - width) / 2, (target.Height - height) / 2, width, height);
    }

    // The shorter side for a longer side of length, in the fitted rectangle's aspect ratio: rounded down, at least 1.
    private static int Shorter(int length, int longer, int shorter) => Math.Max(1, (int)((long)shorter * length / longer));
}
