using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The filters on blocks of samples, without a mixer, compared with an implementation of the test's own.</summary>
public sealed class BiquadEffectTests
{
    public static MatrixTheoryData<AudioEffectKind, int, float, float> Filters { get; } = new(
        [AudioEffectKind.LowPass, AudioEffectKind.HighPass],
        [22_050, 48_000, 192_000],
        [10f, 1_000f, 20_000f],
        [0.1f, 0.7071f, 10f]);

    [Fact]
    public void Coefficients_MatchLiterals()
    {
        // Computed outside the engine for a Q of exactly 0.7071. No float is, so a filter's own are 6e-9 off these.
        (double b0, double b1, double a1, double a2) = BiquadEffect.Coefficients(AudioEffectKind.LowPass, 1_000, 0.7071, 48_000);
        (double highB0, double highB1, double highA1, double highA2) = BiquadEffect.Coefficients(AudioEffectKind.HighPass, 1_000, 0.7071, 48_000);

        Assert.Equal(0.003916123487156, b0, 1e-12);
        Assert.Equal(2 * 0.003916123487156, b1, 1e-12);
        Assert.Equal(-1.815339611662529, a1, 1e-12);
        Assert.Equal(0.831004105611155, a2, 1e-12);
        Assert.Equal(0.911585929318421, highB0, 1e-12);
        Assert.Equal(-2 * 0.911585929318421, highB1, 1e-12);
        Assert.Equal((a1, a2), (highA1, highA2));
    }

    [Theory]
    [MemberData(nameof(Filters))]
    public void Noise_MatchesReference(AudioEffectKind kind, int sampleRate, float cutoff, float q)
    {
        float[] noise = Noise(blocks: 188);
        using BiquadEffect filter = Filter(kind, cutoff, q, sampleRate);

        float[] output = Play(filter, noise);

        double[] expected = Reference(kind, cutoff, q, sampleRate, noise);
        Assert.True(expected.Max() > 1e-4, "The filter leaves nothing to compare.");
        Assert.InRange(output.Zip(expected, (actual, reference) => Math.Abs(actual - reference)).Max(), 0, 1e-6);
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    public void Cutoff_IsClampedToTheRate(AudioEffectKind kind)
    {
        float[] noise = Noise(blocks: 8);
        using BiquadEffect above = Filter(kind, 20_000f, 2f, 22_050);
        using BiquadEffect at = Filter(kind, 9_922.5f, 2f, 22_050);
        using BiquadEffect below = Filter(kind, 9_900f, 2f, 22_050);

        float[] output = Play(above, noise);

        Assert.Equal(Play(at, noise), output);
        Assert.NotEqual(Play(below, noise), output);
    }

    [Theory]
    [InlineData(10f, 0.7071f, -3.01)]
    [InlineData(1_000f, 0.7071f, -3.01)]
    [InlineData(10f, 2f, 6.02)]
    [InlineData(1_000f, 2f, 6.02)]
    [InlineData(12_000f, 2f, 6.02)]
    public void Response_AtCutoffAndDc(float cutoff, float q, double gainDb)
    {
        // A sine at the cutoff on the left and a constant on the right, for two seconds. The slowest of these filters settles
        // to 1e-6 within the first one; the second one holds whole periods of every sine.
        float[] input = new float[2 * 96_000];
        for (int t = 0; t < 96_000; t++)
        {
            input[2 * t] = (float)Math.Sin(Math.Tau * cutoff * t / 48_000);
            input[(2 * t) + 1] = 1f;
        }

        using BiquadEffect low = Filter(AudioEffectKind.LowPass, cutoff, q);
        using BiquadEffect high = Filter(AudioEffectKind.HighPass, cutoff, q);
        float[] settledLow = Play(low, input)[96_000..];
        float[] settledHigh = Play(high, input)[96_000..];

        Assert.Equal(gainDb, Gain(settledLow), 0.01);
        Assert.Equal(gainDb, Gain(settledHigh), 0.01);
        Assert.InRange(Side(settledLow, 1).Max(sample => Math.Abs(sample - 1f)), 0f, 1e-6f);
        Assert.InRange(Side(settledHigh, 1).Max(Math.Abs), 0f, 1e-6f);

        double Gain(float[] settled) => 20 * Math.Log10(Loudness(Side(settled, 0)) / Loudness(Side(input[96_000..], 0)));
        static double Loudness(IEnumerable<float> samples) => Math.Sqrt(samples.Average(sample => (double)sample * sample));
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass, 0)]
    [InlineData(AudioEffectKind.LowPass, 1)]
    [InlineData(AudioEffectKind.HighPass, 0)]
    [InlineData(AudioEffectKind.HighPass, 1)]
    public void Channels_AreIndependent(AudioEffectKind kind, int side)
    {
        float[] noise = Noise(blocks: 8);
        float[] oneSided = [.. noise.Select((sample, i) => i % 2 == side ? sample : 0f)];
        using BiquadEffect both = Filter(kind, 1_000f, 2f);
        using BiquadEffect one = Filter(kind, 1_000f, 2f);

        float[] output = Play(one, oneSided);

        Assert.Equal(Side(Play(both, noise), side), Side(output, side));
        Assert.All(Side(output, 1 - side), sample => Assert.Equal(0f, sample));
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    public void Silence_ReachesZero(AudioEffectKind kind)
    {
        // Two seconds of silence behind a loud sound. The first frame of a silent block is what the filter kept of the block
        // before: never less than 1e-30 unless it's 0, and not much more before it is.
        using BiquadEffect filter = Filter(kind, 1_000f, 10f);
        _ = Play(filter, [.. Noise(blocks: 16).Select(sample => sample * 1_000f)]);

        float[] output = Play(filter, new float[375 * Mixer.BlockSamples]);

        float[] kept = [.. output.Where((_, i) => i % Mixer.BlockSamples < 2 && output[i] != 0f).Select(Math.Abs)];
        Assert.InRange(kept.Min(), 1e-30f, 1e-28f);
        Assert.All(output[^Mixer.BlockSamples..], sample => Assert.Equal(0f, sample));
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass, float.NaN, 0, 0)]
    [InlineData(AudioEffectKind.HighPass, float.NaN, 255, 1)]
    [InlineData(AudioEffectKind.LowPass, float.PositiveInfinity, 255, 0)]
    [InlineData(AudioEffectKind.LowPass, float.PositiveInfinity, 255, 1)]
    [InlineData(AudioEffectKind.HighPass, float.NegativeInfinity, 100, 0)]
    public void NonFinite_Recovers(AudioEffectKind kind, float bad, int frame, int side)
    {
        // Only one channel gets the bad sample. From the next block on it sounds like a new filter's, and the other one as if
        // nothing had happened. In frame 255 nothing comes behind the sample that could spread it through the state.
        float[] noise = Noise(blocks: 3);
        float[] poisoned = [.. noise];
        poisoned[Mixer.BlockSamples + (frame * 2) + side] = bad;
        using BiquadEffect filter = Filter(kind, 1_000f, 2f);
        using BiquadEffect spared = Filter(kind, 1_000f, 2f);
        using BiquadEffect fresh = Filter(kind, 1_000f, 2f);

        float[] output = Play(filter, poisoned);

        Assert.False(float.IsFinite(output[(2 * Mixer.BlockSamples) - 2 + side]));
        Assert.Equal(Side(Play(fresh, noise[(2 * Mixer.BlockSamples)..]), side), Side(output[(2 * Mixer.BlockSamples)..], side));
        Assert.Equal(Side(Play(spared, noise), 1 - side), Side(output, 1 - side));
    }

