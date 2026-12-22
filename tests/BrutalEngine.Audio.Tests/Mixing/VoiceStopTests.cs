using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core.Memory;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Stopping voices: when a fade-out starts and ends, and what ends with it. Compared exactly.</summary>
public sealed class VoiceStopTests
{
    // 512 frames are mixed when the stop arrives. The clip has 1,000 frames and plays 3 times, or until it's stopped.
    [Theory]
    [InlineData(700, 700, 0f, 240, 2, 0f)]
    [InlineData(767, 767, 0f, 240, 2, 0f)]          // a block's last frame, and the next one's first
    [InlineData(768, 768, 0f, 240, 2, 0f)]
    [InlineData(100, 512, 0f, 240, 2, 0f)]          // passed: as soon as possible
    [InlineData(-5, 512, 0f, 240, 2, 0f)]
    [InlineData(0, 512, 0f, 240, 2, 0f)]
    [InlineData(900, 900, 0f, 240, 2, 0f)]          // over the clip's repeat
    [InlineData(2_999, 2_999, 0f, 240, 2, 0f)]      // the last frame of all
    [InlineData(700, 700, 2f, 96_000, 2, 0f)]       // the clip ends during the fade
    [InlineData(700, 700, 2f, 96_000, -1, 0f)]
    [InlineData(700, 700, 0f, 240, 2, 0.02f)]       // 700 of a fade-in's 960 frames are over
    [InlineData(700, 700, 0.01f, 480, 2, 0.1f)]
    public void Stop_AtAFrame(int at, int from, float seconds, int frames, int loops, float fadeIn)
    {
        using EngineRig rig = new();
        AudioPlayOptions options = new() { Loops = loops, LoopStartFrame = 0, FadeInSeconds = fadeIn };
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 1_000), options);
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(512)];
        Assert.True(at == 0 ? rig.Engine.Stop(voice) : rig.Engine.Stop(voice, new AudioTime(at), seconds));
        rig.Engine.Update();
        int end = loops < 0 ? from + frames : Math.Min(from + frames, 3_000);
        samples.AddRange(rig.Render(end - 1 - 512));
        samples.AddRange(rig.Render(600));

        float rise = fadeIn * 48_000;
        float loud = GainAt(from - 1);
        AssertFrames(
            end + 599,
            t => t >= end ? default : RampFrame(t % 1_000, t < from ? GainAt(t) : loud - (loud * ((t - from + 1) / (float)frames))),
            [.. samples]);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
        Assert.False(rig.Engine.Stop(voice));
        rig.Engine.Update();
        Assert.Equal(AudioFinishReason.Stopped, rig.Engine.GetEntry(voice.Value).FinishReason);

        float GainAt(int t) => t + 1 < rise ? (t + 1) / rise : 1f;
    }

    // A clip of 1,000 frames ends before the stop comes: with the frame before it, or long before.
    [Theory]
    [InlineData(1_000)]
    [InlineData(5_000)]
    [InlineData(long.MaxValue)]
    public void Stop_AfterTheClipsEnd_ChangesNothing(long at)
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 1_000), new AudioPlayOptions());
        Assert.True(rig.Engine.Stop(voice, new AudioTime(at), 0f));
        rig.Engine.Update();

        AssertFrames(1_500, t => t < 1_000 ? RampFrame(t) : default, rig.Render(1_500));
        rig.Engine.Update();
        Assert.Equal(AudioFinishReason.Ended, rig.Engine.GetEntry(voice.Value).FinishReason);
    }

    // Each stop is a frame and a length. The first is made when 512 frames are mixed, the others when 1,024 are. The fades
    // heard are the first frame and the length of each; one begins at the gain the one before has reached.
    [Theory]
    [InlineData(new[] { 2_000, 240, 1_500, 480 }, new[] { 1_500, 480 })]                    // nothing has begun: the last counts
    [InlineData(new[] { 2_000, 240, 3_000, 480 }, new[] { 3_000, 480 })]
    [InlineData(new[] { 1_024, 480, 3_000, 240 }, new[] { 3_000, 240 })]
    [InlineData(new[] { 512, 9_600, 0, 96_000 }, new[] { 512, 9_600 })]                     // begun: longer, later, equally long
    [InlineData(new[] { 512, 9_600, 9_900, 240 }, new[] { 512, 9_600 })]
    [InlineData(new[] { 512, 9_600, int.MaxValue, 240 }, new[] { 512, 9_600 })]
    [InlineData(new[] { 512, 9_600, 1_024, 9_088 }, new[] { 512, 9_600 })]
    [InlineData(new[] { 512, 9_600, 0, 240 }, new[] { 512, 9_600, 1_024, 240 })]            // begun: shorter, now and later on
    [InlineData(new[] { 512, 9_600, 5_000, 480 }, new[] { 512, 9_600, 5_000, 480 })]
    [InlineData(new[] { 512, 9_600, 5_000, 480, 6_000, 240 }, new[] { 512, 9_600, 5_000, 480 })]
    [InlineData(new[] { 512, 9_600, 5_000, 480, 4_000, 240 }, new[] { 512, 9_600, 4_000, 240 })]
    [InlineData(new[] { 512, 9_600, 5_000, 480, 4_000, 240 }, new[] { 512, 9_600, 4_000, 240 }, 44_100)]
    [InlineData(new[] { 512, 9_600, 5_000, 480, 4_000, 240 }, new[] { 512, 9_600, 4_000, 240 }, 192_000)]
    public void SecondStop_OnlyShortens(int[] stops, int[] fades, int clipRate = 48_000)
    {
        const int Frames = 11_000;
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(700)), clipRate);
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { Loops = -1, StartFrame = 1 });
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(512)];
        Stop(0);
        samples.AddRange(rig.Render(512));
        for (int i = 2; i < stops.Length; i += 2)
        {
            Stop(i);
        }

        samples.AddRange(rig.Render(Frames - 1_024));

        float[] gains = Gains(Frames, fades);
        AssertFrames(Frames, t => (gains[t], gains[t]), [.. samples]);
        Assert.All(gains.Zip(gains.Skip(1)), pair => Assert.True(pair.Second <= pair.First));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));

        void Stop(int i)
        {
            AudioTime at = new(stops[i] == int.MaxValue ? long.MaxValue : stops[i]);
            Assert.True(rig.Engine.Stop(voice, at, stops[i + 1] / 48_000f));
            rig.Engine.Update();
        }
    }

    [Theory]
    [InlineData(1_124)]     // in the block that takes the play and the stop
    [InlineData(1_400)]     // in the one after it
    public void Stop_OfALatePlay_LeavesItInTime(int at)
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 3_000), new AudioPlayOptions { StartAt = new AudioTime(924) });
        Assert.True(rig.Engine.Stop(voice, new AudioTime(at), 0f));
        rig.Engine.Update();

        float[] gains = Gains(1_024, at - 1_024, 240);
        AssertFrames(1_024, t => RampFrame(100 + t, gains[t]), rig.Render(1_024));
        Assert.Equal(1, rig.Engine.Mixer.LateStarts);
    }

    [Fact]
    public void TwoStops_InOneBlock_TheLastCounts()
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(3_000))), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.Stop(voice));
        rig.Engine.Update();
        Assert.True(rig.Engine.Stop(voice, new AudioTime(1_000), 0.01f));
        rig.Engine.Update();

        float[] gains = Gains(1_800, 1_000, 480);
        AssertFrames(1_800 - BlockFrames, t => (gains[t + BlockFrames], gains[t + BlockFrames]), rig.Render(1_800 - BlockFrames));
    }

    // The voice makes no sound when its stop comes, at frame 1,500 or at once, so it ends there. 1,024 frames are mixed when
    // the stop is made, and `silentFrom` is the first frame behind all it has played.
    [Theory]
    [InlineData("paused", 1_500, 752, 6)]
    [InlineData("paused", 0, 752, 5)]
    [InlineData("paused, resumed with the stop", 0, 752, 5)]
    [InlineData("started paused", 1_500, 0, 6)]
    [InlineData("started paused", 0, 0, 5)]
    [InlineData("starts later", 1_500, 0, 6)]
    [InlineData("starts later", 0, 0, 5)]
    [InlineData("starts at the stop", 1_500, 0, 6)]
    [InlineData("played with the stop", 0, 0, 5)]
    public void Stop_SilentVoice_FinishesAtOnce(string which, int at, int silentFrom, int blocks)
    {
        using EngineRig rig = new();
        AudioClip clip = Ramp(rig, 5_000);
        AudioPlayOptions options = new()
        {
            StartPaused = which == "started paused",
            StartAt = new AudioTime(which == "starts later" ? 1_501 : which == "starts at the stop" ? 1_500 : 0),
        };
        AudioVoice voice = which == "played with the stop" ? default : rig.Engine.Play(clip, options);
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(512)];
        Assert.True(silentFrom == 0 || rig.Engine.SetPaused(voice, true));
        rig.Engine.Update();
        samples.AddRange(rig.Render(512));
        voice = which == "played with the stop" ? rig.Engine.Play(clip, options) : voice;
        Assert.True(which != "paused, resumed with the stop" || rig.Engine.SetPaused(voice, false));
        Assert.True(rig.Engine.Stop(voice, new AudioTime(at), 1f));
        rig.Engine.Update();
        samples.AddRange(rig.Render((blocks - 5) * BlockFrames));
        Assert.True(rig.Engine.IsPlaying(voice));

        samples.AddRange(rig.Render(BlockFrames));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
        samples.AddRange(rig.Render(1_000));

        Assert.All(samples.Skip(silentFrom * 2), sample => Assert.Equal(0f, sample));
        Assert.Equal(silentFrom > 0, samples[0] != 0f);
        rig.Engine.Update();
        Assert.Equal(AudioFinishReason.Stopped, rig.Engine.GetEntry(voice.Value).FinishReason);
    }

    [Fact]
    public void Pause_DuringAFadeOut_EndsTheVoiceOnceItIsSilent()
    {
        // 9,088 frames of the fade-out are left when the pause has silenced the voice. Nothing brings it back.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(20_000))), new AudioPlayOptions());
        Assert.True(rig.Engine.Stop(voice, new AudioTime(256), 0.2f));
        rig.Engine.Update();
        _ = rig.Render(512);
        Assert.True(rig.Engine.SetPaused(voice, true));
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        AssertFrames(BlockFrames, t => t < 240 ? (Gain(t), Gain(t)) : default, samples);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
        rig.Engine.Update();
        Assert.Equal(AudioFinishReason.Stopped, rig.Engine.GetEntry(voice.Value).FinishReason);

        static float Gain(int t) => (1f - ((t + 257) / 9_600f)) * (1f - ((t + 1) / 240f));
    }

    [Fact]
    public void States_FollowTheFades()
    {
        // At 96 kHz the ramps of 5 ms take 480 frames, just under two blocks.
        using EngineRig rig = new(sampleRate: 96_000);
        AudioPlayOptions options = new() { StartAt = new AudioTime(300), StartPaused = true, FadeInSeconds = 0.01f, Loops = -1 };
        AudioVoice voice = rig.Engine.Play(rig.Clip(), options);
        AssertNext(AudioVoiceState.Paused);
        _ = rig.Engine.SetPaused(voice, false);
        AssertNext(AudioVoiceState.Playing);
        _ = rig.Engine.SetPaused(voice, true);
        AssertNext(AudioVoiceState.Playing);
        AssertNext(AudioVoiceState.Paused);
        _ = rig.Engine.SetPaused(voice, false);
        AssertNext(AudioVoiceState.Playing);

        // 1,280 frames are mixed. The fade-out of 960 frames starts on the last frame of the second block from here, and
        // a pause that is taken back before the voice is silent doesn't show.
        _ = rig.Engine.Stop(voice, new AudioTime(1_791), 0.01f);
        AssertNext(AudioVoiceState.Playing);
        AssertNext(AudioVoiceState.Stopping);
        _ = rig.Engine.SetPaused(voice, true);
        AssertNext(AudioVoiceState.Stopping);
        _ = rig.Engine.SetPaused(voice, false);
        AssertNext(AudioVoiceState.Stopping);
        AssertNext(AudioVoiceState.Stopping);

        // Its last frame is 2,750.
        AssertNext(AudioVoiceState.Finished);

        void AssertNext(AudioVoiceState expected)
        {
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            Assert.Equal(expected, rig.Engine.GetState(voice));
            Assert.Equal(expected != AudioVoiceState.Finished, rig.Engine.IsPlaying(voice));
        }
    }

    [Fact]
    public void DisposedClip_StopsItsVoices()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(700)));
        AudioPlayOptions options = new() { Loops = -1 };
        AudioVoice first = rig.Engine.Play(clip, options);
        AudioVoice second = rig.Engine.Play(clip, options with { Volume = 0.5f });
        AudioVoice other = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(3_000))), options);
        rig.Engine.Update();
        _ = rig.Render(512);
        long memory = rig.ClipMemory.LiveAllocationCount;
        clip.Dispose();
        rig.Engine.Update();
        rig.Engine.Update();

        float[] samples = rig.Render(1_024);

        AssertFrames(1_024, t => (Sum(t), Sum(t)), samples);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(first));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(second));
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(other));

        // The samples stay until the engine sees that the voices have finished.
        Assert.Equal(memory, rig.ClipMemory.LiveAllocationCount);
        rig.Engine.Update();
        Assert.Equal(memory - 1, rig.ClipMemory.LiveAllocationCount);
        Assert.Equal(AudioFinishReason.ClipDisposed, rig.Engine.GetEntry(first.Value).FinishReason);
        Assert.Equal(AudioFinishReason.ClipDisposed, rig.Engine.GetEntry(second.Value).FinishReason);

        // The mixer adds the voices up one by one.
        static float Sum(int t)
        {
            float fade = t < 240 ? 1f - ((t + 1) / 240f) : 0f;
            return fade + (0.5f * fade) + 1f;
        }
    }

    [Fact]
    public void DisposedClip_GetsOneStopPerVoice()
    {
        // Nothing renders here. A voice that is reported finished needs no stop, and neither does one on another clip.
        using EngineRig rig = new();
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 3);
        _ = rig.PlayMany(rig.Clip(), 1);
        rig.Engine.Update();
        Assert.Equal(4, rig.TakeCommands().Count);
        rig.Finish(voices[1]);
        clip.Dispose();
        for (int i = 0; i < 3; i++)
        {
            rig.Engine.Update();
        }

        List<AudioCommand> commands = rig.TakeCommands();

        Assert.Equal([voices[0].Value, voices[2].Value], commands.Select(command => command.Voice));
        Assert.All(commands, command =>
        {
            Assert.Equal((AudioCommandKind.Stop, 0L), (command.Kind, command.Frame));
            Assert.Equal([0u, 0u, 0u, 0u, 0u, 6u, 0u, 0u], ((ReadOnlySpan<uint>)command.Parameters).ToArray());
        });

        // The next voice of a slot gets its own.
        rig.Finish(voices[0]);
        rig.Engine.Update();
        AudioClip next = rig.Clip();
        _ = rig.PlayMany(next, 2);
        next.Dispose();
        rig.Engine.Update();
        Assert.Equal(2, rig.TakeCommands().Count(command => command.Kind == AudioCommandKind.Stop));
    }

    // The game's own stop is made in the update before the clip is disposed or in the one after it, all in one block.
    [Theory]
    [InlineData(false, 100_000L, 0f)]       // the disposal ends it sooner
    [InlineData(false, 0L, 2f)]
    [InlineData(true, 100_000L, 0f)]        // a later stop can't keep the clip's memory
    [InlineData(true, long.MaxValue, 60f)]
    [InlineData(true, 0L, 0f)]
    public void DisposedClip_IsLeftAtOnce_WhateverTheGameAsks(bool stopAfter, long at, float seconds)
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(700)));
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { Loops = -1 });
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        for (int i = 0; i < 2; i++)
        {
            if (stopAfter == (i == 1))
            {
                Assert.True(rig.Engine.Stop(voice, new AudioTime(at), seconds));
            }
            else
            {
                clip.Dispose();
            }

            rig.Engine.Update();
        }

        float[] gains = Gains(BlockFrames, 0, 240);
        AssertFrames(BlockFrames, t => (gains[t], gains[t]), rig.Render(BlockFrames));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
        rig.Engine.Update();
        Assert.Equal(AudioFinishReason.ClipDisposed, rig.Engine.GetEntry(voice.Value).FinishReason);
    }

    [Fact]
    public void DisposedClip_AfterAShorterFadeOut_KeepsItsReason()
    {
        // At 96 kHz the first fade-out is still running when the clip is disposed, and ends before the clip's own would.
        using EngineRig rig = new(sampleRate: 96_000);
        AudioClip clip = rig.Clip(frames: 3_000);
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.Stop(voice));
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        clip.Dispose();
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);

        rig.Engine.Update();
        Assert.Equal(0, rig.Engine.LiveVoices);
        Assert.Equal(AudioFinishReason.Stopped, rig.Engine.GetEntry(voice.Value).FinishReason);
    }

    [Fact]
    public void DisposedClip_QueueCantGrow_StopsWithTheNextUpdate()
    {
        // The queue is full, so the first stop needs a growth, which fails. The calls made before still reach the mixer. The
        // rest of the update waits for the next one: a finished voice, and the 256 frames mixed by now.
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 256);
        rig.Finish(voices[0]);
        rig.SkipTo(BlockFrames);
        clip.Dispose();
        rig.Allocator.FailAfter = 0;

        _ = Assert.Throws<InsufficientMemoryException>(rig.Engine.Update);

        Assert.Equal((256, AudioTime.Immediate), (rig.Engine.LiveVoices, rig.Engine.Time));
        List<AudioCommand> plays = rig.TakeCommands();
        Assert.Equal(256, plays.Count);
        Assert.All(plays, command => Assert.Equal(AudioCommandKind.Play, command.Kind));
        rig.Engine.Update();
        Assert.Equal((255, new AudioTime(BlockFrames)), (rig.Engine.LiveVoices, rig.Engine.Time));
        List<AudioCommand> stops = rig.TakeCommands();
        Assert.Equal(voices.Skip(1).Select(voice => voice.Value), stops.Select(command => command.Voice));
        Assert.All(stops, command => Assert.Equal(AudioCommandKind.Stop, command.Kind));
    }

    [Fact]
    public void DisposedClip_FreedOnTheOwnerThread()
    {
        // The other thread renders. This one disposes every third clip before the mixer knows of it, and the others once it
        // has seen them play. Half of the clips repeat for good. The rest play up to 16 times, so they can end by themselves
        // while their stop is on its way. The engine frees a clip's samples as soon as it sees the voice finished: they are 1
        // until then and NaN after it.
        const int Plays = 2_000;
        using KeepingAllocator memory = new(reuse: false);
        using EngineRig rig = new(maxVoices: 1);
        int right = 0;

        (_, long nans, _) = RenderDuring(rig, goesOn =>
        {
            for (int i = 0; i < Plays && goesOn(); i++)
            {
                bool pending = i % 3 == 0;
                int loops = i % 2 == 0 ? -1 : i % 16;
                AudioVoice voice;
                using (var clip = AudioClip.Create(Ones(1 + (i % 600)), new AudioFormat(48_000, 2), memory))
                {
                    voice = rig.Engine.Play(clip, new AudioPlayOptions { Loops = loops });
                    if (!pending)
                    {
                        rig.Engine.Update();
                    }

                    while (!pending && rig.Engine.GetState(voice) == AudioVoiceState.Pending && goesOn())
                    {
                        // Spins: the rendering thread hasn't reported the voice yet.
                    }
                }

                while (rig.Engine.LiveVoices > 0 && goesOn())
                {
                    rig.Engine.Update();
                }

                AudioFinishReason reason = rig.Engine.GetEntry(voice.Value).FinishReason;
                bool expected = reason == AudioFinishReason.ClipDisposed || (reason == AudioFinishReason.Ended && !pending && loops >= 0);
                right += expected && memory.Live == 0 ? 1 : 0;
            }
        });

        Assert.Equal((Plays, 0L), (right, nans));
        Assert.Equal([Environment.CurrentManagedThreadId], memory.FreeingThreads);
    }

    [Fact]
    public void DisposedClips_DoNotAllocate()
    {
        // One clip is disposed in each frame, and the engine stops its voice, collects it and frees the samples.
        const int Frames = 200;
        using EngineRig rig = new(maxVoices: 256);
        HeapAllocator memory = new();
        AudioClip[] clips =
            [.. Enumerable.Range(0, Frames + 10).Select(_ => AudioClip.Create(Ones(700), new AudioFormat(48_000, 2), memory))];
        foreach (AudioClip clip in clips)
        {
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Loops = -1 });
        }

        float[] block = new float[BlockFrames * 2];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        Run(clips.AsSpan(0, 10));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(clips.AsSpan(10));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(0, rig.Engine.LiveVoices);

        void Run(ReadOnlySpan<AudioClip> clips)
        {
            foreach (AudioClip clip in clips)
            {
                clip.Dispose();
                rig.Engine.Update();
                rig.RenderInto(block);
                rig.Engine.Update();
            }
        }
    }

    /// <summary>
    /// The gains of a voice's first frames: 1, then through each fade-out, given as its first frame and its length, from the
    /// gain of the frame before it.
    /// </summary>
    private static float[] Gains(int frames, params int[] fades)
    {
        float[] gains = [.. Enumerable.Repeat(1f, frames)];
        for (int i = 0; i < fades.Length; i += 2)
        {
            float from = fades[i] == 0 ? 1f : gains[fades[i] - 1];
            for (int t = fades[i]; t < frames; t++)
            {
                int k = t - fades[i] + 1;
                gains[t] = k < fades[i + 1] ? from - (from * (k / (float)fades[i + 1])) : 0f;
            }
        }

        return gains;
    }
}
