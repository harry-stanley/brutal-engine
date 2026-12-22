using System;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The effects that follow a bus's level, on blocks of samples, compared with an implementation of the test's own.</summary>
public sealed class DynamicsTests
{
    /// <summary>Both ends of every setting of a compressor, at a low and a high sample rate.</summary>
    public static TheoryData<float, float, float, float, float, int> CompressorCorners
    {
        get
        {
            TheoryData<float, float, float, float, float, int> rows = [];
            for (int i = 0; i < 64; i++)
            {
                rows.Add(
                    (i & 1) == 0 ? -60f : 0f,
                    (i & 2) == 0 ? 1f : 20f,
                    (i & 4) == 0 ? 0.1f : 100f,
                    (i & 8) == 0 ? 10f : 2_000f,
                    (i & 16) == 0 ? 0f : 24f,
                    (i & 32) == 0 ? 22_050 : 192_000);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(CompressorCorners))]
    public void Noise_MatchesReference(float thresholdDb, float ratio, float attackMs, float releaseMs, float makeupDb, int sampleRate)
    {
        CompressorSettings settings = new(thresholdDb, ratio, attackMs, releaseMs, makeupDb);
        float[] bursts = Bursts(sampleRate / 2, sampleRate);
        using BusEffect compressor = Make(AudioEffectSettings.Compressor(settings), sampleRate);

        AssertClose(Reference(settings, sampleRate, bursts), BiquadEffectTests.Play(compressor, bursts));
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor, 0)]
    [InlineData(AudioEffectKind.Compressor, 1)]
    public void Channels_AreLinked(AudioEffectKind kind, int side)
    {
        // One side is loud in bursts, the other is steady and quiet: it gets the gain of the loud one.
        float[] input = [.. Bursts(9_600, 48_000).Select((sample, i) => i % 2 == side ? sample : 0.125f)];
        using BusEffect effect = Make(Typical(kind));

        float[] output = BiquadEffectTests.Play(effect, input);

        double[] gains = [.. Enumerable.Range(0, input.Length / 2).Select(t => Gain(t, 1 - side))];
        Assert.InRange(gains.Min(), 0, 0.5);
        Assert.InRange(gains.Select((gain, t) => Math.Abs(gain - Gain(t, side))).Max(), 0, 1e-6);

        double Gain(int frame, int side) => (double)output[(frame * 2) + side] / input[(frame * 2) + side];
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor, float.NaN, 0, 0)]
    [InlineData(AudioEffectKind.Compressor, float.NaN, 255, 1)]
    [InlineData(AudioEffectKind.Compressor, float.PositiveInfinity, 100, 0)]
    [InlineData(AudioEffectKind.Compressor, float.NegativeInfinity, 100, 1)]
    public void NonFinite_Recovers(AudioEffectKind kind, float bad, int frame, int side)
    {
        // The bad sample is in the second block, in the middle of a burst. It stays bad, and every other sample is the one
        // that comes out with a 0 in its place.
        int at = Mixer.BlockSamples + (frame * 2) + side;
        float[] zeroed = Bursts(8 * Mixer.BlockFrames, 48_000);
        zeroed[at] = 0f;
        float[] poisoned = [.. zeroed];
        poisoned[at] = bad;
        using BusEffect effect = Make(Typical(kind));
        using BusEffect spared = Make(Typical(kind));

        float[] output = BiquadEffectTests.Play(effect, poisoned);

        Assert.Equal(bad, output[at]);
        output[at] = 0f;
        Assert.Equal(BiquadEffectTests.Play(spared, zeroed), output);
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor)]
    public void Reset_ForgetsThePast(AudioEffectKind kind)
    {
        float[] bursts = Bursts(4 * Mixer.BlockFrames, 48_000);
        float[] quiet = [.. bursts.Select(sample => sample / 64f)];
        using BusEffect effect = Make(Typical(kind));
        using BusEffect fresh = Make(Typical(kind));
        _ = BiquadEffectTests.Play(effect, bursts);

        effect.Reset();

        Assert.Equal(BiquadEffectTests.Play(fresh, quiet), BiquadEffectTests.Play(effect, quiet));
    }

    /// <summary>Makes an effect with its settings.</summary>
    internal static BusEffect Make(AudioEffectSettings settings, int sampleRate = 48_000)
    {
        CompressorEffect effect = new(sampleRate);
        effect.Configure(settings);
        return effect;
    }

    /// <summary>Settings that turn the bursts down by more than half.</summary>
    private static AudioEffectSettings Typical(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(new(-18f, 8f, 1f, 50f, 0f)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>
    /// Whole blocks of noise, at least as many frames as asked for: up to 4 for 20 ms of every 100, starting with one of
    /// these bursts, and up to 0.01 between them.
    /// </summary>
    internal static float[] Bursts(int frames, int sampleRate)
    {
        float[] samples = BiquadEffectTests.Noise((frames + Mixer.BlockFrames - 1) / Mixer.BlockFrames);
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] *= i / 2 % (sampleRate / 10) < sampleRate / 50 ? 4f : 0.01f;
        }

        return samples;
    }

    /// <summary>Checks that no sample is off by more than 1e-5.</summary>
    internal static void AssertClose(double[] expected, float[] actual) =>
        Assert.InRange(expected.Zip(actual, (reference, sample) => Math.Abs(reference - sample)).Max(), 0, 1e-5);

    // The issue's formulas, in double: how far the level is above the threshold, what that takes off, one step towards it.
    private static double[] Reference(CompressorSettings settings, int sampleRate, float[] input)
    {
        double[] output = new double[input.Length];
        double r = 0;
        for (int i = 0; i < input.Length; i += 2)
        {
            double peak = Math.Max(Math.Abs((double)input[i]), Math.Abs((double)input[i + 1]));
            double wanted = Math.Max(0, 20 * Math.Log10(peak) - settings.ThresholdDb) * (settings.Ratio - 1.0) / settings.Ratio;
            double seconds = (r < wanted ? settings.AttackMs : settings.ReleaseMs) / 1_000.0;
            r += (wanted - r) * (1 - Math.Exp(-1 / (seconds * sampleRate)));
            output[i] = input[i] * Math.Pow(10, settings.MakeupDb / 20.0) / Math.Pow(10, r / 20);
            output[i + 1] = input[i + 1] * Math.Pow(10, settings.MakeupDb / 20.0) / Math.Pow(10, r / 20);
        }

        return output;
    }
}
