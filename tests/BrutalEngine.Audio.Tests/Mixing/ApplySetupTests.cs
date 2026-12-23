using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;
using static BrutalEngine.Audio.Tests.Mixing.SetBusEffectTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>A new mixer setup that takes over while voices play: what goes on, what moves and what is disposed.</summary>
public sealed class ApplySetupTests
{
    private const int Frames = Mixer.BlockFrames;

    [Fact]
    public void SameSetup_ChangesNoSample()
    {
        // One voice loops at another rate, one fades in and one out, on a bus, its child and one with a compressor. The swap
        // comes with a part of a block still to be played.
        Assert.Equal(Play(swap: false), Play(swap: true));

        static float[] Play(bool swap)
        {
            using EngineRig rig = new(setup: Busy());
            AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, ResamplerTests.Noise(3_000)), 44_100);
            AudioVoice[] voices =
            [
                rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus("music"), Loops = -1, Pitch = 1.3f }),
                rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus("cave"), Loops = -1, FadeInSeconds = 0.05f }),
                rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus("ui"), Loops = -1, Volume = 0.7f }),
            ];
            _ = rig.Engine.Stop(voices[2], AudioTime.Immediate, 0.05f);
            rig.Engine.Update();
            float[] before = rig.Render((3 * Frames) + 100);
            BusGraph graph = rig.Engine.Mixer.Buses;
            Assert.True(!swap || rig.Apply(Busy()).IsSuccess);
            rig.Engine.Update();
            float[] after = rig.Render(12 * Frames);
            Assert.Equal(swap, graph != rig.Engine.Mixer.Buses);
            return [.. before, .. after];
        }

        static AudioMixerSetup Busy() => Setup(
            new() { Name = "music", Volume = 0.8f, Pan = 0.2f, Effects = [At(AudioEffectKind.LowPass, 3), default, At(AudioEffectKind.HighPass, 1)] },
            new() { Name = "cave", Parent = "music", Volume = 1.5f },
            new() { Name = "ui", Effects = [At(AudioEffectKind.Compressor, 2)] },
            new() { Name = "master", Effects = [At(AudioEffectKind.Limiter, 4)] });
    }

    [Theory]
    [InlineData("volume", 0.5f, 0.5f, 2f, 2f)]
    [InlineData("pan", 1f, 1f, 0.25f, 1f)]
    [InlineData("mute", 1f, 1f, 0f, 0f)]
    [InlineData("unmute", 0f, 0f, 1f, 1f)]
    [InlineData("solo", 1f, 1f, 0f, 0f)]
    [InlineData("left out", 0.5f, 0.5f, 1f, 1f)]
    public void KeptBus_Ramps(string change, float oldLeft, float oldRight, float newLeft, float newRight)
    {
        AudioBusSetup plain = new() { Name = "music" };
        (AudioBusSetup[] first, AudioBusSetup[] second) = change switch
        {
            "volume" => ([plain with { Volume = 0.5f }], [plain with { Volume = 2f }]),
            "pan" => ([plain], [plain with { Pan = 0.75f }]),
            "mute" => ([plain], [plain with { Mute = true }]),
            "unmute" => ([plain with { Mute = true }], [plain]),
            "solo" => ([plain], [plain, new() { Name = "ui", Solo = true }]),
            _ => ((AudioBusSetup[], AudioBusSetup[]))([plain with { Volume = 0.5f }], []),
        };
        using EngineRig rig = new(setup: Setup(first));
        _ = PlayOnMusic(rig, Ones(4_000));
        rig.Engine.Update();
        AssertFrames(Frames, _ => (oldLeft, oldRight), rig.Render(Frames));

        Assert.True(rig.Apply(Setup(second)).IsSuccess);
        rig.Engine.Update();

        AssertFrames(
            3 * Frames,
            t =>
            {
                float done = Math.Min(t + 1, Frames) / (float)Frames;
                return (oldLeft + ((newLeft - oldLeft) * done), oldRight + ((newRight - oldRight) * done));
            },
            rig.Render(3 * Frames));
    }

    [Fact]
    public void QuietBus_HasItsNewVolumeWhenItSounds()
    {
        // Nothing plays on the bus in the block of the swap, so there is no ramp left for the voice in the next one.
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "music", Volume = 0.5f }));
        Assert.True(rig.Apply(Setup(new AudioBusSetup { Name = "music", Volume = 2f })).IsSuccess);
        rig.Engine.Update();
        _ = rig.Render(Frames);
        _ = PlayOnMusic(rig, Ones(1_000));
        rig.Engine.Update();

        AssertFrames(Frames, _ => (2f, 2f), rig.Render(Frames));
    }

    [Fact]
    public void NewParent_AppliesAtOnce()
    {
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "music" }));
        _ = PlayOnMusic(rig, Ones(4_000));
        rig.Engine.Update();
        AssertFrames(Frames, _ => (1f, 1f), rig.Render(Frames));

        Assert.True(rig.Apply(Setup(new() { Name = "hall", Volume = 4f }, new() { Name = "music", Parent = "hall" })).IsSuccess);
        rig.Engine.Update();

        AssertFrames(2 * Frames, _ => (4f, 4f), rig.Render(2 * Frames));
    }

    [Fact]
    public void Handles_FollowTheNames()
    {
        // The new setup turns the buses around, drops "b" and has a new one, which may get the handle's slot of "b".
        using EngineRig rig = new(
            setup: Setup(new() { Name = "a", Volume = 2f }, new() { Name = "b" }, new() { Name = "c", Volume = 4f }),
            effects: settings => settings.Kind == AudioEffectKind.LowPass ? TestEffect.Times(3f) : null);
        AudioBus[] before = [.. ((string[])["a", "b", "c", "master", "sfx"]).Select(rig.Engine.GetBus)];

        Assert.True(rig.Apply(Setup(new() { Name = "c", Volume = 4f }, new() { Name = "d", Volume = 0.5f }, new() { Name = "a", Volume = 2f })).IsSuccess);

        Assert.Equal([before[0], before[2], before[3], before[4]], ((string[])["a", "c", "master", "sfx"]).Select(rig.Engine.GetBus));
        Assert.Equal(before[3], rig.Engine.Master);
        Assert.False(rig.Engine.TryGetBus("b", out _));
        AudioBus added = rig.Engine.GetBus("d");
        Assert.DoesNotContain(added, before);
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(4_000)));
        _ = Assert.Throws<StaleHandleException>(() => rig.Engine.Play(clip, new AudioPlayOptions { Bus = before[1] }));
        _ = Assert.Throws<StaleHandleException>(() => rig.Engine.SetBusEffect(before[1], 0, default));

        // Each bus has its own volume, and only "c" has the effect.
        Assert.True(rig.Engine.SetBusEffect(before[2], 1, At(AudioEffectKind.LowPass, 1)).IsSuccess);
        float sum = 0f;
        foreach ((AudioBus bus, float gain) in ((AudioBus, float)[])[(before[0], 2f), (before[2], 12f), (added, 0.5f), (default, 1f)])
        {
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Bus = bus });
            rig.Engine.Update();
            sum += gain;
            AssertFrames(Frames, _ => (sum, sum), rig.Render(Frames));
        }
    }

    [Theory]
    [InlineData("playing")]
    [InlineData("queued")]
    [InlineData("to come")]
    [InlineData("stolen")]
    public void RemovedBus_MovesVoicesToMaster(string voice)
    {
        // The bus passed sound on as it was, so on master the voice sounds the same. A muted bus takes its slot and its handle's.
        Assert.Equal(Play(swap: false), Play(swap: true));

        float[] Play(bool swap)
        {
            using EngineRig rig = new(maxVoices: 1, setup: Setup(new() { Name = "music" }, new() { Name = "gone" }));
            AudioBus gone = rig.Engine.GetBus("gone");
            AudioPlayOptions options = new() { Bus = gone, Loops = -1, StartAt = new AudioTime(voice == "to come" ? 700 : 0) };
            _ = rig.Engine.Play(Ramp(rig, 900), options);
            if (voice != "queued")
            {
                rig.Engine.Update();
                _ = rig.Render(Frames);
            }

            if (voice == "stolen")
            {
                _ = PlayOnMusic(rig, Ones(4_000));
            }

            if (swap)
            {
                Assert.True(rig.Apply(Setup(new() { Name = "music" }, new() { Name = "new", Mute = true })).IsSuccess);
            }

            rig.Engine.Update();
            float[] output = rig.Render(4 * Frames);
            Assert.NotEqual(0f, output.Max());
            return output;
        }
    }

    [Theory]
    [InlineData("settings", AudioEffectKind.LowPass, 1)]
    [InlineData("settings", AudioEffectKind.HighPass, 1)]
    [InlineData("settings", AudioEffectKind.Compressor, 1)]
    [InlineData("settings", AudioEffectKind.Limiter, 1)]
    [InlineData("queued", AudioEffectKind.Compressor, 2)]
    [InlineData("kind", AudioEffectKind.LowPass, 2)]
    [InlineData("slot", AudioEffectKind.LowPass, 2)]
    [InlineData("parent", AudioEffectKind.LowPass, 1)]
    [InlineData("parent", AudioEffectKind.Limiter, 1)]
    [InlineData("bus", AudioEffectKind.LowPass, 2)]
    public void BuiltInEffects_KeepState(string change, AudioEffectKind kind, int made)
    {
        // Two blocks before the swap, two after it. The effect goes on with new settings, or one starts with them. With another
        // bus in the new setup, master has another slot.
        float[] noise = ResamplerTests.Noise(4 * Mixer.BlockSamples);
        List<TestEffect> effects = [];
        AudioEffectSettings first = At(kind, 1);
        AudioEffectSettings second = change == "kind" ? At(AudioEffectKind.HighPass, 2) : At(kind, 9);
        using EngineRig rig = new(
            setup: Setup(new() { Name = "music", Effects = [change == "queued" ? At(AudioEffectKind.LowPass, 1) : first] }, new() { Name = "hall" }),
            effects: Real(effects, new HeapAllocator()));
        AudioBus music = PlayOnMusic(rig, noise);
        if (change == "queued")
        {
            Assert.True(rig.Engine.SetBusEffect(music, 0, first).IsSuccess);
        }
        else
        {
            rig.Engine.Update();
        }

        using BusEffect old = Make(first);
        if (change != "queued")
        {
            Assert.Equal(BiquadEffectTests.Play(old, BlocksOf(noise, 0, 2)), rig.Render(2 * Frames));
        }

        AudioBusSetup next = new() { Name = "music", Effects = change == "slot" ? [default, second] : [second], Parent = change == "parent" ? "hall" : null };
        Assert.True(rig.Apply(change == "bus" ? Setup(new() { Name = "hall", Effects = [second] }, new() { Name = "music", Parent = "hall" }) : Setup(new() { Name = "hall" }, new() { Name = "more" }, next)).IsSuccess);
        rig.Engine.Update();

        using BusEffect fresh = Make(second);
        old.Configure(second);
        int from = change == "queued" ? 0 : 2;
        Assert.Equal(BiquadEffectTests.Play(change == "settings" ? old : fresh, BlocksOf(noise, from, 2)), rig.Render(2 * Frames));
        rig.Engine.Update();
        Assert.Equal(made, effects.Count);
        Assert.Equal(Enumerable.Repeat(1, made - 1).Append(0), effects.Select(effect => effect.Disposals));
    }

    private static AudioMixerSetup Setup(params AudioBusSetup[] buses) => new() { Buses = buses };
}
