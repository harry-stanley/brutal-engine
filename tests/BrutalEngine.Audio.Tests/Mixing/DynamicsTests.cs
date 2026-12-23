using System;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The effects that follow a bus's level, on blocks of samples, compared with an implementation of the test's own.</summary>
public sealed class DynamicsTests
{
    /// <summary>All combinations of both ends of every setting (<see cref="Corner"/>), at a low and a high sample rate.</summary>
    public static TheoryData<AudioEffectKind, int, int> Corners
    {
        get
        {
            TheoryData<AudioEffectKind, int, int> rows = [];
            foreach (int sampleRate in (int[])[22_050, 192_000])
            {
                rows.AddRange([.. Enumerable.Range(0, 32).Select(corner => (AudioEffectKind.Compressor, corner, sampleRate))]);
                rows.AddRange([.. Enumerable.Range(0, 4).Select(corner => (AudioEffectKind.Limiter, corner, sampleRate))]);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(Corners))]
    public void Noise_MatchesReference(AudioEffectKind kind, int corner, int sampleRate)
    {
        AudioEffectSettings settings = Corner(kind, corner);
        float[] bursts = Bursts(sampleRate / 2, sampleRate);
        using BusEffect effect = Make(settings, sampleRate);

        AssertClose(
            kind == AudioEffectKind.Compressor
                ? Reference(settings.CompressorParameters, sampleRate, bursts)
                : Reference(settings.LimiterParameters, sampleRate, bursts),
            BiquadEffectTests.Play(effect, bursts));
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor, 0)]
    [InlineData(AudioEffectKind.Compressor, 1)]
    [InlineData(AudioEffectKind.Limiter, 0)]
    [InlineData(AudioEffectKind.Limiter, 1)]
    public void Channels_AreLinked(AudioEffectKind kind, int side)
    {
        // One side is loud in bursts, the other is steady and quiet: it gets the gain of the loud one.
        float[] input = [.. Bursts(9_600, 48_000).Select((sample, i) => i % 2 == side ? sample : 0.125f)];
        using BusEffect effect = Make(Typical(kind));

        float[] output = BiquadEffectTests.Play(effect, input);

        double[] gains = [.. Enumerable.Range(0, (input.Length - Delay(kind)) / 2).Select(t => Gain(t, 1 - side))];
        Assert.InRange(gains.Min(), 0, 0.5);
        Assert.InRange(gains.Select((gain, t) => Math.Abs(gain - Gain(t, side))).Max(), 0, 1e-6);

        double Gain(int frame, int side) => (double)output[(frame * 2) + side + Delay(kind)] / input[(frame * 2) + side];
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor, float.NaN, 0, 0)]
    [InlineData(AudioEffectKind.Compressor, float.NaN, 255, 1)]
    [InlineData(AudioEffectKind.Compressor, float.PositiveInfinity, 100, 0)]
    [InlineData(AudioEffectKind.Compressor, float.NegativeInfinity, 100, 1)]
    [InlineData(AudioEffectKind.Compressor, float.NaN, 100, 2)]
    [InlineData(AudioEffectKind.Limiter, float.NaN, 0, 0)]
    [InlineData(AudioEffectKind.Limiter, float.NaN, 255, 1)]
    [InlineData(AudioEffectKind.Limiter, float.PositiveInfinity, 100, 0)]
    [InlineData(AudioEffectKind.Limiter, float.NegativeInfinity, 100, 1)]
    [InlineData(AudioEffectKind.Limiter, float.NaN, 100, 2)]
    public void NonFinite_Recovers(AudioEffectKind kind, float bad, int frame, int side)
    {
        // The bad sample is in the second block, in the middle of a burst; side 2 stands for one on both sides of the frame. It
        // stays bad, and every other sample is the one that comes out with a 0 in its place.
        int count = side == 2 ? 2 : 1;
        int at = Mixer.BlockSamples + (frame * 2) + (side % 2);
        float[] zeroed = Bursts(8 * Mixer.BlockFrames, 48_000);
        zeroed.AsSpan(at, count).Clear();
        float[] poisoned = [.. zeroed];
        poisoned.AsSpan(at, count).Fill(bad);
        using BusEffect effect = Make(Typical(kind));
        using BusEffect spared = Make(Typical(kind));

        float[] output = BiquadEffectTests.Play(effect, poisoned);

        Assert.All(output[(at + Delay(kind))..(at + Delay(kind) + count)], sample => Assert.Equal(bad, sample));
        output.AsSpan(at + Delay(kind), count).Clear();
        Assert.Equal(BiquadEffectTests.Play(spared, zeroed), output);
    }

    [Theory]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    public void Reset_ForgetsThePast(AudioEffectKind kind)
    {
        // Three blocks end in the middle of the first burst.
        float[] bursts = Bursts(3 * Mixer.BlockFrames, 48_000);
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
        BusEffect effect = settings.Kind == AudioEffectKind.Compressor ? new CompressorEffect(sampleRate) : new LimiterEffect(sampleRate, new HeapAllocator());
        effect.Configure(settings);
        return effect;
    }

    /// <summary>Settings that turn the bursts down by more than half.</summary>
    private static AudioEffectSettings Typical(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.Compressor => AudioEffectSettings.Compressor(new(-18f, 8f, 1f, 50f, 0f)),
        _ => AudioEffectSettings.Limiter(new(-6f, 50f)),
    };

    /// <summary>Settings at the ends of their ranges: each bit of the number picks one end of one setting.</summary>
    private static AudioEffectSettings Corner(AudioEffectKind kind, int corner)
    {
        return kind == AudioEffectKind.Compressor
            ? AudioEffectSettings.Compressor(new(End(0, -60f, 0f), End(1, 1f, 20f), End(2, 0.1f, 100f), End(3, 10f, 2_000f), End(4, 0f, 24f)))
            : AudioEffectSettings.Limiter(new(End(0, -12f, 0f), End(1, 10f, 1_000f)));

        float End(int bit, float low, float high) => ((corner >> bit) & 1) == 0 ? low : high;
    }

    /// <summary>How many samples later an effect plays what it gets at 48,000 Hz: a limiter 48 frames.</summary>
    private static int Delay(AudioEffectKind kind) => kind == AudioEffectKind.Limiter ? 96 : 0;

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

    // The same for the limiter: it looks at every frame of the window for each frame.
    private static double[] Reference(LimiterSettings settings, int sampleRate, float[] input)
    {
        int delay = (int)Math.Round(sampleRate / 1_000.0);
        double ceiling = Math.Pow(10, settings.CeilingDb / 20.0);
        double[] output = new double[input.Length];
        double gain = 1;
        for (int t = 0; t < input.Length / 2; t++)
        {
            double loudest = 0;
            foreach (float sample in input.AsSpan((Math.Max(0, t - delay) * 2)..((t * 2) + 2)))
            {
                loudest = Math.Max(loudest, Math.Abs((double)sample));
            }

            double wanted = loudest > ceiling ? ceiling / loudest : 1;
            gain = wanted <= gain ? wanted : gain + ((wanted - gain) * (1 - Math.Exp(-1_000.0 / ((double)settings.ReleaseMs * sampleRate))));
            if (t >= delay)
            {
                output[t * 2] = input[(t - delay) * 2] * gain;
                output[(t * 2) + 1] = input[((t - delay) * 2) + 1] * gain;
            }
        }

        return output;
    }
}
