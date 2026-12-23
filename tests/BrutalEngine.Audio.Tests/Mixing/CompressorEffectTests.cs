using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>What a compressor alone does to steady levels, and how fast. What it shares with the limiter is in <see cref="DynamicsTests"/>.</summary>
public sealed class CompressorEffectTests
{
    [Theory]
    [InlineData(-18f, 4f, 0f, -6, -15)]
    [InlineData(-18f, 4f, 6f, -6, -9)]
    [InlineData(-18f, 2f, 0f, -6, -12)]
    [InlineData(-18f, 1f, 0f, -6, -6)]
    [InlineData(-18f, 4f, 0f, -30, -30)]
    [InlineData(-18f, 4f, 6f, -30, -24)]
    [InlineData(-60f, 20f, 24f, 0, -33)]
    [InlineData(0f, 20f, 0f, 20, 1)]
    public void StaticCurve(float thresholdDb, float ratio, float makeupDb, double inputDb, double outputDb)
    {
        // Half a second of a steady level, which is 50 times the attack.
        float level = (float)Math.Pow(10, inputDb / 20);
        using BusEffect compressor = DynamicsTests.Make(AudioEffectSettings.Compressor(new(thresholdDb, ratio, 10f, 100f, makeupDb)));

        float[] output = BiquadEffectTests.Play(compressor, [.. Enumerable.Repeat(level, 94 * Mixer.BlockSamples)]);

        Assert.Equal(outputDb, 20 * Math.Log10(output[^2]), 1e-5);
        Assert.Equal(output[^2], output[^1]);
    }

    [Theory]
    [InlineData(-60f, 1f, 64f)]
    [InlineData(0f, 20f, 1f)]
    [InlineData(-6f, 20f, 0.5f)]
    public void WithoutReduction_KeepsEverySample(float thresholdDb, float ratio, float loudest)
    {
        // A ratio of 1 reduces nothing however loud it is, and a level exactly at the threshold isn't above it: 1 is 0 dB.
        float[] noise = BiquadEffectTests.Noise(blocks: 8);
        (noise[1_000], noise[2_001]) = (1f, -1f);
        float[] input = [.. noise.Select(sample => sample * loudest)];
        using BusEffect compressor = DynamicsTests.Make(AudioEffectSettings.Compressor(new(thresholdDb, ratio, 0.1f, 10f, 0f)));

        Assert.Equal(input, BiquadEffectTests.Play(compressor, input));
    }

    // An attack of 20 ms and a release of 100 ms, in frames.
    [Theory]
    [InlineData(22_050, 441, 2_205)]
    [InlineData(48_000, 960, 4_800)]
    [InlineData(192_000, 3_840, 19_200)]
    public void Times_ReachOneTimeConstant(int sampleRate, int attack, int release)
    {
        // 12 dB above the threshold for 20 times the attack, which asks for a reduction of 9 dB, then well below it.
        int loud = 20 * attack;
        int blocks = ((loud + release) / Mixer.BlockFrames) + 1;
        float level = (float)Math.Pow(10, -6 / 20.0);
        float[] input = [.. Enumerable.Range(0, blocks * Mixer.BlockSamples).Select(i => i / 2 < loud ? level : 0.01f)];
        using BusEffect compressor = DynamicsTests.Make(AudioEffectSettings.Compressor(new(-18f, 4f, 20f, 100f, 0f)), sampleRate);

        float[] output = BiquadEffectTests.Play(compressor, input);

        Assert.Equal(1 - Math.Exp(-1), Share(attack - 1), 1e-3);
        Assert.Equal(1, Share(loud - 1), 1e-3);
        Assert.Equal(Math.Exp(-1), Share(loud + release - 1), 1e-3);

        double Share(int frame) => 20 * Math.Log10((double)input[frame * 2] / output[frame * 2]) / 9;
    }

    [Fact]
    public void Configure_BetweenBlocks_KeepsTheReduction()
    {
        // The change comes while the reduction of a burst fades. Over the next block everything gets 6 dB louder, by the same step
        // in each frame, and stays so. Nothing else changes.
        const int Change = 5 * Mixer.BlockSamples;
        float[] bursts = DynamicsTests.Bursts(16 * Mixer.BlockFrames, 48_000);
        CompressorSettings settings = new(-18f, 8f, 1f, 50f, 0f);
        using BusEffect undisturbed = DynamicsTests.Make(AudioEffectSettings.Compressor(settings));
        using BusEffect changed = DynamicsTests.Make(AudioEffectSettings.Compressor(settings));
        float[] before = BiquadEffectTests.Play(changed, bursts[..Change]);

        changed.Configure(AudioEffectSettings.Compressor(settings with { MakeupDb = 6f }));

        float[] after = BiquadEffectTests.Play(changed, bursts[Change..]);
        double[] expected = [.. BiquadEffectTests.Play(undisturbed, bursts).Select((sample, i) => sample * Math.Pow(10, Louder(i / 2) / 20))];
        DynamicsTests.AssertClose(expected, [.. before, .. after]);

        static double Louder(int frame) => 6 * Math.Clamp((frame + 1 - (Change / 2)) / (double)Mixer.BlockFrames, 0, 1);
    }

    [Fact]
    public void Silence_EndsTheReduction()
    {
        // The reduction shrinks by a factor of 1.7 a block, so the last one above 0 is just above 1e-30.
        CompressorEffect compressor = new(48_000);
        compressor.Configure(AudioEffectSettings.Compressor(new(-18f, 4f, 1f, 10f, 0f)));
        _ = BiquadEffectTests.Play(compressor, [.. Enumerable.Repeat(1f, 8 * Mixer.BlockSamples)]);
        Assert.Equal(13.5, compressor.Reduction, 1e-3);

        List<double> reductions = [];
        for (int block = 0; block < 200; block++)
        {
            _ = BiquadEffectTests.Play(compressor, new float[Mixer.BlockSamples]);
            reductions.Add(compressor.Reduction);
        }

        Assert.InRange(reductions.Where(reduction => reduction != 0).Min(), 1e-30, 2e-30);
        Assert.Equal(0, reductions[^1]);
    }
}
