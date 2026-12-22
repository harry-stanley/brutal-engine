using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Tests.Engine;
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
    public void SecondStop_OnlyShortens(int[] stops, int[] fades)
    {
        const int Frames = 11_000;
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(700)));
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { Loops = -1 });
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