    [Fact]
    public void Reset_ForgetsThePast()
    {
        float[] noise = Noise(blocks: 2);
        using BiquadEffect filter = Filter(AudioEffectKind.LowPass, 1_000f, 2f);
        using BiquadEffect fresh = Filter(AudioEffectKind.LowPass, 1_000f, 2f);
        _ = Play(filter, noise);

        filter.Reset();

        Assert.Equal(Play(fresh, noise), Play(filter, noise));
    }

    [Fact]
    public void Configure_BetweenBlocks_KeepsThePast()
    {
        float[] noise = Noise(blocks: 4);
        using BiquadEffect filter = Filter(AudioEffectKind.LowPass, 1_000f, 2f);
        using BiquadEffect undisturbed = Filter(AudioEffectKind.LowPass, 1_000f, 2f);
        float[] before = Play(filter, noise[..(2 * Mixer.BlockSamples)]);

        filter.Configure(AudioEffectSettings.LowPass(new(1_000f, 2f)));

        float[] after = Play(filter, noise[(2 * Mixer.BlockSamples)..]);
        Assert.Equal(Play(undisturbed, noise), before.Concat(after));
    }

    /// <summary>Makes a filter with its settings.</summary>
    internal static BiquadEffect Filter(AudioEffectKind kind, float cutoff, float q, int sampleRate = 48_000)
    {
        BiquadEffect filter = new(sampleRate);
        FilterSettings settings = new(cutoff, q);
        filter.Configure(kind == AudioEffectKind.LowPass ? AudioEffectSettings.LowPass(settings) : AudioEffectSettings.HighPass(settings));
        return filter;
    }

    /// <summary>What an effect makes of whole blocks of samples.</summary>
    internal static float[] Play(BusEffect effect, float[] samples)
    {
        float[] output = [.. samples];
        for (int i = 0; i < output.Length; i += Mixer.BlockSamples)
        {
            effect.Process(output.AsSpan(i, Mixer.BlockSamples));
        }

        return output;
    }

    /// <summary>White noise from -1 to 1, the same in every run.</summary>
    internal static float[] Noise(int blocks)
    {
        Random random = new(847);
        return [.. Enumerable.Range(0, blocks * Mixer.BlockSamples).Select(_ => (random.NextSingle() * 2f) - 1f)];
    }

    private static IEnumerable<float> Side(IEnumerable<float> samples, int side) => samples.Where((_, i) => i % 2 == side);

    // The cookbook's formulas and its direct form I, which keeps the last two inputs and outputs of each channel.
    private static double[] Reference(AudioEffectKind kind, double cutoff, double q, int sampleRate, float[] input)
    {
        double w0 = 2 * Math.PI * Math.Min(cutoff, 0.45 * sampleRate) / sampleRate;
        double alpha = Math.Sin(w0) / (2 * q);
        double[] a = [1 + alpha, -2 * Math.Cos(w0), 1 - alpha];
        double[] b = kind == AudioEffectKind.LowPass
            ? [(1 - Math.Cos(w0)) / 2, 1 - Math.Cos(w0), (1 - Math.Cos(w0)) / 2]
            : [(1 + Math.Cos(w0)) / 2, -(1 + Math.Cos(w0)), (1 + Math.Cos(w0)) / 2];
        double[] output = new double[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            double sum = b[0] * input[i];
            for (int back = 1; back <= 2 && i >= back * 2; back++)
            {
                sum += (b[back] * input[i - (back * 2)]) - (a[back] * output[i - (back * 2)]);
            }

            output[i] = sum / a[0];
        }

        return output;
    }
}
