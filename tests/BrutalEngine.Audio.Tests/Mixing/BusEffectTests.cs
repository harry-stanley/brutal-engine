using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>The effect slots of a bus: what runs in them, on which sound and in which blocks.</summary>
public sealed class BusEffectTests
{
    [Theory]
    [InlineData("add", "double", 2f, 2f)]
    [InlineData("double", "add", 2f, 1f)]
    public void Slots_RunInOrderBeforeTheVolume(string first, string second, float factor, float added)
    {
        // One voice plays on the bus, and one on its child, which adds the same again. The empty slot between the two effects
        // changes nothing. They also run on the silence behind the voices.
        Dictionary<string, TestEffect> effects = new() { ["add"] = TestEffect.Add(1f), ["double"] = TestEffect.Times(2f) };
        AudioEffectSettings[] slots = [AudioEffectSettings.Custom(first), default, AudioEffectSettings.Custom(second)];
        using EngineRig rig = new(
            setup: Setup(
                new() { Name = "music", Volume = 0.5f, Pan = 0.5f, Effects = slots },
                new() { Name = "drums", Parent = "music", Volume = 2f }),
            effects: TestEffect.Named(effects));
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { Bus = rig.Engine.GetBus("drums"), Volume = 0.5f });
        rig.Engine.Update();

        AssertFrames(
            1_024,
            t =>
            {
                (float left, float right) = t < 300 ? RampFrame(t, 2f) : default;
                return (((left * factor) + added) * 0.5f * 0.5f, ((right * factor) + added) * 0.5f);
            },
            rig.Render(1_024));
        Assert.Equal([slots[0], slots[2]], [effects[first].Settings, effects[second].Settings]);
    }

    [Theory]
    [InlineData("muted")]
    [InlineData("beside a soloed bus")]
    public void MutedBus_KeepsProcessing(string silent)
    {
        // The first slot is empty, so the bus has an effect only because of its second one.
        List<float> seen = [];
        Dictionary<string, TestEffect> effects = new() { ["listen"] = new(block => seen.AddRange(block)) };
        using EngineRig rig = new(
            setup: Setup(
                new() { Name = "music", Mute = silent == "muted", Effects = [default, AudioEffectSettings.Custom("listen")] },
                new() { Name = "ui", Solo = silent != "muted" }),
            effects: TestEffect.Named(effects));
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        rig.Engine.Update();

        float[] samples = rig.Render(1_024);

        Assert.All(samples, sample => Assert.Equal(0f, sample));
        Assert.Equal(4, effects["listen"].Blocks);
        AssertFrames(1_024, t => t < 300 ? RampFrame(t) : default, [.. seen]);
    }

    [Fact]
    public void SilentBlock_KeepsTheTail()
    {
        // The effect is one block late, so the end of the sound comes in a block in which nothing plays any more.
        Dictionary<string, TestEffect> effects = new() { ["late"] = TestEffect.Late() };
        using EngineRig rig = new(
            setup: Setup(new AudioBusSetup { Name = "music", Volume = 0.5f, Effects = [AudioEffectSettings.Custom("late")] }),
            effects: TestEffect.Named(effects));
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        rig.Engine.Update();

        AssertFrames(512, t => t >= 256 ? RampFrame(t - 256, 0.5f) : default, rig.Render(512));
        rig.Engine.Update();
        Assert.False(rig.Engine.IsPlaying(voice));
        AssertFrames(1_024, t => t < 44 ? RampFrame(t + 256, 0.5f) : default, rig.Render(1_024));
    }

    [Fact]
    public void Filters_RunInTheSlots()
    {
        // The engine makes them for its own rate: at 48,000 Hz the same settings are another filter.
        AudioEffectSettings[] slots = [AudioEffectSettings.LowPass(new(2_000f, 2f)), default, AudioEffectSettings.HighPass(new(300f, 0.7071f))];
        float[] noise = ResamplerTests.Noise(2_048);
        using BiquadEffect low = BiquadEffectTests.Filter(AudioEffectKind.LowPass, 2_000f, 2f, 22_050);
        using BiquadEffect high = BiquadEffectTests.Filter(AudioEffectKind.HighPass, 300f, 0.7071f, 22_050);
        using EngineRig rig = new(sampleRate: 22_050, setup: Setup(new AudioBusSetup { Name = "music", Effects = slots }));
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise)), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        rig.Engine.Update();

        Assert.Equal(BiquadEffectTests.Play(high, BiquadEffectTests.Play(low, noise)), rig.Render(1_024));
    }

    [Fact]
    public void Dynamics_RunInTheSlots()
    {
        // At 48,000 Hz the same settings would be more than twice as fast.
        AudioEffectSettings[] slots = [AudioEffectSettings.Compressor(new(-30f, 4f, 5f, 50f, 6f)), AudioEffectSettings.Limiter(new(-12f, 50f))];
        float[] noise = ResamplerTests.Noise(2_048);
        using BusEffect compressor = DynamicsTests.Make(slots[0], 22_050);
        using BusEffect limiter = DynamicsTests.Make(slots[1], 22_050);
        using EngineRig rig = new(sampleRate: 22_050, setup: Setup(new AudioBusSetup { Name = "music", Effects = slots }));
        _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise)), new AudioPlayOptions { Bus = rig.Engine.GetBus("music") });
        rig.Engine.Update();

        Assert.Equal(BiquadEffectTests.Play(limiter, BiquadEffectTests.Play(compressor, noise)), rig.Render(1_024));
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("others")]
    public void EmptySlots_PassThrough(string slots)
    {
        // The slots are those of a voice's own bus and of master. None of these kinds runs yet.
        AudioEffectSettings[] effects = slots switch
        {
            "empty" => new AudioEffectSettings[4],
            _ =>
            [
                AudioEffectSettings.Reverb(new(0.5f, 0.5f, 0.33f, 0.5f, 1f)), AudioEffectSettings.Custom("echo"),
            ],
        };

        Assert.Equal(MemoryMarshal.AsBytes<float>(Render([])), MemoryMarshal.AsBytes<float>(Render(effects)));

        static float[] Render(AudioEffectSettings[] effects)
        {
            using EngineRig rig = new(setup: Setup(new() { Name = "sfx", Effects = effects }, new() { Name = "master", Effects = effects }));
            _ = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, ResamplerTests.Noise(1_200)), 44_100), new AudioPlayOptions { Volume = 3f });
            rig.Engine.Update();
            float[] samples = rig.Render(1_024);
            Assert.NotEqual(0f, samples.Max());
            return samples;
        }
    }

    private static AudioMixerSetup Setup(params AudioBusSetup[] buses) => new() { Buses = buses };
}
