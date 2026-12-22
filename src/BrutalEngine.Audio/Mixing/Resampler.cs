using System;
using System.Runtime.CompilerServices;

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
    /// <returns>The step in 32.32 fixed point, right to one unit: the quotient is rounded as a <see cref="double"/> first.</returns>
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

    /// <summary>Plays a clip from the cursor's place on, and moves the cursor behind what it played.</summary>
    /// <remarks>
    /// A place without a fraction plays the frame itself, bit for bit, so a step of <see cref="One"/> copies the clip.
    /// </remarks>
    /// <typeparam name="TSample">The clip's samples: <see cref="short"/>, 32,768 of which are 1, or <see cref="float"/>.</typeparam>
    /// <param name="output">Whole stereo frames. A mono clip plays on both sides.</param>
    /// <param name="samples">All of the clip's samples.</param>
    /// <param name="channels">The clip's channels: 1 or 2.</param>
    /// <param name="cursor">The place in the clip.</param>
    /// <param name="step">How far the cursor moves on behind each output frame.</param>
    /// <param name="blockFrame">The place of the output's first frame in the block, by which <paramref name="step"/> counts.</param>
    /// <returns>The frames written: fewer than <paramref name="output"/> holds when the clip ended before.</returns>
    internal static int Fill<TSample>(
        Span<float> output, ReadOnlySpan<TSample> samples, int channels, ref ClipCursor cursor, StepRamp step, int blockFrame)
        where TSample : unmanaged
    {
        int right = channels - 1;
        int filled = 0;
        for (; filled < output.Length / 2 && !cursor.HasEnded; filled++)
        {
            Span<float> sides = output.Slice(filled * 2, 2);
            long frame = cursor.Frame;
            if (cursor.Fraction == 0)
            {
                sides[0] = Read(samples, frame, channels, 0);
                sides[1] = Read(samples, frame, channels, right);
            }
            else
            {
                float x = cursor.Fraction * (1f / One);
                (long before, long next, long afterNext) = cursor.Neighbours;
                for (int side = 0; side <= right; side++)
                {
                    sides[side] = Interpolate(
                        Read(samples, before, channels, side),
                        Read(samples, frame, channels, side),
                        Read(samples, next, channels, side),
                        Read(samples, afterNext, channels, side),
                        x);
                }

                sides[1] = sides[right];
            }

            cursor.Advance(step.At(blockFrame + filled));
        }

        return filled;
    }

    // BitCast doesn't box, whether the code is optimised or not.
    private static float Read<TSample>(ReadOnlySpan<TSample> samples, long frame, int channels, int channel)
        where TSample : unmanaged
    {
        if (frame < 0)
        {
            return 0f;
        }

        TSample sample = samples[(int)((frame * channels) + channel)];
        return typeof(TSample) == typeof(short)
            ? Unsafe.BitCast<TSample, short>(sample) * (1f / 32_768f)
            : Unsafe.BitCast<TSample, float>(sample);
    }
}
