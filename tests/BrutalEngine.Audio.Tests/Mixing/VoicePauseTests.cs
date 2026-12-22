using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>Pausing and resuming voices: the 5 ms ramps, and what a paused voice keeps. Compared exactly.</summary>
public sealed class VoicePauseTests
{
    // The ramp of 5 ms ends inside a block, with a block, and in the block after the pause.
    [Theory]
    [InlineData(48_000, 240)]
    [InlineData(51_200, 256)]
    [InlineData(96_000, 480)]
    public void PauseAndResume_KeepThePlace(int sampleRate, int ramp)
    {
        // Paused from frame 256 on, for 1,000 frames: the next block, which takes the resume, starts at 1,280.
        const int Pause = BlockFrames;
        const int Resume = 5 * BlockFrames;
        using EngineRig rig = new(sampleRate: sampleRate);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 3_000), new AudioPlayOptions());
        List<float> samples = [];
        for (int block = 0; block < 9; block++)
        {
            // A call that asks for what the voice does already changes nothing, during a ramp either.
            bool paused = block is >= 1 and < 5;
            Assert.True(rig.Engine.SetPaused(voice, paused));
            rig.Engine.Update();
            samples.AddRange(rig.Render(BlockFrames));

            bool silent = paused && (block + 1) * BlockFrames >= Pause + ramp;
            Assert.Equal(silent ? AudioVoiceState.Paused : AudioVoiceState.Playing, rig.Engine.GetState(voice));
        }

        AssertFrames(
            9 * BlockFrames,
            t => t switch
            {
                < Pause => RampFrame(t),
                < Resume => t - Pause < ramp ? RampFrame(t, 1f - ((t - Pause + 1) / (float)ramp)) : default,
                _ => RampFrame(Pause + ramp + t - Resume, Math.Min((t - Resume + 1) / (float)ramp, 1f)),
            },
            [.. samples]);
    }

    // One call per block, each in the middle of the ramp before it: 5 ms are just under two blocks, or just under four. A
    // pause finds the gain at 0.75 in the first row and at 0.41 in the second one. The clip plays on all the time.
    [Theory]
    [InlineData(96_000, 480, new[] { false, true, false, true, true, true })]
    [InlineData(192_000, 960, new[] { false, true, true, true, false, true, true, true, true, true })]
    public void Resume_DuringTheRamp_TurnsBack(int sampleRate, int ramp, bool[] calls)
    {
        using EngineRig rig = new(sampleRate: sampleRate);
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(4_000))), new AudioPlayOptions());
        List<float> samples = [];
        List<float> gains = [];
        (float from, float to, int done) = (1f, 1f, ramp);
        foreach (bool paused in calls)
        {
            Assert.True(rig.Engine.SetPaused(voice, paused));
            rig.Engine.Update();
            samples.AddRange(rig.Render(BlockFrames));

            // Only a change starts a ramp, from the last gain. It takes 5 ms, whatever is left to go.
            float asked = paused ? 0f : 1f;
            (from, to, done) = asked == to ? (from, to, done) : (gains[^1], asked, 0);
            for (int i = 0; i < BlockFrames; i++)
            {
                done++;
                gains.Add(done < ramp ? from + ((to - from) * (done / (float)ramp)) : to);
            }

            Assert.Equal(gains[^1] == 0f ? AudioVoiceState.Paused : AudioVoiceState.Playing, rig.Engine.GetState(voice));
        }

        Assert.Equal(0f, gains[^1]);
        AssertFrames(gains.Count, t => (gains[t], gains[t]), [.. samples]);
        for (int i = 2; i < samples.Count; i++)
        {
            Assert.InRange(Math.Abs(samples[i] - samples[i - 2]), 0f, (1f / ramp) + 1e-6f);
        }
    }

    [Fact]
    public void PauseAndResume_InOneBlock_ChangeNothing()
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 1_000), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.SetPaused(voice, true));
        Assert.True(rig.Engine.SetPaused(voice, false));
        rig.Engine.Update();

        AssertFrames(BlockFrames, t => RampFrame(BlockFrames + t), rig.Render(BlockFrames));
    }

    // The voice falls silent behind the 256 frames and the ramp it has played. Then it is resumed and paused again in one
    // block, which moves nothing: neither when less of the clip is left than a ramp's length, nor block after block.
    [Theory]
    [InlineData(48_000, 240, 3_000, 1)]
    [InlineData(96_000, 480, 3_000, 1)]
    [InlineData(48_000, 240, 3_000, 4)]
    [InlineData(96_000, 480, 3_000, 4)]
    [InlineData(48_000, 240, 600, 1)]
    [InlineData(96_000, 480, 800, 4)]
    public void ResumeAndPause_InOneBlock_KeepThePlace(int sampleRate, int ramp, int clipFrames, int pairs)
    {
        using EngineRig rig = new(sampleRate: sampleRate);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, clipFrames), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.SetPaused(voice, true));
        rig.Engine.Update();
        _ = rig.Render(2 * BlockFrames);
        for (int i = 0; i < pairs; i++)
        {
            Assert.True(rig.Engine.SetPaused(voice, false));
            Assert.True(rig.Engine.SetPaused(voice, true));
            rig.Engine.Update();
            Assert.All(rig.Render(BlockFrames), sample => Assert.Equal(0f, sample));
            Assert.Equal(AudioVoiceState.Paused, rig.Engine.GetState(voice));
        }

        Assert.True(rig.Engine.SetPaused(voice, false));
        rig.Engine.Update();

        int place = BlockFrames + ramp;
        AssertFrames(
            2 * BlockFrames,
            t => place + t < clipFrames ? RampFrame(place + t, Math.Min((t + 1) / (float)ramp, 1f)) : default,
            rig.Render(2 * BlockFrames));
    }

    // The voice is paused before its first frame, by its options or by a call, and resumed when `resume` frames are mixed.
    // It makes its first sound at `first`, from its start frame: at once, for nothing has to be hidden, or fading in.
    [Theory]
    [InlineData(0, 1_024, 0f, 1_024)]
    [InlineData(0, 1_024, 0.005f, 1_024)]
    [InlineData(300, 1_024, 0f, 1_024)]        // the start passes while the voice is paused
    [InlineData(1_023, 1_024, 0.005f, 1_024)]
    [InlineData(1_024, 1_024, 0f, 1_024)]
    [InlineData(1_100, 1_024, 0f, 1_100)]      // the start is still to come
    [InlineData(2_000, 1_024, 0f, 2_000)]
    [InlineData(300, 0, 0f, 300)]              // resumed in the block that takes the play
    public void StartPaused_WaitsForResume(int startAt, int resume, float fadeIn, int first)
    {
        foreach (bool byCall in (bool[])[false, true])
        {
            using EngineRig rig = new();
            AudioClip clip = Ramp(rig, 3_000);
            AudioPlayOptions options = new() { StartAt = new AudioTime(startAt), StartFrame = 7, FadeInSeconds = fadeIn, StartPaused = !byCall };
            AudioVoice voice = rig.Engine.Play(clip, options);
            Assert.True(!byCall || rig.Engine.SetPaused(voice, true));
            rig.Engine.Update();
            List<float> samples = [.. rig.Render(resume)];
            Assert.Equal(resume > 0 ? AudioVoiceState.Paused : AudioVoiceState.Pending, rig.Engine.GetState(voice));

            Assert.True(rig.Engine.SetPaused(voice, false));
            rig.Engine.Update();
            samples.AddRange(rig.Render(BlockFrames));
            Assert.Equal(first < resume + BlockFrames ? AudioVoiceState.Playing : AudioVoiceState.Pending, rig.Engine.GetState(voice));
            samples.AddRange(rig.Render(2_500 - resume - BlockFrames));

            AssertFrames(
                2_500,
                t => t < first ? default : RampFrame(7 + t - first, fadeIn > 0f ? Math.Min((t - first + 1) / 240f, 1f) : 1f),
                [.. samples]);
            Assert.Equal(0, rig.Engine.Mixer.LateStarts);
        }
    }

    [Fact]
    public void StartPaused_WithAStartThatHasPassed_IsNotLate()
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { StartAt = new AudioTime(100), StartPaused = true });
        rig.Engine.Update();
        Assert.All(rig.Render(1_024), sample => Assert.Equal(0f, sample));
        Assert.True(rig.Engine.SetPaused(voice, false));
        rig.Engine.Update();

        AssertFrames(BlockFrames, t => RampFrame(t), rig.Render(BlockFrames));
        Assert.Equal(0, rig.Engine.Mixer.LateStarts);
    }

    // The game plays for frame 1,100 when 1,024 are mixed, and makes its calls behind that. The mixer has 1,280 when it
    // takes them all in one block. Only a voice that was never paused is late, by 180 frames.
    [Theory]
    [InlineData(new[] { true }, 3_000, 0)]
    [InlineData(new[] { true }, 100, 0)]
    [InlineData(new[] { true, false }, 3_000, 0)]
    [InlineData(new[] { true, false }, 100, 0)]
    [InlineData(new[] { true, false, true }, 100, 0)]
    [InlineData(new[] { false }, 3_000, 180)]
    [InlineData(new bool[0], 3_000, 180)]
    public void Pause_BehindALatePlay_KeepsItFromBeingLate(bool[] calls, int clipFrames, int late)
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        rig.Engine.Update();
        Assert.Equal(new AudioTime(1_024), rig.Engine.Time);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, clipFrames), new AudioPlayOptions { StartAt = new AudioTime(1_100) });
        Assert.All(calls, paused => Assert.True(rig.Engine.SetPaused(voice, paused)));
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        if (calls is [.., true])
        {
            Assert.All(rig.Render(2 * BlockFrames), sample => Assert.Equal(0f, sample));
            Assert.Equal(AudioVoiceState.Paused, rig.Engine.GetState(voice));
            Assert.True(rig.Engine.SetPaused(voice, false));
            rig.Engine.Update();
        }

        AssertFrames(2 * BlockFrames, t => late + t < clipFrames ? RampFrame(late + t) : default, rig.Render(2 * BlockFrames));
        Assert.Equal(late > 0 ? 1 : 0, rig.Engine.Mixer.LateStarts);
    }

    [Theory]
    [InlineData(48_000)]
    [InlineData(44_100)]
    [InlineData(192_000)]
    public void Change_WhilePaused_IsInPlaceAtTheResume(int clipRate)
    {
        // Nothing of the change is left to ramp when the voice sounds again, so only the resume's own ramp is heard. The
        // fade-in of 480 frames is half over at the pause and goes on from there.
        using EngineRig rig = new();
        AudioPlayOptions options = new() { FadeInSeconds = 0.01f, StartFrame = 1 };
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, Ones(4_000)), clipRate), options);
        Assert.True(rig.Engine.SetPaused(voice, false));
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.SetPaused(voice, true));
        rig.Engine.Update();
        _ = rig.Render(2 * BlockFrames);
        Assert.True(rig.Engine.SetVolume(voice, 0.5f));
        Assert.True(rig.Engine.SetPan(voice, 1f));
        rig.Engine.Update();
        Assert.All(rig.Render(BlockFrames), sample => Assert.Equal(0f, sample));
        Assert.True(rig.Engine.SetPaused(voice, false));
        rig.Engine.Update();

        // 256 frames before the pause and 240 of its ramp: past the fade-in's end.
        AssertFrames(BlockFrames, t => (0f, 0.5f * Math.Min((t + 1) / 240f, 1f)), rig.Render(BlockFrames));
    }
}
