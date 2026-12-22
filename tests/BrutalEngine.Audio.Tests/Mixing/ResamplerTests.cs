using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Mixing;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The resampler on arrays of samples, without a mixer, compared with an implementation in <see cref="double"/>.</summary>
public sealed class ResamplerTests
{
    private const ulong One = 1UL << 32;

    [Fact]
    public void Interpolate_MatchesDouble() =>
        Gen.Select(Gen.Float[-1f, 1f].Array[4], Gen.Float[0f, 1f]).Sample(
            (y, x) =>
            {
                Assert.Equal(Hermite(y[0], y[1], y[2], y[3], x), Resampler.Interpolate(y[0], y[1], y[2], y[3], x), 1e-6);
                Assert.Equal(y[1], Resampler.Interpolate(y[0], y[1], y[2], y[3], 0f));
            },
            iter: 100_000);

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(3f, -2f)]
    [InlineData(-1f, 0.25f)]
    [InlineData(0.5f, 0f)]
    public void Interpolate_FollowsALine(float start, float slope)
    {
        // These numbers and all that is made of them fit a float, so the line is met exactly.
        foreach (float x in (float[])[0f, 0.25f, 0.5f, 0.875f, 1f])
        {
            float[] y = [.. Enumerable.Range(0, 4).Select(i => start + (slope * i))];

            Assert.Equal(start + (slope * (1f + x)), Resampler.Interpolate(y[0], y[1], y[2], y[3], x));
        }
    }

    // Each step is the quotient, written out with whole numbers and rounded. A clip of 10 frames ends when the place reaches
    // 10, so it has 10 / step frames, rounded up.
    [Theory]
    [InlineData(192_000, 22_050, 4f, 149_593_418_745UL, 1)]
    [InlineData(8_000, 192_000, 0.25f, 44_739_243UL, 960)]
    [InlineData(8_000, 22_050, 4f, 6_233_059_114UL, 7)]
    [InlineData(192_000, 192_000, 0.25f, 1_073_741_824UL, 40)]
    [InlineData(44_100, 48_000, 1f, 3_946_001_203UL, 11)]
    [InlineData(44_100, 192_000, 0.25f, 246_625_075UL, 175)]
    [InlineData(48_000, 48_000, 1f, One, 10)]
    public void Steps_AtTheExtremes(int sourceRate, int mixRate, float pitch, ulong step, int frames)
    {
        Assert.Equal(step, Resampler.Step(sourceRate, mixRate, pitch));
        ClipCursor cursor = new(10, 0, 0, 0);

        Assert.Equal(frames * 2, Play(new float[10], 1, ref cursor, step, 1_000).Length);
        Assert.True(cursor.HasEnded);
    }

    [Theory]
    [InlineData(24_000, 20)]
    [InlineData(48_000, 10)]
    [InlineData(96_000, 5)]
    public void Rates_GiveTheExpectedFrames(int sourceRate, int frames)
    {
        // Frame f holds f + 1, a line, which is met exactly up to where the silence behind the clip begins to count.
        ClipCursor cursor = new(10, 0, 0, 0);
        float[] samples = Play([1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f, 10f], 1, ref cursor, Resampler.Step(sourceRate, 48_000, 1f), 1_000);

        Assert.Equal(frames * 2, samples.Length);
        for (int t = 0; t * sourceRate <= 8 * 48_000; t++)
        {
            float expected = 1f + (t * (sourceRate / 48_000f));
            Assert.Equal((expected, expected), (samples[t * 2], samples[(t * 2) + 1]));
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void Formats_MatchReference(int channels, bool shorts)
    {
        // Two sides that have nothing to do with each other, at a step below 1 and at one above it.
        float[] clip = Noise(400);
        foreach (ulong step in (ulong[])[Resampler.Step(44_100, 48_000, 0.7f), Resampler.Step(44_100, 48_000, 1.3f)])
        {
            ClipCursor cursor = new(400 / channels, 0, 0, 0);
            float[] samples = shorts
                ? Play([.. clip.Select(sample => (short)(sample * 32_768f))], channels, ref cursor, step, 1_000)
                : Play(clip, channels, ref cursor, step, 1_000);

            AssertMatches(clip, channels, 0, step, samples);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void StepOne_Copies(int channels)
    {
        // Through the polynomial, the sign of -0 and the largest numbers would be lost.
        float[] floats = [1f, -0f, float.MaxValue, float.MinValue, float.Epsilon, -0.1f];
        short[] shorts = [short.MinValue, -1, 0, 1, 12_345, short.MaxValue];
        ClipCursor cursor = new(6 / channels, 0, 0, 0);
        AssertCopied(floats, Play(floats, channels, ref cursor, One, 10));
        cursor = new ClipCursor(6 / channels, 0, 0, 0);
        AssertCopied([.. shorts.Select(sample => sample / 32_768f)], Play(shorts, channels, ref cursor, One, 10));

        void AssertCopied(float[] expected, float[] actual)
        {
            // A mono sample plays on both sides.
            IEnumerable<float> sides = channels == 1 ? expected.SelectMany(sample => (float[])[sample, sample]) : expected;
            Assert.Equal(sides.Select(BitConverter.SingleToUInt32Bits), actual.Select(BitConverter.SingleToUInt32Bits));
        }
    }

    [Fact]
    public void StepOne_WithAFraction_Interpolates()
    {
        float[] clip = Noise(200);
        ClipCursor cursor = new(100, 0, 0, 0);
        cursor.Advance(One / 4);
        float[] samples = Play(clip, 2, ref cursor, One, 50);
        AssertMatches(clip, 2, One / 4, One, samples, 50);

        // The rest of the way to the next frame ends that.
        cursor.Advance(One / 4 * 3);
        Assert.Equal(clip[102..], Play(clip, 2, ref cursor, One, 100));
    }

    // Every sample of the clip is 1, and the step is half a frame, so the numbers can be worked out by hand: a neighbour that
    // is silent changes the sample next to it by 1/16, and the way down behind the last frame passes one half.
    [Theory]
    [InlineData(200, 0, new[] { 1f, 1.0625f, 1f, 1f, 1f, 1f })]
    [InlineData(200, 100, new[] { 1f, 1f, 1f, 1f, 1f, 1f })]
    [InlineData(200, 197, new[] { 1f, 1f, 1f, 1.0625f, 1f, 0.5f })]
    [InlineData(2, 1, new[] { 1f, 0.5f })]
    [InlineData(1, 0, new[] { 1f, 0.5625f })]
    public void Edges_ReadSilenceOrNeighbours(int frames, int start, float[] expected)
    {
        ClipCursor cursor = new(frames, start, 0, 0);
        float[] samples = Play([.. Enumerable.Repeat(1f, frames)], 1, ref cursor, One / 2, 6);

        Assert.Equal(expected, samples.Where((_, i) => i % 2 == 0));
    }

    [Theory]
    [InlineData(1, 0.3)]
    [InlineData(1, 1.5)]
    [InlineData(1, 35)]
    [InlineData(2, 0.3)]
    [InlineData(2, 1.5)]
    [InlineData(2, 35)]
    [InlineData(3, 0.3)]
    [InlineData(3, 1.5)]
    [InlineData(3, 35)]
    [InlineData(1_000, 0.3)]
    [InlineData(1_000, 1.5)]
    [InlineData(1_000, 35)]
    public void Loops_MatchTheWrittenOutClip(int loopFrames, double stepFrames)
    {
        // The loop is the end of the clip, behind 5 frames that play once.
        ulong step = (ulong)(stepFrames * One);
        int loops = loopFrames == 1_000 ? 4 : 2_000;
        float[] clip = Noise((5 + loopFrames) * 2);
        float[] written = [.. clip, .. Enumerable.Repeat(clip[10..], loops).SelectMany(loop => loop)];
        ClipCursor whole = new(written.Length / 2, 2, 0, 0);
        float[] expected = Play(written, 2, ref whole, step, 50_000);
        AssertMatches(written, 2, 2 * One, step, expected);

        ClipCursor cursor = new(5 + loopFrames, 2, 5, loops);
        Assert.Equal(expected, Play(clip, 2, ref cursor, step, 50_000));
        Assert.True(cursor.HasEnded);

        // Without an end the start is the same, and it goes on for as long as it's asked to.
        ClipCursor endless = new(5 + loopFrames, 2, 5, -1);
        float[] first = Play(clip, 2, ref endless, step, expected.Length / 4);
        Assert.Equal(expected[..first.Length], first);
        Assert.Equal(100_000, Play(clip, 2, ref endless, step, 50_000).Length);
    }

    [Fact]
    public void Fill_InPieces_IsTheSame()
    {
        float[] clip = Noise(60);
        ulong step = Resampler.Step(44_100, 48_000, 1.1f);
        ClipCursor whole = new(30, 0, 10, 20);
        ClipCursor cursor = whole;
        float[] expected = Play(clip, 2, ref whole, step, 1_000);
        List<float> samples = [];
        for (int piece = 0; piece < 1_000 && !cursor.HasEnded; piece++)
        {
            samples.AddRange(Play(clip, 2, ref cursor, step, piece * 3 % 7));
        }

        Assert.Equal(expected, samples);
        Assert.Equal(whole.Position, cursor.Position);
        Assert.Empty(Play(clip, 2, ref cursor, step, 10));
    }

    [Fact]
    public void Fill_DoesNotAllocate()
    {
        // Both formats, with whole frames and with fractions, over the joints of a loop, and a long way at once.
        float[] output = new float[512];
        float[] floats = Noise(200);
        short[] shorts = new short[200];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int filled = Run(10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        filled += Run(1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(1_010 * 4 * 256, filled);

        int Run(int count)
        {
            int filled = 0;
            for (int i = 0; i < count; i++)
            {
                ClipCursor cursor = new(100, 0, 50, -1);
                filled += Resampler.Fill<float>(output, floats, 2, ref cursor, new StepRamp(One), 0);
                filled += Resampler.Fill<short>(output, shorts, 2, ref cursor, new StepRamp(One, 2 * One), 0);
                filled += Resampler.Fill<float>(output, floats, 2, ref cursor, new StepRamp(Resampler.Step(44_100, 48_000, 1f)), 0);
                cursor.Advance((UInt128)long.MaxValue * One);
                filled += Resampler.Fill<short>(output, shorts, 2, ref cursor, new StepRamp(Resampler.Step(44_100, 48_000, 2f)), 0);
            }

            return filled;
        }
    }

    /// <summary>
    /// The polynomial as its definition has it, between <paramref name="b"/> and <paramref name="c"/>: the cubic that meets
    /// both, with the slope that the neighbours of each one have between them.
    /// </summary>
    internal static double Hermite(double a, double b, double c, double d, double x)
    {
        double slopeB = (c - a) / 2.0;
        double slopeC = (d - b) / 2.0;
        double square = x * x;
        double cube = square * x;
        return (((2.0 * cube) - (3.0 * square) + 1.0) * b) + ((cube - (2.0 * square) + x) * slopeB)
            + (((3.0 * square) - (2.0 * cube)) * c) + ((cube - square) * slopeC);
    }

    /// <summary>What a clip without a loop plays at a place: silence around it, and the polynomial in it.</summary>
    /// <param name="clip">The clip's samples.</param>
    /// <param name="channels">Its channels.</param>
    /// <param name="side">0 for left, 1 for right.</param>
    /// <param name="place">The place in 32.32 fixed point.</param>
    internal static double Reference(float[] clip, int channels, int side, ulong place)
    {
        long frame = (long)(place >> 32);
        return Hermite(At(frame - 1), At(frame), At(frame + 1), At(frame + 2), (place & (One - 1)) / 4_294_967_296.0);

        double At(long frame) => frame < 0 || frame >= clip.Length / channels ? 0.0 : clip[(frame * channels) + (side % channels)];
    }

    private static void AssertMatches(float[] clip, int channels, ulong start, ulong step, float[] samples, int most = int.MaxValue)
    {
        ulong end = (ulong)(clip.Length / channels) << 32;
        int frames = 0;
        for (ulong place = start; place < end && frames < most; place += step, frames++)
        {
            Assert.Equal(Reference(clip, channels, 0, place), samples[frames * 2], 1e-6);
            Assert.Equal(Reference(clip, channels, 1, place), samples[(frames * 2) + 1], 1e-6);
        }

        Assert.Equal(frames * 2, samples.Length);
    }

    // Plays up to a number of frames, and returns the samples it got. The rest of the output must be left alone.
    private static float[] Play<TSample>(TSample[] clip, int channels, ref ClipCursor cursor, ulong step, int frames)
        where TSample : unmanaged
    {
        float[] output = new float[frames * 2];
        Array.Fill(output, float.NaN);
        int filled = Resampler.Fill<TSample>(output, clip, channels, ref cursor, new StepRamp(step), 0);
        Assert.DoesNotContain(output[..(filled * 2)], float.IsNaN);
        Assert.All(output[(filled * 2)..], sample => Assert.Equal(float.NaN, sample));
        return output[..(filled * 2)];
    }

    /// <summary>Numbers from -1 to 1 without a pattern, each of which an <c>Int16</c> sample holds exactly.</summary>
    internal static float[] Noise(int samples) => [.. Enumerable.Range(1, samples).Select(i => ((i * 7_919 % 2_003) - 1_001) / 1_024f)];
}
