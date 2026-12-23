using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// What a play does when every voice is in use: which voice it takes the slot of, how that one falls silent and lets go of
/// its clip, and when the play is rejected. The voices that lose their slot sound on the left side, the new ones on the right.
/// </summary>
public sealed class VoiceStealingTests
{
    // The voices' priorities in the order they were played, the new voice's, and the number of the voice it takes; -1 is none.
    [Theory]
    [InlineData(new[] { 10, 5, 5, 20 }, 5, 1)]
    [InlineData(new[] { 10, 5, 5, 20 }, 4, -1)]
    [InlineData(new[] { 10, 5, 5, 20 }, 20, 1)]
    [InlineData(new[] { 5, 10, 20, 4 }, 255, 3)]
    [InlineData(new[] { 4, 10, 20, 5 }, 4, 0)]
    [InlineData(new[] { 255, 0, 255, 0 }, 0, 1)]
    [InlineData(new[] { 1, 1, 1, 1 }, 0, -1)]
    [InlineData(new[] { 255, 255, 255, 255 }, 255, 0)]
    [InlineData(new[] { 255, 255, 255, 255 }, 254, -1)]
    public void Candidate_LowestThenOldest(int[] priorities, int priority, int taken)
    {
        // Four voices before them end one by one, so the slots come up in another order than theirs: 2, 0, 3, 1.
        using EngineRig rig = new(maxVoices: 4);
        AudioClip clip = rig.Clip();
        AudioVoice[] before = rig.PlayMany(clip, 4);
        foreach (int slot in (int[])[2, 0, 3, 1])
        {
            rig.Finish(before[slot]);
            rig.Engine.Update();
        }

        AudioVoice[] voices = [.. priorities.Select(p => rig.Engine.Play(clip, new AudioPlayOptions { Priority = (byte)p }))];
        Assert.Equal([2u, 0u, 3u, 1u], voices.Select(voice => voice.Value.Index));

        AudioVoice next = rig.Engine.Play(clip, new AudioPlayOptions { Priority = (byte)priority });

        Assert.Equal(taken >= 0, rig.Engine.IsPlaying(next));
        Assert.Equal(taken >= 0 ? new Handle(voices[taken].Value.Index, 3) : new Handle(4, 1), next.Value);
        Assert.Equal(Enumerable.Range(0, 4).Where(i => i != taken), Enumerable.Range(0, 4).Where(i => rig.Engine.IsPlaying(voices[i])));
        Assert.Equal(taken >= 0 ? (1, 0) : (0, 1), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(4, rig.Engine.LiveVoices);
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(192_000)]
    public void StolenHandle_IsFinished(int sampleRate)
    {
        using EngineRig rig = new(maxVoices: 1, sampleRate: sampleRate);
        AudioVoice stolen = rig.Engine.Play(Side(rig, 0), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(stolen));

        AudioVoice next = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());

        // The same slot under another handle. The game can't reach the stolen voice any more.
        Assert.Equal(new Handle(0, 2), next.Value);
        Assert.Equal(1, rig.Engine.StagedCommands);
        AssertFinished(rig, stolen);
        Assert.Equal(1, rig.Engine.StagedCommands);

        // The mixer goes on with it until it takes the play, and what it reports by then isn't the new voice's.
        AssertFrames(BlockFrames, _ => (1f, 0f), rig.Render(BlockFrames));
        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(next));

