using System;

namespace BrutalEngine.Audio.Mixing;

/// <summary>
/// Plays a clip's samples at another speed: steps through its frames in 32.32 fixed point and interpolates between them
/// (docs/design/audio.md section 3, "Resampling").
/// </summary>
/// <remarks>
/// The same input gives the same samples on every OS: places are whole numbers, and the rest is additions and
/// multiplications of <see cref="float"/>. There is no anti-alias filter, so a step above 1 aliases. No member allocates.
/// </remarks>
internal static class Resampler
{
    /// <summary>One frame in 32.32 fixed point.</summary>
    internal const ulong One = 1UL << 32;

    /// <summary>Works out the distance in the clip between two output frames.</summary>
    /// <param name="sourceRate">The clip's frames per second.</param>
    /// <param name="mixRate">The output's frames per second.</param>
    /// <param name="pitch">The speed as a factor.</param>
    /// <returns>The step in 32.32 fixed point, rounded to the nearest unit.</returns>
    internal static ulong Step(int sourceRate, int mixRate, float pitch) =>
        (ulong)Math.Round((double)sourceRate / mixRate * pitch * One, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Interpolates between the middle two of four samples in a row, with the 4-point, third-order Hermite polynomial.
    /// </summary>
    /// <param name="y0">The sample before the two.</param>
    /// <param name="y1">The first of the two.</param>
    /// <param name="y2">The second of the two.</param>
    /// <param name="y3">The sample behind the two.</param>
    /// <param name="x">The way from <paramref name="y1"/> to <paramref name="y2"/>, from 0 to 1.</param>
    internal static float Interpolate(float y0, float y1, float y2, float y3, float x)
    {
        // The note's c2, y0 - 2.5 y1 + 2 y2 - 0.5 y3, from the other two: that way half as much is lost to rounding.
        float c1 = (y2 - y0) * 0.5f;
        float c3 = ((y3 - y0) * 0.5f) + (1.5f * (y1 - y2));
        float c2 = y0 - y1 + c1 - c3;
        return (((((c3 * x) + c2) * x) + c1) * x) + y1;
    }
}
