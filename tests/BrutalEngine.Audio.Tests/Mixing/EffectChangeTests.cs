using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// Other settings for an effect between two blocks: it moves to them within the next block, without a click. That the same
/// settings change nothing is in the tests of each effect.
/// </summary>
public sealed class EffectChangeTests
{
    [Theory]
    [InlineData(AudioEffectKind.LowPass, 1_000f, 20_000f)]
    [InlineData(AudioEffectKind.LowPass, 20_000f, 1_000f)]
    [InlineData(AudioEffectKind.LowPass, 20_000f, 200f)]
    [InlineData(AudioEffectKind.LowPass, 200f, 20_000f)]
    [InlineData(AudioEffectKind.LowPass, 20_000f, 20f)]
    [InlineData(AudioEffectKind.LowPass, 20f, 20_000f)]
    [InlineData(AudioEffectKind.HighPass, 1_000f, 20_000f)]
    [InlineData(AudioEffectKind.HighPass, 20_000f, 1_000f)]
    [InlineData(AudioEffectKind.HighPass, 20_000f, 200f)]
    [InlineData(AudioEffectKind.HighPass, 200f, 20_000f)]
    [InlineData(AudioEffectKind.HighPass, 20_000f, 20f)]
    [InlineData(AudioEffectKind.HighPass, 20f, 20_000f)]
    public void FilterJump_DoesNotBurst(AudioEffectKind kind, float from, float to)
    {
        // Two signals at a time, one on each side: a steady 1, which is 0 Hz here, and sines at full scale. At this Q no
        // settled filter is louder than its input, so the bound is 1.6 times full scale.
        foreach ((double left, double right) in ((double, double)[])[(0, 50), (440, 5_000), (15_000, 23_000)])
        {
            float[] input = [.. Enumerable.Range(0, 48 * Mixer.BlockSamples).Select(i => Signal(i % 2 == 0 ? left : right, i / 2))];

            float[] after = PlayChange(Filter(kind, from, 0.7071f), Filter(kind, to, 0.7071f), input, change: 32);

            Assert.DoesNotContain(after, sample => !(Math.Abs(sample) <= 1.6f));
        }

        static float Signal(double hertz, int frame) => hertz == 0 ? 1f : (float)Math.Sin(Math.Tau * hertz * frame / 48_000);
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass, 22_050)]
    [InlineData(AudioEffectKind.LowPass, 48_000)]
    [InlineData(AudioEffectKind.HighPass, 22_050)]
    [InlineData(AudioEffectKind.HighPass, 48_000)]
    public void FilterSweep_MatchesReference(AudioEffectKind kind, int sampleRate)
    {
        // Settings from their whole ranges. Of four blocks, one gets two new ones, one only a new Q, one only a new cutoff, and one
        // the same again. Before each block the filter first gets others, which must not count.
        const int Blocks = 200;
        Random random = new(950);
        List<FilterSettings> settings = [Any()];
        while (settings.Count < Blocks)
        {
            FilterSettings next = Any();
            settings.Add((settings.Count % 4) switch
            {
                0 => next,
                1 => next with { CutoffHz = settings[^1].CutoffHz },
                2 => next with { Q = settings[^1].Q },
                _ => settings[^1],
            });
        }

        float[] input = [.. BiquadEffectTests.Noise(Blocks).Select(sample => sample * 0.5f)];
        float[] output = [.. input];
        using BusEffect filter = Make(Filter(kind, settings[0].CutoffHz, settings[0].Q), sampleRate);
        for (int block = 0; block < Blocks; block++)
        {
            FilterSettings other = Any();
            filter.Configure(Filter(kind, other.CutoffHz, other.Q));
            filter.Configure(Filter(kind, settings[block].CutoffHz, settings[block].Q));
            filter.Process(output.AsSpan(block * Mixer.BlockSamples, Mixer.BlockSamples));
        }

        double[] expected = Sweep(kind, settings, sampleRate, input);
        Assert.InRange(output.Zip(expected, (actual, reference) => Math.Abs(actual - reference)).Max(), 0, 1e-6);

        FilterSettings Any() => new((float)(10 * Math.Pow(2_000, random.NextDouble())), (float)(0.1 * Math.Pow(100, random.NextDouble())));
    }

    [Fact]
    public void SmallFilterStep_StaysSmooth()
    {
        float[] steady = [.. Enumerable.Repeat(1f, 48 * Mixer.BlockSamples)];

        float[] after = PlayChange(
            Filter(AudioEffectKind.LowPass, 1_000f, 0.7071f), Filter(AudioEffectKind.LowPass, 1_100f, 0.7071f), steady, change: 32);

        Assert.InRange(after.Min(), 0.99f, 1.01f);
        Assert.InRange(after.Max(), 0.99f, 1.01f);
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    public void ChangeBeforeTheFirstBlock_AppliesAtOnce(AudioEffectKind kind)
    {
        (AudioEffectSettings first, AudioEffectSettings second) = Pair(kind);
        float[] bursts = DynamicsTests.Bursts(4 * Mixer.BlockFrames, 48_000);
        using BusEffect changed = Make(first);
        using BusEffect fresh = Make(second);

        changed.Configure(second);

        Assert.Equal(BiquadEffectTests.Play(fresh, bursts), BiquadEffectTests.Play(changed, bursts));
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    public void Reset_EndsTheChange(AudioEffectKind kind)
    {
        // A change that no block has taken yet, and another one behind the reset. There is no past sound to click against.
        (AudioEffectSettings first, AudioEffectSettings second) = Pair(kind);
        float[] bursts = DynamicsTests.Bursts(4 * Mixer.BlockFrames, 48_000);
        using BusEffect before = Make(first);
        using BusEffect behind = Make(first);
        using BusEffect fresh = Make(second);
        _ = BiquadEffectTests.Play(before, bursts);
        _ = BiquadEffectTests.Play(behind, bursts);

        before.Configure(second);
        before.Reset();
        behind.Reset();
        behind.Configure(second);

        float[] expected = BiquadEffectTests.Play(fresh, bursts);
        Assert.Equal(expected, BiquadEffectTests.Play(before, bursts));
        Assert.Equal(expected, BiquadEffectTests.Play(behind, bursts));
    }

    [Fact]
    public void CompressorSettings_AllChange()
    {
        // Half a second of -6 dB behind the change: 12 dB above the threshold, of which 9 go and 6 come back. Then the release
        // time of -40 dB, after which 1 / e of the 9 dB is left. The old settings reduce nothing and are slow.
        const int Loud = 94 * Mixer.BlockFrames;
        (float loud, float quiet) = ((float)Math.Pow(10, -6 / 20.0), 0.01f);
        float[] input = [.. Enumerable.Range(0, 117 * Mixer.BlockSamples).Select(i => i / 2 < Loud + (4 * Mixer.BlockFrames) ? loud : quiet)];

        float[] after = PlayChange(
            AudioEffectSettings.Compressor(new(0f, 1f, 100f, 2_000f, 0f)), AudioEffectSettings.Compressor(new(-18f, 4f, 10f, 100f, 6f)), input, change: 4);

        Assert.Equal(-9, Decibels(after[(2 * Loud) - 1]), 1e-3);
        Assert.Equal(-40 + 6 - (9 / Math.E), Decibels(after[(2 * (Loud + 4_800)) - 1]), 1e-3);
    }

    [Fact]
    public void MakeupGain_Ramps()
    {
        // -40 dB is far below the threshold, so only the make-up gain acts.
        float[] steady = [.. Enumerable.Repeat(0.01f, 3 * Mixer.BlockSamples)];

        float[] after = PlayChange(
            AudioEffectSettings.Compressor(new(0f, 4f, 10f, 100f, 0f)), AudioEffectSettings.Compressor(new(0f, 4f, 10f, 100f, 24f)), steady, change: 1);

        for (int i = 0; i < Mixer.BlockSamples; i++)
        {
            Assert.Equal(-40 + (24.0 * ((i / 2) + 1) / Mixer.BlockFrames), Decibels(after[i]), 1e-5);
        }

        float loudest = (float)(0.01f * Math.Pow(10, 24 / 20.0));
        Assert.All(after[(Mixer.BlockSamples - 2)..], sample => Assert.Equal(loudest, sample));
    }

    [Fact]
    public void Ceiling_RampsAndHolds()
    {
        // A steady 1 comes out at the ceiling itself, which goes from 1 to 0.25 in 256 even steps. The first 48 frames behind the
        // change were in the delay line before it, and the new ceiling holds for them too.
        float[] steady = [.. Enumerable.Repeat(1f, 3 * Mixer.BlockSamples)];
        float ceiling = (float)Math.Pow(10, -12 / 20.0);
        double step = (1.0 - ceiling) / Mixer.BlockFrames;

        float[] after = PlayChange(AudioEffectSettings.Limiter(new(0f, 100f)), AudioEffectSettings.Limiter(new(-12f, 100f)), steady, change: 1);

        for (int i = 0; i < Mixer.BlockSamples; i++)
        {
            float highest = (float)(1 - (step * ((i / 2) + 1)));
            Assert.InRange(after[i], highest - 1e-6f, highest);
            Assert.InRange((i < 2 ? 1.0 : after[i - 2]) - after[i], 0, step + 1e-7);
        }

        Assert.All(after[Mixer.BlockSamples..], sample => Assert.InRange(sample, ceiling - 1e-6f, ceiling));
    }

    [Fact]
    public void RisingCeiling_HoldsInEachFrame()
    {
        // Up to the change the sound is quiet, so the gain is 1, and behind it at full scale. No frame may use the new ceiling
        // before the ramp has reached it.
        float[] input = [.. Enumerable.Range(0, 2 * Mixer.BlockSamples).Select(i => i < Mixer.BlockSamples ? 0.1f : 1f)];
        double start = (float)Math.Pow(10, -12 / 20.0);

        float[] after = PlayChange(AudioEffectSettings.Limiter(new(-12f, 10f)), AudioEffectSettings.Limiter(new(0f, 10f)), input, change: 1);

        for (int i = 0; i < Mixer.BlockSamples; i++)
        {
            Assert.InRange(after[i], 0f, (float)(start + ((1 - start) * ((i / 2) + 1) / Mixer.BlockFrames)));
        }
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass, float.NaN)]
    [InlineData(AudioEffectKind.LowPass, float.NegativeInfinity)]
    [InlineData(AudioEffectKind.HighPass, float.NaN)]
    [InlineData(AudioEffectKind.HighPass, float.PositiveInfinity)]
    [InlineData(AudioEffectKind.Compressor, float.NaN)]
    [InlineData(AudioEffectKind.Limiter, float.PositiveInfinity)]
    public void NonFiniteDuringARamp_LeavesNoTrace(AudioEffectKind kind, float bad)
    {
        // The bad sample is on the left, in the block of the ramp. Behind it, that side of a filter sounds like a new filter
        // with the new settings. Everything else sounds as if the sample had been 0.
        (AudioEffectSettings first, AudioEffectSettings second) = Pair(kind);
        float[] input = DynamicsTests.Bursts(3 * Mixer.BlockFrames, 48_000);
        input[Mixer.BlockSamples + 200] = 0f;
        float[] zeroed = PlayChange(first, second, input, change: 1);
        using BusEffect fresh = Make(second);
        float[] forgotten = BiquadEffectTests.Play(fresh, input[(2 * Mixer.BlockSamples)..]);
        input[Mixer.BlockSamples + 200] = bad;

        float[] poisoned = PlayChange(first, second, input, change: 1);

        bool isFilter = kind is AudioEffectKind.LowPass or AudioEffectKind.HighPass;
        Assert.DoesNotContain(poisoned[..Mixer.BlockSamples], sample => sample == 0f && isFilter);
        Assert.Equal(
            zeroed[Mixer.BlockSamples..].Select((sample, i) => isFilter && i % 2 == 0 ? forgotten[i] : sample), poisoned[Mixer.BlockSamples..]);
    }

    [Theory]
    [InlineData(AudioEffectKind.LowPass)]
    [InlineData(AudioEffectKind.HighPass)]
    [InlineData(AudioEffectKind.Compressor)]
    [InlineData(AudioEffectKind.Limiter)]
    public void Changes_DoNotAllocate(AudioEffectKind kind)
    {
        (AudioEffectSettings first, AudioEffectSettings second) = Pair(kind);
        float[] block = BiquadEffectTests.Noise(blocks: 1);
        using BusEffect effect = Make(first);
        Change(blocks: 4);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Change(blocks: 1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        void Change(int blocks)
        {
            for (int i = 0; i < blocks; i++)
            {
                effect.Configure(i % 2 == 0 ? second : first);
                effect.Process(block);
            }
        }
    }

    [Fact]
    public void SettingRamp_IsEvenAndEndsOnTheTarget()
    {
        // The last frame has the target itself: adding the whole distance to the start misses it by a rounding here and there.
        Random random = new(950);
        int rounded = 0;
        for (int i = 0; i < 1_000; i++)
        {
            (double from, double to) = (random.NextDouble() * 24, random.NextDouble());
            SettingRamp ramp = default;
            ramp.Set(from);
            Assert.Equal((from, from), (ramp.At(0), ramp.At(Mixer.BlockFrames - 1)));
            ramp.EndBlock();

            ramp.Set(to);

            double step = (to - from) / Mixer.BlockFrames;
            Assert.Equal(from + step, ramp.At(0), 1e-12);
            Assert.Equal(from + (100 * step), ramp.At(99), 1e-12);
            Assert.Equal(to, ramp.At(Mixer.BlockFrames - 1));
            rounded += from + (to - from) == to ? 0 : 1;
        }

        Assert.True(rounded > 100, $"Only {rounded} ramps would miss their target.");
    }

    /// <summary>Makes the engine's effect for the settings, with these settings.</summary>
    private static BusEffect Make(AudioEffectSettings settings, int sampleRate = 48_000)
    {
        var effect = BusEffect.Create(settings, sampleRate, new HeapAllocator());
        Assert.NotNull(effect);
        effect.Configure(settings);
        return effect;
    }

    /// <summary>What comes out behind a change of settings, which comes after <paramref name="change"/> blocks.</summary>
    private static float[] PlayChange(AudioEffectSettings from, AudioEffectSettings to, float[] input, int change)
    {
        using BusEffect effect = Make(from);
        _ = BiquadEffectTests.Play(effect, input[..(change * Mixer.BlockSamples)]);
        effect.Configure(to);
        return BiquadEffectTests.Play(effect, input[(change * Mixer.BlockSamples)..]);
    }

    private static double Decibels(float sample) => 20 * Math.Log10(sample);

    private static AudioEffectSettings Filter(AudioEffectKind kind, float cutoff, float q) =>
        kind == AudioEffectKind.LowPass ? AudioEffectSettings.LowPass(new(cutoff, q)) : AudioEffectSettings.HighPass(new(cutoff, q));

    /// <summary>Two settings of a kind that differ in every value.</summary>
    private static (AudioEffectSettings First, AudioEffectSettings Second) Pair(AudioEffectKind kind) => kind switch
    {
        AudioEffectKind.Compressor => (AudioEffectSettings.Compressor(new(0f, 2f, 100f, 2_000f, 0f)), AudioEffectSettings.Compressor(new(-18f, 8f, 1f, 50f, 6f))),
        AudioEffectKind.Limiter => (AudioEffectSettings.Limiter(new(0f, 1_000f)), AudioEffectSettings.Limiter(new(-6f, 50f))),
        _ => (Filter(kind, 1_000f, 2f), Filter(kind, 4_000f, 0.5f)),
    };

    // The state-variable filter with its two integrators written out (V. Zavalishin, "The Art of VA Filter Design"): each one's
    // output is g times its input added to its state. g and 1 / Q go evenly from the block before to this one's.
    private static double[] Sweep(AudioEffectKind kind, List<FilterSettings> settings, int sampleRate, float[] input)
    {
        double[] output = new double[input.Length];
        double[] first = new double[2];
        double[] second = new double[2];
        for (int i = 0; i < input.Length; i++)
        {
            int block = i / Mixer.BlockSamples;
            double share = ((i / 2 % Mixer.BlockFrames) + 1) / (double)Mixer.BlockFrames;
            (double g, double k) = Values(settings[block]);
            (double oldG, double oldK) = Values(settings[Math.Max(0, block - 1)]);
            (g, k) = ((oldG * (1 - share)) + (g * share), (oldK * (1 - share)) + (k * share));
            int side = i % 2;
            double high = (input[i] - ((k + g) * first[side]) - second[side]) / (1 + (k * g) + (g * g));
            double band = (g * high) + first[side];
            double low = (g * band) + second[side];
            first[side] = (g * high) + band;
            second[side] = (g * band) + low;
            output[i] = kind == AudioEffectKind.LowPass ? low : high;
        }

        return output;

        (double G, double K) Values(FilterSettings filter) =>
            (Math.Tan(Math.PI * Math.Min(filter.CutoffHz, 0.45 * sampleRate) / sampleRate), 1.0 / filter.Q);
    }
}
