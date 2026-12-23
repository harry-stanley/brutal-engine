using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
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
    [InlineData("mute on the left", 1f, 0f, 0f, 0f)]
    [InlineData("mute on the right", 0f, 1f, 0f, 0f)]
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
            "mute on the left" => ([plain with { Pan = -1f }], [plain with { Pan = -1f, Mute = true }]),
            "mute on the right" => ([plain with { Pan = 1f }], [plain with { Pan = 1f, Mute = true }]),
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
    public void TwoSetupsBeforeABlock_RampFromWhatWasHeard()
    {
        // The volume of 4 in between is never heard.
        using EngineRig rig = new(setup: Setup(new AudioBusSetup { Name = "music", Volume = 0.5f }));
        _ = PlayOnMusic(rig, Ones(4_000));
        rig.Engine.Update();
        _ = rig.Render(Frames);

        Assert.True(rig.Apply(Setup(new AudioBusSetup { Name = "music", Volume = 4f })).IsSuccess);
        Assert.True(rig.Apply(Setup(new AudioBusSetup { Name = "music", Volume = 2f })).IsSuccess);
        rig.Engine.Update();

        AssertFrames(
            Frames,
            t =>
            {
                float gain = 0.5f + (1.5f * ((t + 1) / (float)Frames));
                return (gain, gain);
            },
            rig.Render(Frames));
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void MutedBus_IsLeftOutInTheSwapsBlock(float bad)
    {
        // An effect writes every sample of the cave, and music sounds beside it. The cave is muted, stays muted in the next setup
        // while the effect writes what a gain of 0 doesn't silence, and is heard again after that.
        float written = 1f;
        using EngineRig rig = new(
            setup: Cave(mute: false),
            effects: settings => settings.Kind == AudioEffectKind.LowPass ? new TestEffect(block => block.Fill(written)) : null);
        _ = PlayOnMusic(rig, Ones(6_000));
        foreach ((bool mute, float sample, float from, float to) in
            ((bool, float, float, float)[])[(false, 1f, 1f, 1f), (true, 1f, 1f, 0f), (true, bad, 0f, 0f), (false, 1f, 0f, 1f)])
        {
            written = sample;
            Assert.True(rig.Apply(Cave(mute)).IsSuccess);
            rig.Engine.Update();
            AssertFrames(
                2 * Frames,
                t =>
                {
                    float both = 1f + from + ((to - from) * (Math.Min(t + 1, Frames) / (float)Frames));
                    return (both, both);
                },
                rig.Render(2 * Frames));
        }

        static AudioMixerSetup Cave(bool mute) =>
            Setup(new() { Name = "music" }, new() { Name = "cave", Mute = mute, Effects = [At(AudioEffectKind.LowPass, 1)] });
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
    public void AppliedSetup_IsTheCurrentOne()
    {
        using EngineRig rig = new();
        AudioMixerSetup setup = Setup(new AudioBusSetup { Name = "cave" });

        Assert.True(rig.Engine.ApplySetup(setup, null).IsSuccess);

        Assert.Same(setup, rig.Engine.Setup);
    }

    [Fact]
    public void AllOtherBuses_AreExchanged()
    {
        // With the five built-in buses every setup has 64, as many as there are handles.
        using EngineRig rig = new(setup: Others("a"));
        HashSet<AudioBus> handles = [];
        foreach ((string now, string next) in ((string, string)[])[("a", "b"), ("b", "a"), ("a", "b")])
        {
            AudioBus[] buses = [.. Enumerable.Range(0, 59).Select(i => rig.Engine.GetBus($"{now}{i}"))];
            Assert.All(buses, bus => Assert.True(handles.Add(bus)));

            Assert.True(rig.Apply(Others(next)).IsSuccess);

            Assert.All(buses, bus => Assert.Throws<StaleHandleException>(() => rig.Engine.SetBusEffect(bus, 0, default)));
        }

        static AudioMixerSetup Others(string letter) => Setup([.. Enumerable.Range(0, 59).Select(i => new AudioBusSetup { Name = $"{letter}{i}" })]);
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

    [Theory]
    [InlineData("invalid", 0)]
    [InlineData("null", 0)]
    [InlineData("full table", 0)]
    [InlineData("memory", 0)]
    [InlineData("memory", 1)]
    [InlineData("memory", 2)]
    [InlineData("full queue", 0)]
    [InlineData("full queue", 1)]
    [InlineData("full queue", 3)]
    [InlineData("factory throws", 0)]
    [InlineData("factory returns null", 0)]
    [InlineData("Prepare throws", 0)]
    [InlineData("factory calls", 0)]
    [InlineData("Prepare calls", 0)]
    public void Failure_KeepsTheOldSetup(string failure, int failAfter)
    {
        // The new setup has a block for its buses and one for each of two limiters. A full queue has to grow before them. The
        // cave isn't in the new setup, so its handle would be stale if anything had changed. The custom effects are made before
        // the limiters and after them.
        float[] noise = ResamplerTests.Noise(8 * Mixer.BlockSamples);
        AudioEffectSettings held = At(AudioEffectKind.LowPass, 1);
        using BusEffect alone = Make(held);
        using EngineRig rig = new(commandCapacity: failure == "full queue" ? 256 : 1_024, setup: Setup(new() { Name = "music", Effects = [held] }, new() { Name = "cave" }));
        AudioBus music = PlayOnMusic(rig, noise);
        AudioBus cave = rig.Engine.GetBus("cave");
        rig.Engine.Update();
        Assert.Equal(BiquadEffectTests.Play(alone, BlocksOf(noise, 0, 2)), rig.Render(2 * Frames));
        for (int i = 0; i < (failure == "full table" ? 512 : failure == "full queue" ? 256 : 0); i++)
        {
            AudioEffectSettings other = i % 2 == 0 ? At(AudioEffectKind.HighPass, 1) : default;
            Assert.True(rig.Engine.SetBusEffect(rig.Engine.GetBus("ui"), 0, failure == "full table" ? other : default).IsSuccess);
            Assert.True(failure != "full queue" || rig.Engine.SetBusEffect(music, 0, held).IsSuccess);
        }

        AudioMixerSetup given = rig.Engine.Setup;
        int blocks = rig.EngineMemory.LiveAllocationCount;
        int staged = rig.Engine.StagedCommands;
        AudioBusSetup limited = new() { Name = "new", Volume = failure == "invalid" ? 5f : 1f, Effects = [AudioEffectSettings.Custom("echo"), At(AudioEffectKind.Limiter, 1), At(AudioEffectKind.Limiter, 2), AudioEffectSettings.Custom("last")] };
        List<GameEffect> made = [];
        Dictionary<string, Func<IAudioEffect>> factories = new()
        {
            ["echo"] = () => Keep(new GameEffect("echo", [])),
            ["last"] = () => failure switch
            {
                "factory throws" => throw new NotSupportedException("The factory can't."),
                "factory returns null" => null!,
                "factory calls" => Keep(new GameEffect(rig.Engine.Master.ToString(), [])),
                _ => Keep(new GameEffect("last", [], failure == "Prepare throws" ? "Prepare" : null) { InPrepare = failure == "Prepare calls" ? rig.Engine.Update : null }),
            },
        };
        rig.Allocator.FailAfter = failure is "memory" or "full queue" ? failAfter : -1;

        Result result = default;
        Exception? thrown = Record.Exception(() => result = rig.Engine.ApplySetup(failure == "null" ? null! : Setup(limited), factories));

        Assert.StartsWith(
            failure switch
            {
                "invalid" => "InvalidData: mixer setup: bus 0 'new': Volume is 5, expected 0 to 4",
                "null" => "ArgumentNullException",
                "full table" => "Unavailable: 512 effect changes are waiting for the mixer",
                "factory throws" => "NotSupportedException: The factory can't.",
                "factory returns null" => "InvalidOperationException: The factory of the custom effect 'last' returned null.",
                "Prepare throws" => "NotSupportedException: last can't Prepare 48000 2 256.",
                "factory calls" => "InvalidOperationException: AudioEngine.Master was called by a factory",
                "Prepare calls" => "InvalidOperationException: AudioEngine.Update was called by a factory or an effect's Prepare",
                _ => "InsufficientMemoryException",
            },
            thrown is null ? $"{result.Error.Kind}: {result.Error.Message}" : $"{thrown.GetType().Name}: {thrown.Message}",
            StringComparison.Ordinal);
        Assert.Same(given, rig.Engine.Setup);
        Assert.Equal((blocks, staged), (rig.EngineMemory.LiveAllocationCount, rig.Engine.StagedCommands));
        Assert.Equal((music, cave), (rig.Engine.GetBus("music"), rig.Engine.GetBus("cave")));
        Assert.True(rig.Engine.SetBusEffect(cave, 0, default).IsSuccess);
        Assert.False(rig.Engine.TryGetBus("new", out _));
        Assert.Equal(failure.StartsWith("Prepare", StringComparison.Ordinal) ? 2 : failure.StartsWith("factory", StringComparison.Ordinal) ? 1 : made.Count, made.Count);
        Assert.All(made, effect => Assert.Equal((1, 0), (effect.Disposals, effect.Blocks)));
        AssertOldEffectGoesOn(rig, alone, noise);

        GameEffect Keep(GameEffect effect)
        {
            made.Add(effect);
            return effect;
        }
    }

    [Fact]
    public void SeveralSwaps_DisposeEachOnce()
    {
        // All setups have the limiter. The filters come and go, the last of them on a bus that only the last setup has.
        List<TestEffect> made = [];
        AudioEffectSettings low = At(AudioEffectKind.LowPass, 1);
        AudioEffectSettings high = At(AudioEffectKind.HighPass, 1);
        using EngineRig rig = new(setup: Limited(1, low), effects: Maker(made));
        AudioBus music = PlayOnMusic(rig, Ones(4_000));
        foreach (AudioMixerSetup setup in (AudioMixerSetup[])[Limited(2, high), Limited(3, low), Limited(4, default, new AudioBusSetup { Name = "cave", Effects = [low] })])
        {
            Assert.True(rig.Apply(setup).IsSuccess);
        }

        rig.Engine.Update();
        Assert.All(made, effect => Assert.Equal(0, effect.Disposals));
        _ = rig.Render(Frames);
        Assert.All(made, effect => Assert.Equal(0, effect.Disposals));
        rig.Engine.Update();

        // In the order they were made: the first limiter and filter, and a filter for each swap.
        Assert.Equal([0, 1, 1, 1, 0], made.Select(effect => effect.Disposals));
        Assert.Equal([1, 0, 0, 0, 1], made.Select(effect => effect.Blocks));
        Assert.Equal(At(AudioEffectKind.Limiter, 4), made[0].Settings);
        Assert.Equal(music, rig.Engine.GetBus("music"));

        static AudioMixerSetup Limited(int step, AudioEffectSettings filter, params AudioBusSetup[] more) =>
            Setup([new() { Name = "music", Effects = [At(AudioEffectKind.Limiter, step), filter] }, .. more]);
    }

    [Theory]
    [InlineData("staged")]
    [InlineData("published")]
    [InlineData("mixed")]
    public void Dispose_WithAWaitingSwap(string swap)
    {
        // The first effect goes on in the new setup, so it is in only one of the graphs whenever the engine is disposed.
        List<TestEffect> made = [];
        using KeepingAllocator memory = new(reuse: false);
        using (EngineRig rig = new(setup: Music(At(AudioEffectKind.LowPass, 1), At(AudioEffectKind.Limiter, 1)), effects: Maker(made, memory)))
        {
            Assert.True(rig.Apply(Music(At(AudioEffectKind.LowPass, 2), At(AudioEffectKind.HighPass, 1))).IsSuccess);
            if (swap != "staged")
            {
                rig.Engine.Update();
            }

            if (swap == "mixed")
            {
                _ = rig.Render(Frames);
            }

            Assert.Equal([0, 0, 0], made.Select(effect => effect.Disposals));
        }

        Assert.Equal([1, 1, 1], made.Select(effect => effect.Disposals));
        Assert.Equal(0, memory.Live);
    }

    [Fact]
    public void FailedSwap_IsNotDone()
    {
        // The compressor goes on in the new setup, but throws when it gets its settings there. The graph before is in the
        // table's place then, where an update would free its memory if the swap counted as done.
        List<TestEffect> made = [];
        using (EngineRig rig = new(setup: Music(At(AudioEffectKind.Compressor, 1)), effects: Maker(made)))
        {
            Assert.True(rig.Apply(Music(At(AudioEffectKind.Compressor, 2), At(AudioEffectKind.LowPass, 1))).IsSuccess);
            made[0].ReadsAFilter = true;
            int blocks = rig.EngineMemory.LiveAllocationCount;
            rig.Engine.Update();

            _ = Assert.Throws<InvalidOperationException>(() => rig.Render(Frames));

            rig.Engine.Update();
            Assert.Equal(blocks, rig.EngineMemory.LiveAllocationCount);
            Assert.Equal([0, 0], made.Select(effect => effect.Disposals));
        }

        Assert.Equal([1, 1], made.Select(effect => effect.Disposals));
    }

    [Fact]
    public void TwoThreads_KeepPlaying()
    {
        // The other thread renders and never waits, until this one has applied 3,000 setups, or 3 seconds have passed on a busy
        // machine. Only 512 changes can wait, so with 700 many were taken while both threads ran.
        const int Enough = 3_000;
        const int Least = 700;
        List<TestEffect> made = [];
        using KeepingAllocator memory = new(reuse: false);
        using (EngineRig rig = new(headroom: 1f, effects: Real(made, memory)))
        {
            AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, ResamplerTests.Noise(1_000)));
            List<AudioVoice> voices = [];
            float highest = 0f;
            Exception? failure = null;
            bool done = false;
            Thread audio = new(() =>
            {
                try
                {
                    float[] block = new float[Mixer.BlockSamples];
                    while (!Volatile.Read(ref done))
                    {
                        rig.RenderInto(block);
                        highest = Math.Max(highest, block.Max(Math.Abs));
                    }
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            audio.Start();
            int applied = 0;
            try
            {
                Random random = new(851);
                var watch = Stopwatch.StartNew();
                while (applied < Enough && watch.Elapsed < TimeSpan.FromSeconds(3) && audio.IsAlive)
                {
                    AudioMixerSetup setup = RandomSetup(random);
                    if (rig.Engine.ApplySetup(setup, null).TryGetError(out EngineError error))
                    {
                        Assert.Equal(ErrorKind.Unavailable, error.Kind);
                        _ = Thread.Yield();
                    }
                    else
                    {
                        applied++;
                        if (voices.Count < 16)
                        {
                            voices.Add(rig.Engine.Play(clip, new AudioPlayOptions { Bus = rig.Engine.GetBus(setup.Buses[0].Name), Loops = -1 }));
                        }
                    }

                    rig.Engine.Update();
                }
            }
            finally
            {
                Volatile.Write(ref done, true);
                Assert.True(audio.Join(TimeSpan.FromSeconds(60)), "The other thread didn't finish.");
            }

            Assert.Null(failure);
            Assert.True(applied >= Least, $"Only {applied} setups were applied.");
            Assert.InRange(highest, 0.01f, 1f);
            while (rig.Engine.StagedCommands > 0)
            {
                _ = rig.Render(Frames);
                rig.Engine.Update();
            }

            _ = rig.Render(Frames);
            Assert.All(voices, voice => Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice)));
        }

        Assert.All(made, effect => Assert.Equal(1, effect.Disposals));
        Assert.Equal(0, memory.Live);
        Assert.Equal([Environment.CurrentManagedThreadId], memory.FreeingThreads);

        static AudioMixerSetup RandomSetup(Random random)
        {
            // Some of eight names in a random order, each below one that comes before it, with up to four effects.
            string[] names = [.. ((string[])["music", "ui", "b0", "b1", "b2", "b3", "b4", "b5"]).OrderBy(_ => random.Next()).Take(random.Next(1, 9))];
            return Setup([.. names.Select((name, i) => new AudioBusSetup
            {
                Name = name,
                Parent = i == 0 || random.Next(2) == 0 ? null : names[random.Next(i)],
                Volume = random.NextSingle(),
                Pan = random.NextSingle() - 0.5f,
                Mute = random.Next(8) == 0,
                Solo = random.Next(16) == 0,
                Effects = [.. Enumerable.Range(0, random.Next(5)).Select(_ => random.Next(5) is int kind && kind == 0 ? default : At(Kinds[kind - 1], random.Next(16)))],
            })]);
        }
    }

    private static AudioMixerSetup Setup(params AudioBusSetup[] buses) => new() { Buses = buses };
}