        // The fade takes one block at 48 kHz and four at 192 kHz, and leaves the slot's completion word alone all the time.
        rig.Engine.Update();
        for (int i = 0; i < 5; i++)
        {
            _ = rig.Render(BlockFrames);
            rig.Engine.Update();
            Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(next));
            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(stolen));
        }

        Assert.Equal(1, rig.Engine.LiveVoices);
        Assert.True(rig.Engine.SetPaused(next, true));
        rig.Engine.Update();
        _ = rig.Render(4 * BlockFrames);
        Assert.Equal(AudioVoiceState.Paused, rig.Engine.GetState(next));
    }

    [Fact]
    public void StolenVoice_EndsBeforeTheMixerKnows()
    {
        // The clip ends in a block that is mixed after the steal and before its play is published. The word then says that the
        // slot's last voice has finished, and the new one isn't that.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = Side(rig, 0, frames: 300);
        _ = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        AudioVoice next = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());

        AssertFrames(BlockFrames, t => (t < 44 ? 1f : 0f, 0f), rig.Render(BlockFrames));
        rig.Engine.Update();

        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(next));
        Assert.Equal((1, 0), (rig.Engine.LiveVoices, EngineRig.VoiceReferences(clip)));
        AssertFrames(BlockFrames, _ => (0f, 1f), rig.Render(BlockFrames));
    }

    // What the voice does when its slot is taken 256 frames after its start, its gain by then, and the frames it falls in.
    [Theory]
    [InlineData("plays", 48_000, 1f, 240)]
    [InlineData("plays", 44_100, 1f, 221)]
    [InlineData("plays", 192_000, 1f, 960)]                             // over four blocks
    [InlineData("quiet", 48_000, 0.5f, 240)]
    [InlineData("fades in", 48_000, 256f / 480f, 240)]
    [InlineData("fades out over 2 s", 48_000, 1f - (255f / 96_000f), 240)]
    [InlineData("fades out for 184 more", 48_000, 184f / 240f, 184)]    // its own end comes sooner
    [InlineData("stop to come", 48_000, 1f, 240)]
    [InlineData("stopped with the steal", 48_000, 1f, 240)]
    [InlineData("disposed with the steal", 48_000, 1f, 240)]
    public void StolenVoice_FadesOut(string what, int sampleRate, float gain, int frames)
    {
        using EngineRig rig = new(maxVoices: 1, sampleRate: sampleRate);
        AudioClip clip = Side(rig, 0);
        AudioPlayOptions options = new() { Volume = what == "quiet" ? 0.5f : 1f, FadeInSeconds = what == "fades in" ? 0.01f : 0f };
        AudioVoice stolen = rig.Engine.Play(clip, options);
        (long at, float seconds) = what switch
        {
            "fades out over 2 s" => (1, 2f),
            "fades out for 184 more" => (200, 0f),
            "stop to come" => (300, 0f),
            _ => (long.MaxValue, 0f),
        };
        Assert.True(rig.Engine.Stop(stolen, new AudioTime(at), seconds));
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(what != "stopped with the steal" || rig.Engine.Stop(stolen, AudioTime.Immediate, 2f));
        if (what == "disposed with the steal")
        {
            clip.Dispose();
            rig.Engine.Update();
        }

        _ = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());

        // Commands for the stolen voice behind the steal: they reach neither its fade nor the new voice.
        AudioCommand late = new() { Kind = AudioCommandKind.SetVolume, Voice = stolen.Value };
        rig.Queue(in late);
        late.Kind = AudioCommandKind.Stop;
        rig.Queue(in late);
        rig.Engine.Update();

        float[] samples = rig.Render(1_024);

        for (int t = 0; t < 1_024; t++)
        {
            Assert.Equal(t < frames - 1 ? gain * (1f - ((t + 1) / (float)frames)) : 0f, samples[t * 2], 1e-6f);
            Assert.Equal(1f, samples[(t * 2) + 1]);
        }
    }

    [Theory]
    [InlineData(48_000, 0)]
    [InlineData(192_000, 256)]
    public void StolenWhilePausing_FadesOut(int sampleRate, int pausedFor)
    {
        // The voice is still heard, and the ramp of its pause goes on under the fade. Each of them takes 5 ms.
        using EngineRig rig = new(maxVoices: 1, sampleRate: sampleRate);
        AudioVoice stolen = rig.Engine.Play(Side(rig, 0), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.SetPaused(stolen, true));
        if (pausedFor > 0)
        {
            rig.Engine.Update();
            _ = rig.Render(pausedFor);
        }

        _ = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());
        rig.Engine.Update();

        float[] samples = rig.Render(1_024);

        float frames = sampleRate / 200f;
        for (int t = 0; t < 1_024; t++)
        {
            float fade = Math.Max(0f, 1f - ((t + 1) / frames));
            float pause = Math.Max(0f, 1f - ((pausedFor + t + 1) / frames));
            Assert.Equal(fade * pause, samples[t * 2], 1e-6f);
            Assert.Equal(1f, samples[(t * 2) + 1]);
        }
    }

    [Theory]
    [InlineData("volume", 0.5f)]
    [InlineData("pan", 0.25f)]
    public void ChangedWithTheSteal_StillRamps(string what, float to)
    {
        // The change ramps over the block, 256 frames, and the fade falls to 0 within 240 of them.
        using EngineRig rig = new(maxVoices: 1);
        AudioVoice stolen = rig.Engine.Play(Side(rig, 0), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(what == "pan" ? rig.Engine.SetPan(stolen, 1f - to) : rig.Engine.SetVolume(stolen, to));
        _ = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        for (int t = 0; t < BlockFrames; t++)
        {
            float change = 1f + ((to - 1f) * ((t + 1) / 256f));
            Assert.Equal(change * Math.Max(0f, 1f - ((t + 1) / 240f)), samples[t * 2], 1e-6f);
            Assert.Equal(1f, samples[(t * 2) + 1]);
        }
    }

    [Fact]
    public void Fades_EndInAnyOrder()
    {
        // At 192 kHz a fade takes 960 frames. The first of the three stolen voices ends its own fade-out after 193 more.
        using EngineRig rig = new(maxVoices: 3, sampleRate: 192_000);
        AudioClip clip = Side(rig, 0);
        AudioVoice first = rig.Engine.Play(clip, new AudioPlayOptions());
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Volume = 0.5f });
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Volume = 0.25f });
        Assert.True(rig.Engine.Stop(first, new AudioTime(1), 0f));
        rig.Engine.Update();
        _ = rig.Render(768);
        for (int i = 0; i < 3; i++)
        {
            _ = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());
        }

        rig.Engine.Update();
        float[] samples = rig.Render(1_024);

        for (int t = 0; t < 1_024; t++)
        {
            float expected = (0.75f * Math.Max(1f - ((t + 1) / 960f), 0f)) + Math.Max((192 - t) / 960f, 0f);
            Assert.Equal(expected, samples[t * 2], 1e-5f);
            Assert.Equal(3f, samples[(t * 2) + 1]);
        }

        rig.Engine.Update();
        Assert.Equal(0, EngineRig.VoiceReferences(clip));
    }

    [Theory]
    [InlineData(16, 8)]
    [InlineData(40, 10)]
    [InlineData(64, 16)]
    public void NoFadeSlot_Cuts(int maxVoices, int fadeSlots)
    {
        // One voice more than there are fade slots is stolen in one block. The last of them has another volume.
        using EngineRig rig = new(maxVoices);
        AudioClip clip = Side(rig, 0);
        AudioClip next = Side(rig, 1);
        for (int i = 0; i < maxVoices; i++)
        {
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Volume = i == fadeSlots ? 0.5f : 1f });
        }

        rig.Engine.Update();
        AssertBlock(_ => maxVoices - 0.5f, 0);
        Steal(fadeSlots + 1);
        int left = maxVoices - fadeSlots - 1;
        AssertBlock(gain => left + (fadeSlots * gain), fadeSlots + 1);

        // All of them are done by now, so the next one has a slot to fade in.
        Assert.Equal(maxVoices, EngineRig.VoiceReferences(clip));
        rig.Engine.Update();
        Assert.Equal(left, EngineRig.VoiceReferences(clip));
        Steal(1);
        AssertBlock(gain => left - 1 + gain, fadeSlots + 2);

        void Steal(int count)
        {
            for (int i = 0; i < count; i++)
            {
                _ = rig.Engine.Play(next, new AudioPlayOptions());
            }

            rig.Engine.Update();
        }

        void AssertBlock(Func<float, float> leftSide, int rightSide)
        {
            float[] samples = rig.Render(BlockFrames);
            for (int t = 0; t < BlockFrames; t++)
            {
                Assert.Equal(leftSide(Math.Max(1f - ((t + 1) / 240f), 0f)), samples[t * 2], 1e-4f);
                Assert.Equal(rightSide, samples[(t * 2) + 1]);
            }
        }
    }

    [Theory]
    [InlineData("in one block")]
    [InlineData("start to come")]
    [InlineData("start paused")]
    [InlineData("paused")]
    [InlineData("resumed with the steal")]
    public void NeverHeard_IsDropped(string what)
    {
        // Eight voices are silent, and eight more are heard. All lose their slots in one block, the silent ones first, and the
        // eight fade slots are enough: a silent voice takes none.
        using EngineRig rig = new(maxVoices: 16);
        AudioClip silent = Side(rig, 0);
        AudioClip heard = Side(rig, 0);
        AudioPlayOptions options = new() { Priority = 0, StartPaused = what == "start paused", StartAt = new AudioTime(what == "start to come" ? 1_025 : 0) };
        Play(8, heard, new AudioPlayOptions { Priority = 1 });
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        AudioVoice[] voices = Play(8, silent, options);
        if (what != "in one block")
        {
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            SetPaused(what is "paused" or "resumed with the steal");
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            SetPaused(false, what == "resumed with the steal");
        }

        _ = Play(16, Side(rig, 1), new AudioPlayOptions { Priority = 2 });
        rig.Engine.Update();
        float[] samples = rig.Render(2 * BlockFrames);

        for (int t = 0; t < 2 * BlockFrames; t++)
        {
            Assert.Equal(8f * Math.Max(1f - ((t + 1) / 240f), 0f), samples[t * 2], 1e-5f);
            Assert.Equal(16f, samples[(t * 2) + 1]);
        }

        rig.Engine.Update();
        Assert.Equal((0, 0), (EngineRig.VoiceReferences(silent), EngineRig.VoiceReferences(heard)));

        AudioVoice[] Play(int count, AudioClip clip, AudioPlayOptions options) =>
            [.. Enumerable.Range(0, count).Select(_ => rig.Engine.Play(clip, options))];

        void SetPaused(bool paused, bool applies = true)
        {
            foreach (AudioVoice voice in applies && (paused || what == "resumed with the steal") ? voices : [])
            {
                Assert.True(rig.Engine.SetPaused(voice, paused));
            }
        }
    }

    [Theory]
    [InlineData(48_000, 1)]
    [InlineData(192_000, 4)]
    public void ClipReference_OutlivesTheHandle(int sampleRate, int blocks)
    {
        // The game disposes the clip right behind the steal, and the voice plays it for as many blocks as its fade takes.
        using EngineRig rig = new(maxVoices: 1, sampleRate: sampleRate);
        AudioClip clip = Side(rig, 0);
        _ = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.Equal(new Handle(0, 2), rig.Engine.Play(Side(rig, 1), new AudioPlayOptions()).Value);
        clip.Dispose();
        for (int i = 0; i < blocks; i++)
        {
            rig.Engine.Update();
            Assert.Equal((1, 2), (EngineRig.VoiceReferences(clip), rig.ClipMemory.LiveAllocationCount));
            Assert.InRange(rig.Render(BlockFrames)[0], 0.01f, 1f);
        }

        // The mixer is done with the samples, but it is the owner thread that frees them.
        Assert.Equal((1, 2), (EngineRig.VoiceReferences(clip), rig.ClipMemory.LiveAllocationCount));
        rig.Engine.Update();
        Assert.Equal((0, 1), (EngineRig.VoiceReferences(clip), rig.ClipMemory.LiveAllocationCount));
    }

    [Fact]
    public void Dispose_DuringAFade_ReleasesTheReference()
    {
        using EngineRig rig = new(maxVoices: 1, sampleRate: 192_000);
        AudioClip clip = Side(rig, 0);
        _ = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.Equal(new Handle(0, 2), rig.Engine.Play(Side(rig, 1), new AudioPlayOptions()).Value);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        Assert.Equal(1, EngineRig.VoiceReferences(clip));

        rig.Engine.Dispose();

        Assert.Equal(0, EngineRig.VoiceReferences(clip));
    }

    [Fact]
    public void Rejected_StaysFinished()
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = Side(rig, 0);
        AudioClip unheard = Side(rig, 0);
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 10 });
        _ = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 10 });

        AudioVoice rejected = rig.Engine.Play(unheard, new AudioPlayOptions { Priority = 9 });
        AudioVoice other = rig.Engine.Play(unheard, new AudioPlayOptions { Priority = 0 });

        Assert.False(rejected.IsNone);
        Assert.NotEqual(rejected, other);
        AssertFinished(rig, rejected);
        AssertFinished(rig, other);
        Assert.Equal((2, 0), (rig.Engine.StagedCommands, EngineRig.VoiceReferences(unheard)));
        for (int i = 0; i < 1_000; i++)
        {
            Assert.True(rig.Engine.IsPlaying(rig.Engine.Play(clip, new AudioPlayOptions { Priority = 10 })));
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(rejected));
        }

        AssertFinished(rig, rejected);
        Assert.Equal((1_000, 2), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
    }

    [Fact]
    public void FinishedVoice_IsReusedFirst()
    {
        // The first voice has finished, and no update has seen it yet. Both have a higher priority than the new one, which
        // steals neither.
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = Side(rig, 0, frames: 100);
        AudioVoice finished = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 200 });
        AudioVoice playing = rig.Engine.Play(Side(rig, 0), new AudioPlayOptions { Priority = 100 });
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);

        AudioVoice next = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions { Priority = 0 });

        Assert.Equal(new Handle(finished.Value.Index, 2), next.Value);
        Assert.True(rig.Engine.IsPlaying(playing));
        Assert.Equal((0, 0), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        rig.Engine.Update();
        AssertFrames(BlockFrames, _ => (1f, 1f), rig.Render(BlockFrames));
    }

    [Fact]
    public void FullSourceTable_Rejects()
    {
        // The table has 2 x 4 + 8 places, and none is free again before the mixer has run.
        using EngineRig rig = new(maxVoices: 4);
        AudioClip clip = Side(rig, 0);
        Assert.Equal(16, PlayAll());
        Assert.Equal((12, 9_984), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal((4, 16), (rig.Engine.LiveVoices, EngineRig.VoiceReferences(clip)));

        // The mixer takes all 16 plays, drops the 12 stolen voices and plays the other four. No update has seen that yet.
        rig.Engine.Update();
        AssertFrames(BlockFrames, _ => (4f, 0f), rig.Render(BlockFrames));

        Assert.Equal(12, PlayAll());
        Assert.Equal((4, 16), (rig.Engine.LiveVoices, EngineRig.VoiceReferences(clip)));

        int PlayAll() => Enumerable.Range(0, 10_000).Count(_ => rig.Engine.IsPlaying(rig.Engine.Play(clip, new AudioPlayOptions())));
    }

    [Fact]
    public void QueueCantGrow_StealsNothing()
    {
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioClip next = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 256);
        rig.Allocator.FailAfter = 0;

        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Engine.Play(next, new AudioPlayOptions()));

        Assert.All(voices, voice => Assert.True(rig.Engine.IsPlaying(voice)));
        Assert.Equal((0, 0), (rig.Engine.VoicesStolen, EngineRig.VoiceReferences(next)));
        Assert.Equal(new Handle(0, 2), rig.Engine.Play(next, new AudioPlayOptions()).Value);
    }

    [Fact]
    public void LastGeneration_KeepsItsSlot()
    {
        // The first voice has the last handle of its slot, which would be no use to a new one: it takes the second one's.
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = rig.Clip();
        rig.Finish(rig.Engine.Play(clip, new AudioPlayOptions()));
        rig.Engine.Update();
        SetGeneration(Handles(Table(rig.Engine)), 0, uint.MaxValue);
        AudioVoice last = rig.Engine.Play(clip, new AudioPlayOptions());
        Assert.Equal(new Handle(0, uint.MaxValue), last.Value);
        _ = rig.Engine.Play(clip, new AudioPlayOptions());

        Assert.Equal(new Handle(1, 2), rig.Engine.Play(clip, new AudioPlayOptions()).Value);
        Assert.True(rig.Engine.IsPlaying(last));
    }

    [Fact]
    public void StealsAndRejections_DoNotAllocate()
    {
        // Ten steals in a block are two more than there are fade slots, so in every block some voices are cut.
        const int Blocks = 1_000;
        const int Steals = 10;
        using EngineRig rig = new(maxVoices: 16);
        AudioClip clip = Side(rig, 0);
        float[] block = new float[BlockFrames * 2];
        _ = rig.PlayMany(clip, 16);

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int playing = Run(20);
        long before = GC.GetAllocatedBytesForCurrentThread();
        playing += Run(Blocks);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // All plays of a block steal a voice but the last one, which is rejected.
        Assert.Equal(Steals * (Blocks + 20), playing);
        Assert.Equal((Steals * (Blocks + 20), Blocks + 20), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));

        int Run(int blocks)
        {
            int playing = 0;
            for (int i = 0; i < blocks; i++)
            {
                for (int steal = 0; steal < Steals; steal++)
                {
                    playing += rig.Engine.IsPlaying(rig.Engine.Play(clip, new AudioPlayOptions { Loops = -1 })) ? 1 : 0;
                }

                playing += rig.Engine.IsPlaying(rig.Engine.Play(clip, new AudioPlayOptions { Priority = 1 })) ? 1 : 0;
                rig.Engine.Update();
                rig.RenderInto(block);
            }

            return playing;
        }
    }

    [Fact]
    public void RandomPlays_MatchModel()
    {
        int steals = 0;
        int rejections = 0;
        int full = 0;
        int reused = 0;

        // What a step does, a number that picks its values, and how seldom the mixer runs.
        Gen.Select(Gen.Select(Gen.Int[0, 9], Gen.Int[0, 9_999]).Array[150], Gen.Int[1, 12]).Sample(
            (steps, seldom) =>
            {
                using EngineRig rig = new(maxVoices: 3);
                AudioClip[] clips = [Side(rig, 0, 100), Side(rig, 0, 300), Side(rig, 0, 2_000)];

                // Every voice so far, and those of them whose clip still has their reference: 2 x 3 + 8 at most.
                List<Voice> all = [];
                List<Voice> held = [];
                (int Stolen, int Rejected) count = (0, 0);
                foreach ((int step, int number) in steps)
                {
                    if (step < 5)
                    {
                        Play(clips[number % 3], number / 3 % 3 * 127);
                    }
                    else if (step == 5 && all.Count > 0)
                    {
                        Voice voice = all[number % all.Count];
                        Assert.Equal(voice.IsLive && !voice.IsDone, rig.Engine.Stop(voice.Handle));
                        voice.IsEnding = true;
                    }
                    else if (step is 6 or 7)
                    {
                        // The mixer hears of the plays, the stops and the steals so far.
                        rig.Engine.Update();
                        held.ForEach(voice => (voice.IsPublished, voice.EndIsPublished) = (true, voice.IsEnding));
                        Collect();
                    }
                    else if (number % seldom == 0)
                    {
                        // A voice that is stopped or stolen is silent within a block, however it ends.
                        _ = rig.Render(BlockFrames);
                        foreach (Voice voice in held.Where(voice => voice.IsPublished && !voice.IsDone))
                        {
                            voice.FramesLeft -= BlockFrames;
                            voice.IsDone = voice.EndIsPublished || voice.FramesLeft <= 0;
                        }
                    }

                    Assert.Equal(all.Count(voice => voice.IsLive), rig.Engine.LiveVoices);
                    Assert.Equal(clips.Select(clip => (long)held.Count(voice => voice.Clip == clip)), clips.Select(EngineRig.VoiceReferences));
                    Assert.All(all, voice => Assert.Equal(voice.IsLive && !voice.IsDone, rig.Engine.IsPlaying(voice.Handle)));
                    Assert.Equal(count, (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
                }

                rig.Engine.Dispose();
                Assert.All(clips, clip => Assert.Equal(0, EngineRig.VoiceReferences(clip)));
                steals += count.Stolen;
                rejections += count.Rejected;

                void Play(AudioClip clip, int priority)
                {
                    int live = all.Count(voice => voice.IsLive);
                    if (live == 3 || held.Count == 14)
                    {
                        Collect();
                    }

                    // The list is in the order of the plays, and OrderBy keeps it among equals.
                    Voice[] living = [.. all.Where(voice => voice.IsLive)];
                    reused += living.Length < live ? 1 : 0;
                    Voice? stolen = living.Length < 3 ? null : living.OrderBy(voice => voice.Priority).First();
                    bool rejected = held.Count == 14 || stolen?.Priority > priority;
                    full += held.Count == 14 ? 1 : 0;
                    AudioVoice handle = rig.Engine.Play(clip, new AudioPlayOptions { Priority = (byte)priority });
                    if (rejected)
                    {
                        count.Rejected++;
                        Assert.Equal((3u, AudioVoiceState.Finished), (handle.Value.Index, rig.Engine.GetState(handle)));
                        return;
                    }

                    if (stolen is not null)
                    {
                        count.Stolen++;
                        Assert.Equal(stolen.Handle.Value.Index, handle.Value.Index);
                        (stolen.IsLive, stolen.IsEnding) = (false, true);
                    }

                    Voice voice = new(handle, clip, priority) { FramesLeft = (int)clip.FrameCount };
                    all.Add(voice);
                    held.Add(voice);
                }

                void Collect()
                {
                    held.Where(voice => voice.IsDone).ToList().ForEach(voice => voice.IsLive = false);
                    _ = held.RemoveAll(voice => voice.IsDone);
                }
            },
            iter: 300,
            threads: 1);

        Assert.True(steals > 1_000, $"Only {steals} steals.");
        Assert.True(rejections > 1_000, $"Only {rejections} rejections.");
        Assert.True(full > 100, $"Only {full} plays met a full table.");
        Assert.True(reused > 100, $"Only {reused} plays met a finished voice.");
    }

    [Fact]
    public void OwnerAndRenderThread_NoLeak()
    {
        // The other thread renders 20,000 blocks and never waits. It goes on until this one has its steals and new clips
        // too, because on a busy machine this one can get little time during those blocks. This one plays and steals until
        // the other is done, and lets go of each clip as soon as its voice reads finished, which a stolen one does while
        // the mixer still fades it out. The samples are 1, and NaN once they are freed. Four voices and eight fading ones
        // sound at once at most.
        const int Blocks = 20_000;
        const int Steals = 1_000;
        const int Clips = 100;
        const int LimitSeconds = 30;
        using KeepingAllocator memory = new(reuse: false);
        using EngineRig rig = new(maxVoices: 4);
        List<(AudioVoice Voice, AudioClip Clip)> playing = [];
        long outside = 0;
        double sum = 0;
        int blocks = 0;
        bool enough = false;
        Exception? failure = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var watch = Stopwatch.StartNew();
        Thread audio = new(() =>
        {
            try
            {
                float[] block = new float[BlockFrames * 2];
                while ((blocks < Blocks || !Volatile.Read(ref enough))
                    && !stop.IsCancellationRequested && watch.Elapsed < TimeSpan.FromSeconds(LimitSeconds))
                {
                    blocks++;
                    rig.RenderInto(block);
                    foreach (float sample in block)
                    {
                        outside += sample is >= 0f and <= 12.001f ? 0 : 1;
                        sum += sample;
                    }
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        audio.Start();
        AudioClip kept = rig.Clip(ClipPayloadWriter.Float32(2, Ones(300)));
        AudioClip? next = null;
        int created = 0;
        try
        {
            for (int i = 0; audio.IsAlive; i++)
            {
                // One new clip for five blocks, and none after 20,000, because the memory of all of them is kept. A
                // rejected one is played again.
                if (next is null && created * 5L * BlockFrames <= Math.Min(rig.Engine.Time.Frame, Blocks * BlockFrames))
                {
                    next = AudioClip.Create(Ones(1 + (created * 37 % 600)), new AudioFormat(48_000, 2), memory);
                    created++;
                }

                AudioClip clip = next ?? kept;
                AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { Loops = (i % 3) - 1, Priority = (byte)(i % 5) });
                if (rig.Engine.IsPlaying(voice))
                {
                    playing.Add((voice, clip));
                    next = null;
                }

                if (i % 3 == 0)
                {
                    rig.Engine.Update();
                }

                LetGo();
                if (rig.Engine.VoicesStolen > Steals && created > Clips)
                {
                    Volatile.Write(ref enough, true);
                }
            }
        }
        finally
        {
            // Whatever failed above, the rig must not be disposed while the other thread still renders.
            stop.Cancel();
            Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The audio side didn't finish.");
        }

        Assert.Null(failure);
        Assert.True(
            blocks >= Blocks && enough,
            $"Stopped by the limit of {LimitSeconds} s or from outside: {blocks} blocks, {rig.Engine.VoicesStolen} steals, {created} new clips.");
        Assert.Equal(new AudioTime((long)blocks * BlockFrames), rig.Engine.Mixer.NextFrame);
        Assert.Equal((0, 0), (outside, rig.Engine.Mixer.NonFiniteSamples));
        Assert.True(sum > 0);
        Assert.True(rig.Engine.VoicesStolen > Steals, $"Only {rig.Engine.VoicesStolen} steals.");
        Assert.True(created > Clips, $"Only {created} new clips.");

        // Whatever still plays or fades, the engine lets go of every clip.
        rig.Engine.Dispose();
        playing.ForEach(played => played.Clip.Dispose());
        next?.Dispose();
        Assert.Equal((0, 0), (memory.Live, EngineRig.VoiceReferences(kept)));

        void LetGo()
        {
            for (int i = playing.Count - 1; i >= 0; i--)
            {
                if (rig.Engine.GetState(playing[i].Voice) == AudioVoiceState.Finished)
                {
                    if (playing[i].Clip != kept)
                    {
                        playing[i].Clip.Dispose();
                    }

                    playing.RemoveAt(i);
                }
            }
        }
    }

    // A clip that is 1 everywhere on one side and 0 on the other.
    private static AudioClip Side(EngineRig rig, int side, int frames = 3_000) =>
        rig.Clip(ClipPayloadWriter.Float32(2, [.. Enumerable.Range(0, frames * 2).Select(i => i % 2 == side ? 1f : 0f)]));

    // The handle reads finished, and no call reaches the voice.
    private static void AssertFinished(EngineRig rig, AudioVoice voice)
    {
        AudioEngine engine = rig.Engine;
        Assert.Equal(AudioVoiceState.Finished, engine.GetState(voice));
        Assert.False(engine.IsPlaying(voice));
        bool[] results =
        [
            engine.Stop(voice), engine.Stop(voice, new AudioTime(5), 1f), engine.SetPaused(voice, true), engine.SetVolume(voice, 0f),
            engine.SetPitch(voice, 2f), engine.SetPan(voice, 1f), engine.SetPosition(voice, Vector2.One),
        ];
        Assert.All(results, Assert.False);
    }

    // No test can play 4 billion voices: these bind to private and internal members by name at run time.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_voices")]
    private static extern ref VoiceTable Table(AudioEngine engine);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_handles")]
    private static extern ref HandleAllocator Handles(VoiceTable table);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SetGenerationForTesting")]
    private static extern void SetGeneration(HandleAllocator handles, int index, uint generation);

    /// <summary>A voice of the model. It is live while it has its slot, and done once the mixer won't read its clip again.</summary>
    private sealed class Voice(AudioVoice handle, AudioClip clip, int priority)
    {
        public AudioVoice Handle { get; } = handle;

        public AudioClip Clip { get; } = clip;

        public int Priority { get; } = priority;

        public int FramesLeft { get; set; }

        public bool IsLive { get; set; } = true;

        public bool IsPublished { get; set; }

        /// <summary>Whether a stop or another voice's play is to end it, and whether the mixer has been told.</summary>
        public bool IsEnding { get; set; }

        public bool EndIsPublished { get; set; }

        public bool IsDone { get; set; }
    }
}
