using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Audio.Tests.Mixing;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>What is heard of a stream. The rows make the worker's passes themselves, one before each block.</summary>
public sealed class StreamVoiceTests
{
    // Each row plays the same samples as a clip and as a stream, and compares every sample and event. The last rows are the
    // most and the fewest frames a block can need.
    [Theory]
    [InlineData(1, 48_000, 48_000, 1f, 20_000, "plain")]
    [InlineData(2, 48_000, 48_000, 1f, 40_000, "plain")]
    [InlineData(1, 48_000, 48_000, 0.75f, 20_000, "plain")]
    [InlineData(2, 48_000, 48_000, 0.75f, 20_000, "plain")]
    [InlineData(1, 48_000, 48_000, 1f, 20_000, "options")]
    [InlineData(2, 44_100, 48_000, 0.75f, 20_000, "options")]
    [InlineData(1, 48_000, 48_000, 0.75f, 20_000, "stop")]
    [InlineData(2, 48_000, 48_000, 1f, 20_000, "stop")]
    [InlineData(2, 48_000, 48_000, 1f, 20_000, "pause")]
    [InlineData(1, 48_000, 48_000, 0.75f, 30_000, "changes")]
    [InlineData(2, 48_000, 48_000, 0.75f, 20_000, "pitch and stop")]
    [InlineData(2, 48_000, 48_000, 1.7f, 1, "plain")]
    [InlineData(1, 48_000, 48_000, 1f, 4_096, "plain")]
    [InlineData(1, 192_000, 22_050, 4f, 200_000, "options")]
    [InlineData(2, 8_000, 192_000, 0.25f, 300, "plain")]
    public void Stream_SoundsLikeTheClip(int channels, int rate, int mixRate, float pitch, int frames, string what)
    {
        (float[] Samples, List<AudioEvent> Events, long LateStarts) clip = Play(false), stream = Play(true);

        Assert.Equal(clip.Samples, stream.Samples);
        Assert.Equal(clip.Events, stream.Events);
        Assert.Equal((AudioEventKind.VoiceFinished, 1), (stream.Events[0].Kind, stream.Events.Count));
        Assert.Contains(stream.Samples, sample => sample != 0f);
        Assert.Equal(0, stream.LateStarts);

        (float[], List<AudioEvent>, long) Play(bool isStream)
        {
            using EngineRig rig = new(sampleRate: mixRate);
            AudioPlayOptions options = new() { Pitch = pitch, StartAt = new AudioTime(what == "options" ? 300 : 0) };
            if (what is "options" or "stop")
            {
                options = options with { Volume = 0.5f, Pan = -0.4f, FadeInSeconds = 0.02f };
            }

            AudioVoice voice = isStream
                ? rig.Engine.Play(Source(channels, rate, frames), options)
                : rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(channels, [.. Enumerable.Range(0, frames * channels).Select(i => Wave(i))]), rate), options);
            List<float> samples = [.. rig.RenderStreams(1_024)];
            switch (what)
            {
                case "stop":
                    Assert.True(rig.Engine.Stop(voice, new AudioTime(2_345), 0.05f));
                    break;
                case "pitch and stop":
                    // The stop comes inside the block in which the pitch ramps.
                    Assert.True(rig.Engine.SetPitch(voice, 4f) && rig.Engine.Stop(voice, new AudioTime(1_124), 0.05f));
                    break;
                case "pause":
                    Assert.True(rig.Engine.SetPaused(voice, true));
                    samples.AddRange(rig.RenderStreams(2_048));
                    Assert.True(rig.Engine.SetPaused(voice, false));
                    break;
                case "changes":
                    Assert.True(rig.Engine.SetPitch(voice, 2.5f) && rig.Engine.SetVolume(voice, 0.25f) && rig.Engine.SetPan(voice, 0.7f));
                    samples.AddRange(rig.RenderStreams(2_048));
                    Assert.True(rig.Engine.SetPitch(voice, 0.3f));
                    break;
                default:
                    break;
            }

            int most = (int)(frames * 4L * mixRate / rate) + 4_096;
            for (int i = 0; rig.Engine.IsPlaying(voice); i += 4_096)
            {
                Assert.True(i <= most * 2, "The voice doesn't end.");
                samples.AddRange(rig.RenderStreams(4_096));
            }

