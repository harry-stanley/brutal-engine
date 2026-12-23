using System;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>What a limiter alone promises: the ceiling, the delay and the way back. The rest is in <see cref="DynamicsTests"/>.</summary>
public sealed class LimiterEffectTests
{
    [Fact]
    public void RandomSignals_NeverPassTheCeiling()
    {
        // One sample in ten is up to 64, the others up to a quarter, which is below every ceiling but not when they follow a
        // peak: then the gain is still on its way back.
        int[] rates = [8_000, 22_050, 48_000];
        var sample = Gen.Select(Gen.Int[0, 9], Gen.Float[-64f, 64f], (kind, value) => kind == 0 ? value : value / 256f);
        long atTheCeiling = 0;
        Gen.Select(Gen.Int[0, 2], Gen.Float[-12f, 0f], Gen.Float[10f, 1_000f], sample.Array[4 * Mixer.BlockSamples]).Sample(
            (rate, ceilingDb, releaseMs, samples) =>
            {
                float ceiling = (float)Math.Pow(10, ceilingDb / 20.0);
                using BusEffect limiter = DynamicsTests.Make(AudioEffectSettings.Limiter(new(ceilingDb, releaseMs)), rates[rate]);

                float[] output = BiquadEffectTests.Play(limiter, samples);

                Assert.InRange(output.Max(Math.Abs), 0f, ceiling);
                _ = Interlocked.Add(ref atTheCeiling, output.Count(value => Math.Abs(value) == ceiling));
            },
            iter: 200);

        Assert.True(atTheCeiling > 1_000, $"Only {atTheCeiling} samples came out at the ceiling.");
    }

    [Theory]
    [InlineData(8f, 7.9f)]
    [InlineData(8f, 4f)]
    [InlineData(8f, 8f)]
    [InlineData(4f, 8f)]
    public void TwoPeaksInOneWindow_Hold(float first, float second)
    {
        // Frame 100 has the first peak on the left and frame 120 the second one on the right, in a steady 0.125. A frame gets
        // the gain of the window that ends 48 frames after it, so each peak holds for itself and the 48 frames before it.
        float[] input = [.. Enumerable.Repeat(0.125f, 4 * Mixer.BlockSamples)];
        (input[200], input[241]) = (first, -second);

        double[] gains = Gains(input, releaseMs: 10f);

        Assert.All(gains[..52], gain => Assert.Equal(1, gain));
        Assert.All(gains[52..101], gain => Assert.InRange(gain, 0, 1.000_001 / first));
        Assert.All(gains[72..121], gain => Assert.InRange(gain, 0, 1.000_001 / second));
        Assert.Equal(1 / Math.Max(first, second), gains[100], 1e-6);
        Assert.Equal(first > second, gains[120] > gains[100]);
        Assert.True(gains[121] > gains[120]);
    }

    [Theory]
    [InlineData(8_000, 8)]
    [InlineData(22_050, 22)]
    [InlineData(44_100, 44)]
    [InlineData(47_500, 48)]
    [InlineData(48_000, 48)]
    [InlineData(192_000, 192)]
    public void QuietSignal_IsOnlyDelayed(int sampleRate, int delay)
    {
        // The loudest samples are exactly at the ceiling of 1.
        float[] noise = BiquadEffectTests.Noise(blocks: 8);
        (noise[1_000], noise[2_001]) = (1f, -1f);
        using BusEffect limiter = DynamicsTests.Make(AudioEffectSettings.Limiter(new(0f, 10f)), sampleRate);

        float[] output = BiquadEffectTests.Play(limiter, noise);

        Assert.Equal([.. new float[delay * 2], .. noise[..^(delay * 2)]], output);
    }

    [Fact]
    public void Release_Recovers()
    {
        // 10 ms are 480 frames. The way back from 1/8 starts with the frame behind the peak.
        float[] input = [.. Enumerable.Repeat(0.125f, 12 * Mixer.BlockSamples)];
        input[200] = 8f;

        double[] gains = Gains(input, releaseMs: 10f);

        Assert.Equal(1 / 8.0, gains[100], 1e-6);
        Assert.Equal(1 - (7 / 8.0 * Math.Exp(-1 / 480.0)), gains[101], 1e-6);
        Assert.Equal(1 - (7 / 8.0 * Math.Exp(-1)), gains[100 + 480], 1e-6);
        Assert.InRange(gains[100 + (5 * 480)], 0.99, 1);
    }

    [Fact]
    public void Configure_BetweenBlocks_KeepsTheSound()
    {
        // The burst is over, but the gain is still on its way back and the delay line is full. Nothing is above either ceiling
        // any more, so the change must not be heard.
        const int Change = 5 * Mixer.BlockSamples;
        float[] bursts = DynamicsTests.Bursts(16 * Mixer.BlockFrames, 48_000);
        using BusEffect undisturbed = DynamicsTests.Make(AudioEffectSettings.Limiter(new(0f, 50f)));
        using BusEffect changed = DynamicsTests.Make(AudioEffectSettings.Limiter(new(0f, 50f)));
        float[] before = BiquadEffectTests.Play(changed, bursts[..Change]);

        changed.Configure(AudioEffectSettings.Limiter(new(-6f, 50f)));

        float[] after = BiquadEffectTests.Play(changed, bursts[Change..]);
        Assert.Equal(BiquadEffectTests.Play(undisturbed, bursts), before.Concat(after));
    }

    [Fact]
    public void UsedMemory_StartsSilent()
    {
        // The second limiter gets the first one's memory as that left it.
        using KeepingAllocator memory = new(reuse: true);
        LimiterEffect first = new(48_000, memory);
        first.Configure(AudioEffectSettings.Limiter(new(0f, 10f)));
        _ = BiquadEffectTests.Play(first, [.. Enumerable.Repeat(64f, Mixer.BlockSamples)]);
        first.Dispose();
        using LimiterEffect second = new(48_000, memory);
        second.Configure(AudioEffectSettings.Limiter(new(0f, 10f)));
        float[] noise = BiquadEffectTests.Noise(blocks: 1);

        Assert.Equal([.. new float[96], .. noise[..^96]], BiquadEffectTests.Play(second, noise));
    }

    /// <summary>What a limiter at 48,000 Hz with a ceiling of 1 multiplies each frame by, read from the side that is 0.125.</summary>
    private static double[] Gains(float[] input, float releaseMs)
    {
        using BusEffect limiter = DynamicsTests.Make(AudioEffectSettings.Limiter(new(0f, releaseMs)));
        float[] output = BiquadEffectTests.Play(limiter, input);
        return [.. Enumerable.Range(0, (input.Length / 2) - 48).Select(frame => (double)output[At(frame) + 96] / 0.125)];

        int At(int frame) => input[frame * 2] == 0.125f ? frame * 2 : (frame * 2) + 1;
    }
}