            _ = rig.RenderStreams(256);
            return ([.. samples], rig.Events, rig.Engine.Mixer.LateStarts);
        }
    }

    // A clip of 300 frames that repeats 5 times from frame 100 on, played from frame 7, or from its first.
    [Theory]
    [InlineData(1f, 7)]
    [InlineData(0.75f, 0)]
    public void Loop_HasNoGap(float pitch, int startFrame)
    {
        AudioPlayOptions options = new() { Pitch = pitch, StartFrame = startFrame, LoopStartFrame = 100, Loops = 5 };
        using EngineRig clipRig = new();
        AudioVoice clip = clipRig.Engine.Play(clipRig.Clip(ClipPayloadWriter.Float32(2, [.. Enumerable.Range(0, 600).Select(i => Wave(i))])), options);
        float[] expected = clipRig.RenderStreams(4_096);

        // The source makes the whole sequence.
        List<string> calls = [];
        List<int> order = MixerTests.PlayOrder(300, startFrame, 100, 5, int.MaxValue);
        using EngineRig rig = new();
        ScriptedSource source = new("a", calls, order.Count) { Sample = i => Wave((order[(int)(i / 2)] * 2) + (i % 2)) };
        AudioVoice voice = rig.Engine.Play(source, options);

        Assert.Equal(expected, rig.RenderStreams(4_096));
        Assert.Equal($"a Start {startFrame} 5 100", calls[0]);
        Assert.Equal(clip, voice);
        Assert.Equal(clipRig.Events, rig.Events);
        long end = (long)Math.Ceiling(order.Count / pitch);
        Assert.Equal([Finished(voice, AudioFinishReason.Ended, end)], rig.Events);
    }

    // Where the source fails, whether there is room for the error, and the good frames before it.
    [Theory]
    [InlineData("start", false, 0)]
    [InlineData("start", true, 0)]
    [InlineData("first read", false, 0)]
    [InlineData("third read", false, 8_192)]
    [InlineData("third read", true, 8_192)]
    public void Failure_EndsTheVoice(string where, bool isDropped, int good)
    {
        EngineError error = new(ErrorKind.Io, "disk gone", nativeCode: 7);
        using EngineRig rig = new();
        ScriptedSource source = new("a", null, 100_000, channels: 1)
        {
            Sample = i => Wave(i),
            OnStart = () => where == "start" ? Fail() : Result.Success,
            OnRead = (before, given) => before == good ? Fail() : given,
        };
        AudioVoice voice = rig.Engine.Play(source, new AudioPlayOptions { StartAt = new AudioTime(300), Pan = -1f });
        float[] samples = rig.RenderStreams(9_216);

        Assert.Equal(Enumerable.Range(0, 9_216).Select(t => t >= 300 && t < 300 + good ? Wave(t - 300) : 0f), samples.Where((_, i) => i % 2 == 0));
        AudioEvent failed = new(AudioEventKind.StreamFailed, voice, AudioFinishReason.None, AudioTime.Immediate, error);
        AudioEvent finished = Finished(voice, AudioFinishReason.Failed, 300 + good);
        Assert.Equal(isDropped ? [finished] : [failed, finished], rig.Events);
        Assert.Equal(isDropped ? 1 : 0, rig.Engine.DroppedEvents);
        Assert.Equal(1, source.Disposals);

        EngineError Fail()
        {
            if (isDropped)
            {
                rig.FillStreamEvents();
            }

            return error;
        }
    }

    [Fact]
    public void LateStart_LosesNothing()
    {
        // The start frame has passed when the mixer takes the voice. A clip would skip 724 frames and that much of its fade-in.
        using EngineRig rig = new();
        _ = rig.RenderStreams(1_024);
        AudioVoice voice = rig.Engine.Play(Source(1, 48_000, 2_000), new AudioPlayOptions { StartAt = new AudioTime(300), Pan = -1f, FadeInSeconds = 0.02f });

        float[] samples = rig.RenderStreams(2_304);

        Assert.Equal(
            Enumerable.Range(0, 2_304).Select(t => t < 2_000 ? Wave(t) * Math.Min(1f, (t + 1) / 960f) : 0f),
            samples.Where((_, i) => i % 2 == 0));
        Assert.Equal(1, rig.Engine.Mixer.LateStarts);
        Assert.Equal([Finished(voice, AudioFinishReason.Ended, 3_024)], rig.Events);
    }

    [Fact]
    public void BeforeItsFormatIsKnown_IsPending()
    {
        // The worker makes no pass for two blocks. What is asked of the voice meanwhile counts from its first frame on.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Source(1, 24_000, 1_000), new AudioPlayOptions());
        rig.Engine.Update();
        Assert.All(rig.Render(256), sample => Assert.Equal(0f, sample));
        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(voice));
        Assert.True(rig.Engine.SetPitch(voice, 2f) && rig.Engine.SetPan(voice, 1f) && rig.Engine.SetVolume(voice, 0.5f));
        rig.Engine.Update();
        Assert.All(rig.Render(256), sample => Assert.Equal(0f, sample));

        float[] samples = rig.RenderStreams(1_024);

        // 24,000 Hz at twice the speed are the output's frames, and a mono sound has all of its power on the right.
        Assert.Equal(Enumerable.Range(0, 1_024).SelectMany(t => new[] { 0f, t < 1_000 ? Wave(t) * 0.5f : 0f }), samples);
        Assert.Equal(0, rig.Engine.Mixer.LateStarts);
    }

    // How many output frames the 16,384 frames of a full ring are enough for. At 0.75 the last frames wait for those behind them,
    // and at 2.75 the voice's next place is half a frame behind the end, which isn't known by then.
    [Theory]
    [InlineData(1f, 20_000, 16_384)]
    [InlineData(0.75f, 20_000, 21_843)]
    [InlineData(2.75f, 16_384, 5_958)]
    public void EmptyRing_IsSilent(float pitch, int frames, int played)
    {
        using EngineRig clipRig = new();
        _ = clipRig.Engine.Play(clipRig.Clip(ClipPayloadWriter.Float32(2, [.. Enumerable.Range(0, frames * 2).Select(i => Wave(i))])), new AudioPlayOptions { Pitch = pitch });
        float[] clip = clipRig.RenderStreams(32_768);
        int length = (int)clipRig.Events[0].Time.Frame;

        // Between the first block and frame 22,528 the worker makes no pass.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Source(2, 48_000, frames), new AudioPlayOptions { Pitch = pitch });
        float[] samples = [.. rig.RenderStreams(256), .. rig.Render(22_272), .. rig.RenderStreams(10_240)];

        // The voice goes on where it was.
        float[] expected = new float[samples.Length];
        clip.AsSpan(0, played * 2).CopyTo(expected);
        clip.AsSpan(played * 2, (length - played) * 2).CopyTo(expected.AsSpan(22_528 * 2));
        Assert.Equal(expected, samples);
        Assert.Equal([Finished(voice, AudioFinishReason.Ended, 22_528 + length - played)], rig.Events);
    }

    [Fact]
    public void EmptyRing_FadesGoOn()
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Source(2, 48_000, 100_000), new AudioPlayOptions());
        _ = rig.RenderStreams(256);
        _ = rig.Render(16_384);

        Assert.True(rig.Engine.SetPaused(voice, true));
        rig.Engine.Update();
        _ = rig.Render(256);
        Assert.Equal(AudioVoiceState.Paused, rig.Engine.GetState(voice));
        Assert.True(rig.Engine.SetPaused(voice, false) && rig.Engine.Stop(voice, new AudioTime(17_500), 0.05f));
        rig.Engine.Update();
        _ = rig.Render(4_096);
        rig.Engine.Update();

        Assert.Equal([Finished(voice, AudioFinishReason.Stopped, 19_900)], rig.Engine.Events.ToArray());
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        // The owner's calls, the worker's passes and the mixer's blocks, all on this thread. One stream is copied, the other
        // one resampled.
        using EngineRig rig = new(maxStreams: 2);
        AudioVoice[] voices =
            [rig.Engine.Play(Endless(1), new AudioPlayOptions()), rig.Engine.Play(Endless(2), new AudioPlayOptions { Pitch = 0.75f })];
        float[] block = new float[512];

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        Run(100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        Run(1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.All(voices, voice => Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice)));
        Assert.Contains(block, sample => sample != 0f);

        void Run(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                rig.Engine.Update();
                rig.Engine.Streams.RunOnce();
                rig.RenderInto(block);
            }
        }

        static ScriptedSource Endless(int channels) => new("a", null, long.MaxValue / 4, channels) { Sample = static i => i % 100 };
    }

    /// <summary>A sample from -5,000 to 5,006, never the same as those around it.</summary>
    internal static float Wave(long i) => (i * 7_919 % 10_007) - 5_000;

    internal static ScriptedSource Source(int channels, int rate, int frames) => new("a", null, frames, channels, rate) { Sample = i => Wave(i) };

    internal static AudioEvent Finished(AudioVoice voice, AudioFinishReason reason, long frame) =>
        new(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(frame), null);
}
