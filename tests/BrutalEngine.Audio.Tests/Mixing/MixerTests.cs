using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using BrutalEngine.Audio.Effects;
using BrutalEngine.Audio.Mixing;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core.Logging;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The mixer, rendered through the engine that owns it. Every expected sample is computed here, and compared exactly.
/// </summary>
public sealed class MixerTests
{
    internal const int BlockFrames = 256;

    // The square root of 1/2: what a mono clip in the centre plays at on each side.
    private const float Centre = 0.70710678f;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(255, 0)]
    [InlineData(256, 0)]
    [InlineData(257, 0)]
    [InlineData(1_000, 0)]
    [InlineData(-5, 0)]
    [InlineData(100, 7)]
    [InlineData(255, 299)]
    public void Start_IsFrameExact(long start, int startFrame)
    {
        // No sample of the clip is 0. A start at frame 0 or before is as soon as possible: here, the first block.
        using EngineRig rig = new();
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions { StartAt = new AudioTime(start), StartFrame = startFrame });
        rig.Engine.Update();

        float[] samples = rig.Render(1_400);

        long first = Math.Max(start, 0);
        AssertFrames(1_400, t => t >= first && t < first + 300 - startFrame ? RampFrame(t - first + startFrame) : default, samples);
    }

    [Fact]
    public void Play_DuringABlock_StartsWithTheNext()
    {
        // The first block is made already, 156 frames of it still to come, when the play reaches the mixer.
        using EngineRig rig = new();
        _ = rig.Render(100);
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions());
        rig.Engine.Update();

        float[] samples = rig.Render(400);

        AssertFrames(400, t => t >= 156 ? RampFrame(t - 156) : default, samples);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1_000)]
    public void Render_SplitDoesNotMatter(int split)
    {
        const int Frames = 2_570;
        float[] whole = RenderIn(Frames);
        Assert.NotEqual(0f, whole[0]);
        Assert.NotEqual(0f, whole[^1]);

        Assert.Equal(whole, RenderIn(split));

        static float[] RenderIn(int split)
        {
            // The first voice is slowed down once it plays, and the others have clips of other rates.
            using EngineRig rig = new();
            AudioVoice voice = rig.Engine.Play(Ramp(rig, 900), new AudioPlayOptions());
            AudioPlayOptions options = new() { StartAt = new AudioTime(100), Volume = 0.5f, Loops = 9, LoopStartFrame = 290, Pitch = 1.3f };
            _ = rig.Engine.Play(Ramp(rig, 300, 44_100), options);
            _ = rig.Engine.Play(Ramp(rig, 3_000, 96_000), new AudioPlayOptions { StartAt = new AudioTime(1_500) });
            rig.Engine.Update();
            List<float> samples = [.. rig.Render(BlockFrames)];
            Assert.True(rig.Engine.SetPitch(voice, 0.7f));
            rig.Engine.Update();
            while (samples.Count < Frames * 2)
            {
                samples.AddRange(rig.Render(Math.Min(split, Frames - (samples.Count / 2))));
            }

            return [.. samples];
        }
    }

    [Fact]
    public void Render_IsTheSameOnEveryOS()
    {
        // Every format, at four rates, with a fade-in, a pan, a repeat, ramps of the pitch and a fade-out. The number comes
        // from a run on Linux; Windows has to make the same bits.
        using EngineRig rig = new();
        float[] noise = ResamplerTests.Noise(1_200);
        short[] shorts = [.. noise.Select(sample => (short)(sample * 32_768f))];
        AudioVoice[] voices =
        [
            rig.Engine.Play(rig.Clip(ClipPayloadWriter.Int16(1, shorts), 44_100), new AudioPlayOptions { Pan = 0.3f, FadeInSeconds = 0.01f }),
            rig.Engine.Play(rig.Clip(ClipPayloadWriter.Int16(2, shorts), 22_050), new AudioPlayOptions { Pan = -0.7f, Loops = 2 }),
            rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(1, noise), 96_000), new AudioPlayOptions { Volume = 0.3f, Loops = -1 }),
            rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), 11_025), new AudioPlayOptions { StartAt = new AudioTime(77), Pitch = 1.7f }),
        ];
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(BlockFrames)];
        for (int i = 0; i < 4; i++)
        {
            Assert.True(rig.Engine.SetPitch(voices[i], 0.6f + (0.45f * i)));
        }

        Assert.True(rig.Engine.Stop(voices[2], new AudioTime(700), 0.013f));
        rig.Engine.Update();
        samples.AddRange(rig.Render(4 * BlockFrames));

        Assert.Equal(0x7A2C_BF97u, Crc32(MemoryMarshal.AsBytes<float>(samples.ToArray())));

        static uint Crc32(ReadOnlySpan<byte> bytes)
        {
            uint crc = uint.MaxValue;
            foreach (byte value in bytes)
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc >> 1) ^ (0xEDB8_8320u * (crc & 1));
                }
            }

            return ~crc;
        }
    }

#if !DEBUG
    [Fact]
    public void Render_OddSample_IsSilentAndKeepsTheSides()
    {
        // Half a frame is a bug of the caller, which a debug build asserts. The next call still starts with a left sample.
        using EngineRig rig = new();
        _ = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions());
        rig.Engine.Update();
        float[] samples = [float.NaN, float.NaN, float.NaN];

        rig.RenderInto(samples);

        Assert.Equal([1f, -1f, 0f], samples);
        Assert.Equal([2f, -2f], rig.Render(1));
    }
#endif

    // Worked out by hand: cos and sin of 0, 22.5, 45, 67.5 and 90 degrees for mono, and the balance for stereo.
    [Theory]
    [InlineData(1, -1f, 1f, 0f)]
    [InlineData(1, -0.5f, 0.92387953f, 0.38268343f)]
    [InlineData(1, 0f, Centre, Centre)]
    [InlineData(1, 0.5f, 0.38268343f, 0.92387953f)]
    [InlineData(1, 1f, 0f, 1f)]
    [InlineData(2, -1f, 1f, 0f)]
    [InlineData(2, -0.5f, 1f, 0.5f)]
    [InlineData(2, 0f, 1f, 1f)]
    [InlineData(2, 0.5f, 0.5f, 1f)]
    [InlineData(2, 1f, 0f, 1f)]
    public void Gains_MatchTheLaws(int channels, float pan, float left, float right)
    {
        // The stereo clip's sides differ, so one side played on the other shows.
        float[] samples = channels == 1 ? [1f] : [1f, -0.25f];
        foreach (float volume in (float[])[0f, 0.5f, 4f])
        {
            using EngineRig rig = new();
            AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(channels, samples));
            _ = rig.Engine.Play(clip, new AudioPlayOptions { Volume = volume, Pan = pan });
            rig.Engine.Update();

            Assert.Equal([left * volume, right * volume * samples[^1]], rig.Render(1));
        }
    }

    [Fact]
    public void Formats_AreConvertedExactly()
    {
        short[] shorts = [short.MinValue, -1, 0, 1, 12_345, short.MaxValue];
        float[] floats = [-1f, 0.1f, 0f, 1e-30f, 2.5f, -0.3f];
        float[] converted = [-1f, -1f / 32_768f, 0f, 1f / 32_768f, 12_345f / 32_768f, 32_767f / 32_768f];
        using EngineRig rig = new();
        Play(ClipPayloadWriter.Int16(2, shorts), 0);
        Play(ClipPayloadWriter.Float32(2, floats), 3);
        Play(ClipPayloadWriter.Int16(1, shorts), 6);
        Play(ClipPayloadWriter.Float32(1, floats), 12);
        rig.Engine.Update();

        float[] mono = [.. converted.Concat(floats).SelectMany(sample => (float[])[sample * Centre, sample * Centre])];
        Assert.Equal([.. converted, .. floats, .. mono], rig.Render(18));

        void Play(ClipPayloadWriter clip, long start) =>
            _ = rig.Engine.Play(rig.Clip(clip), new AudioPlayOptions { StartAt = new AudioTime(start) });
    }

    [Fact]
    public void Voices_AddUp()
    {
        // The second voice plays inside the first one, and its end changes nothing but its own part of the sum.
        using EngineRig rig = new();
        _ = rig.Engine.Play(Ramp(rig, 600), new AudioPlayOptions());
        _ = rig.Engine.Play(Ramp(rig, 100), new AudioPlayOptions { StartAt = new AudioTime(200), Volume = 0.25f });
        rig.Engine.Update();

        float[] samples = rig.Render(700);

        AssertFrames(
            700,
            t =>
            {
                float sum = (t < 600 ? t + 1 : 0) + (t is >= 200 and < 300 ? (t - 199) * 0.25f : 0f);
                return (sum, -sum);
            },
            samples);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 2)]
    [InlineData(1, -1)]
    [InlineData(3, 0)]
    [InlineData(3, 2)]
    [InlineData(3, -1)]
    [InlineData(300, 0)]
    [InlineData(300, 2)]
    [InlineData(300, -1)]
    public void Loops_HaveNoGap(int loopFrames, int loops)
    {
        // The loop is the end of a clip of 310 frames, and the first pass starts at frame 200: inside the longest loop.
        int loopStart = 310 - loopFrames;
        using EngineRig rig = new();
        AudioPlayOptions options = new() { StartAt = new AudioTime(100), StartFrame = 200, LoopStartFrame = loopStart, Loops = loops };
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 310), options);
        rig.Engine.Update();

        float[] samples = rig.Render(1_500);

        List<int> order = PlayOrder(310, 200, loopStart, loops, 1_400);
        AssertFrames(1_500, t => t >= 100 && t - 100 < order.Count ? RampFrame(order[t - 100]) : default, samples);
        Assert.Equal(loops < 0 ? AudioVoiceState.Playing : AudioVoiceState.Finished, rig.Engine.GetState(voice));
    }

    // The play reaches the mixer when 1,024 frames are mixed. The clip has 300 frames and loops from frame 100 on. An
    // expected first frame of -1 is no sound at all.
    [Theory]
    [InlineData(924, 0, 0, 100, 1)]
    [InlineData(725, 0, 0, 299, 1)]
    [InlineData(724, 0, 0, -1, 1)]
    [InlineData(724, 0, 1, 100, 1)]
    [InlineData(924, 50, 0, 150, 1)]
    [InlineData(274, 0, 3, 150, 1)]    // 750 late: 300 of the first pass, two repeats of 200, 50 into the third
    [InlineData(125, 0, 3, 299, 1)]
    [InlineData(124, 0, 3, -1, 1)]
    [InlineData(1, 0, -1, 223, 1)]     // 1,023 late: 300, three repeats of 200, 123 into the fourth
    [InlineData(1_023, 0, 0, 1, 1)]
    [InlineData(1_024, 0, 0, 0, 0)]
    [InlineData(0, 0, 0, 0, 0)]        // Immediate, and before it: as soon as possible, never late
    [InlineData(-5, 0, 0, 0, 0)]
    public void LateStart_SkipsAhead(int startAt, int startFrame, int loops, int firstFrame, int lateStarts)
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        AudioPlayOptions options = new() { StartAt = new AudioTime(startAt), StartFrame = startFrame, LoopStartFrame = 100, Loops = loops };
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300), options);
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        // The ramp's frame f holds f + 1, so 0 is silence.
        Assert.Equal(firstFrame + 1f, samples[0]);
        int late = lateStarts * (1_024 - startAt);
        List<int> order = PlayOrder(300, startFrame, 100, loops, late + BlockFrames + 1);
        AssertFrames(BlockFrames, t => late + t < order.Count ? RampFrame(order[late + t]) : default, samples);
        bool ended = order.Count <= late + BlockFrames;
        Assert.Equal(ended ? AudioVoiceState.Finished : AudioVoiceState.Playing, rig.Engine.GetState(voice));
        rig.Engine.Update();
        Assert.Equal(ended ? AudioFinishReason.Ended : AudioFinishReason.None, rig.Engine.GetEntry(voice.Value).FinishReason);
        _ = rig.Render(BlockFrames);
        Assert.Equal(lateStarts, rig.Engine.Mixer.LateStarts);
    }

    [Fact]
    public void LateStart_ByALongTime_LandsExactly()
    {
        // 2^62 frames are mixed when a play for frame 1 arrives. Behind the first pass of 300 frames that leaves 2^62 - 301,
        // which is 3 more than a multiple of the loop's 200 frames: the voice goes on at clip frame 103.
        using EngineRig rig = new();
        rig.SkipTo(1L << 62);
        AudioPlayOptions options = new() { StartAt = new AudioTime(1), LoopStartFrame = 100, Loops = -1 };
        _ = rig.Engine.Play(Ramp(rig, 300), options);
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        AssertFrames(BlockFrames, t => RampFrame(100 + ((3 + t) % 200)), samples);
    }

    [Fact]
    public void RandomPlays_MatchReference()
    {
        // Each format in mono and stereo. Sample i holds i + 1; in Int16 that is a fraction of 32,768.
        (int Channels, int Frames, bool Int16)[] kinds = [(1, 1, true), (2, 40, true), (1, 300, false), (2, 700, false)];
        float[] pans = [-1f, -0.5f, 0f, 0.5f, 1f];
        (float Left, float Right)[] mono = [(1f, 0f), (0.92387953f, 0.38268343f), (Centre, Centre), (0.38268343f, 0.92387953f), (0f, 1f)];
        (float Left, float Right)[] stereo = [(1f, 0f), (1f, 0.5f), (1f, 1f), (0.5f, 1f), (0f, 1f)];
        int late = 0;
        int repeated = 0;

        // Eight plays, two before each of four renders. The numbers of a play pick its options.
        Gen.Select(Gen.Int[0, 999_999].Array[7].Array[8], Gen.Int[1, 900].Array[4]).Sample(
            (plays, renders) =>
            {
                using EngineRig rig = new(maxVoices: 8);
                AudioClip[] clips = [.. kinds.Select(kind => rig.Clip(Payload(kind.Channels, kind.Frames, kind.Int16)))];
                List<(uint Slot, int[] Numbers, int MixedFrames)> voices = [];
                List<float> samples = [];
                for (int i = 0; i < plays.Length; i++)
                {
                    int[] n = plays[i];
                    int frames = kinds[n[0] % 4].Frames;
                    AudioVoice voice = rig.Engine.Play(clips[n[0] % 4], new AudioPlayOptions
                    {
                        Pan = pans[n[1] % 5],
                        Volume = n[2] % 5 * 0.5f,
                        StartAt = new AudioTime((n[3] % 2_000) - 100),
                        StartFrame = n[4] % frames,
                        LoopStartFrame = n[5] % frames,
                        Loops = (n[6] % 6) - 1,
                    });

                    // Whole blocks are mixed, so a play now starts behind the last one.
                    int rendered = samples.Count / 2;
                    int blocks = (rendered + BlockFrames - 1) / BlockFrames;
                    voices.Add((voice.Value.Index, n, blocks * BlockFrames));
                    if (i % 2 == 1)
                    {
                        rig.Engine.Update();
                        samples.AddRange(rig.Render(renders[i / 2]));
                    }
                }

                // The mixer adds its voices up in the order of their slots. Two voices of one slot never overlap.
                float[] expected = new float[samples.Count];
                foreach ((_, int[] n, int mixed) in voices.OrderBy(voice => voice.Slot))
                {
                    (int channels, int frames, bool int16) = kinds[n[0] % 4];
                    (float left, float right) = (channels == 1 ? mono : stereo)[n[1] % 5];
                    float volume = n[2] % 5 * 0.5f;
                    int startAt = (n[3] % 2_000) - 100;
                    int skipped = startAt > 0 ? Math.Max(mixed - startAt, 0) : 0;
                    int start = Math.Max(startAt, mixed);
                    List<int> order = PlayOrder(frames, n[4] % frames, n[5] % frames, (n[6] % 6) - 1, skipped + samples.Count);
                    for (int i = skipped, at = start * 2; i < order.Count && at < expected.Length; i++, at += 2)
                    {
                        int sample = order[i] * channels;
                        expected[at] += Value(sample, int16) * (volume * left);
                        expected[at + 1] += Value(sample + channels - 1, int16) * (volume * right);
                    }

                    late += skipped > 0 ? 1 : 0;
                    repeated += order.Count > frames ? 1 : 0;
                }

                Assert.Equal(expected, samples.ToArray());
            },
            iter: 300,
            threads: 1);

        Assert.True(late > 100, $"Only {late} plays started late.");
        Assert.True(repeated > 100, $"Only {repeated} plays repeated.");

        static float Value(int sample, bool int16) => (sample + 1) * (int16 ? 1f / 32_768f : 1f);

        static ClipPayloadWriter Payload(int channels, int frames, bool int16)
        {
            IEnumerable<int> values = Enumerable.Range(1, frames * channels);
            return int16
                ? ClipPayloadWriter.Int16(channels, [.. values.Select(value => (short)value)])
                : ClipPayloadWriter.Float32(channels, [.. values.Select(value => (float)value)]);
        }
    }

    [Fact]
    public void States_FollowTheVoice()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(frames: 300);

        // The first voice ends with the first block's last frame, the second starts with the second block's first one and
        // the third sounds in the second and third block.
        AudioVoice first = rig.Engine.Play(rig.Clip(frames: BlockFrames), new AudioPlayOptions());
        AudioVoice second = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(BlockFrames) });
        AudioVoice third = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(300) });
        rig.Engine.Update();
        AssertStates(AudioVoiceState.Pending, AudioVoiceState.Pending, AudioVoiceState.Pending);
        _ = rig.Render(BlockFrames);
        AssertStates(AudioVoiceState.Finished, AudioVoiceState.Pending, AudioVoiceState.Pending);
        _ = rig.Render(BlockFrames);
        AssertStates(AudioVoiceState.Finished, AudioVoiceState.Playing, AudioVoiceState.Playing);
        _ = rig.Render(BlockFrames);
        AssertStates(AudioVoiceState.Finished, AudioVoiceState.Finished, AudioVoiceState.Finished);

        // The engine lets go of them at the next Update.
        Assert.Equal(3, rig.Engine.LiveVoices);
        Assert.Equal(2, EngineRig.VoiceReferences(clip));
        rig.Engine.Update();
        Assert.Equal(0, rig.Engine.LiveVoices);
        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        Assert.Equal(AudioFinishReason.Ended, rig.Engine.GetEntry(second.Value).FinishReason);

        void AssertStates(params AudioVoiceState[] expected) =>
            Assert.Equal(expected, [rig.Engine.GetState(first), rig.Engine.GetState(second), rig.Engine.GetState(third)]);
    }

    [Fact]
    public void ClipsEnd_SourceCantBeMarked_ReportsNothing()
    {
        // The mixer marks a voice's source done before it reports the voice finished, so an update that reads the report can
        // release the clip too. A source that isn't in the table stops the mixer at the first of the two.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(rig.Clip(frames: 300), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.RecordOf(voice).Source = -1;

        _ = Assert.Throws<IndexOutOfRangeException>(() => rig.Render(BlockFrames));

        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }

    [Fact]
    public void LastRepeat_IsPlayingToItsEnd()
    {
        // 600 frames in all: the last repeat begins in the second block and ends in the third.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(rig.Clip(frames: 300), new AudioPlayOptions { Loops = 1, LoopStartFrame = 0 });
        rig.Engine.Update();

        _ = rig.Render(2 * BlockFrames);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));

        _ = rig.Render(BlockFrames);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StaleCommand_IsDropped(bool slotReused)
    {
        // The calls are made while the voice is pending and reach the mixer once it has ended: with its slot free, or with
        // the next voice's play right behind them, so the slot's entry is the next voice's already.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = Ramp(rig, 100);
        AudioVoice old = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Engine.Update();
        Assert.True(rig.Engine.SetVolume(old, 4f));
        Assert.True(rig.Engine.SetPan(old, 1f));
        Assert.True(rig.Engine.SetPitch(old, 2f));
        Assert.True(rig.Engine.SetPaused(old, true));
        Assert.True(rig.Engine.Stop(old));
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        AudioVoice next = slotReused ? rig.Engine.Play(clip, new AudioPlayOptions { StartFrame = 40 }) : default;
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        AssertFrames(BlockFrames, t => slotReused && t < 60 ? RampFrame(t + 40) : default, samples);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(old));
        Assert.Equal(slotReused ? AudioVoiceState.Finished : AudioVoiceState.None, rig.Engine.GetState(next));
    }

    [Fact]
    public void ReusedSlot_StartsTheNewClip()
    {
        // Everything the mixer keeps of the first voice differs from what the second one needs.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip first = rig.Clip(ClipPayloadWriter.Int16(1, [.. Enumerable.Repeat((short)99, 400)]), 96_000);
        AudioPlayOptions options = new()
        {
            Volume = 2f,
            Pan = 1f,
            Pitch = 0.75f,
            StartFrame = 10,
            StartAt = new AudioTime(300),
            Loops = 1,
            LoopStartFrame = 5,
        };
        AudioVoice old = rig.Engine.Play(first, options);
        rig.Engine.Update();
        _ = rig.Render(5 * BlockFrames);
        rig.Engine.Update();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300), new AudioPlayOptions());
        Assert.Equal((old.Value.Index, old.Value.Generation + 1), (voice.Value.Index, voice.Value.Generation));
        rig.Engine.Update();
        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(voice));

        float[] samples = rig.Render(BlockFrames);

        AssertFrames(BlockFrames, t => RampFrame(t), samples);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(old));
    }

    [Fact]
    public void Time_FollowsWholeBlocks()
    {
        using EngineRig rig = new();
        rig.Engine.Update();
        Assert.Equal(AudioTime.Immediate, rig.Engine.Time);

        // Each row renders some frames more, up to the total in the comment.
        foreach ((int frames, long blocks) in ((int, long)[])
            [
                (0, 0),
                (1, 1),     // 1
                (255, 1),   // 256
                (1, 2),     // 257
                (767, 4),   // 1,024
                (1_300, 10),   // 2,324
            ])
        {
            AudioTime before = rig.Engine.Time;
            _ = rig.Render(frames);
            Assert.Equal(before, rig.Engine.Time);
            rig.Engine.Update();
            Assert.Equal(new AudioTime(blocks * BlockFrames), rig.Engine.Time);
        }
    }

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(250, true)]
    public void Render_DoesNotAllocate(int count, bool own)
    {
        // 64 voices are live in every block, in each format and at mixed rates and pitches. They wait, start, start late, fade
        // in, repeat and end all the time, and a new play takes each free slot. In every block one voice is paused, one is
        // resumed, one gets another volume and pan, one another pitch and two are stopped, so the window covers everything a
        // block does. The voices take turns on 64 buses, 59 of which feed each other in a row. Some of the buses are panned,
        // muted or soloed, but not master, which is heard. Each has an effect in every slot: one of the test's, which only
        // counts its blocks, or each kind of the engine's own. Those play fewer blocks, because so many take their time, and
        // the clips are loud, so that each has work to do. The longest cycle below is that of the stop times, 300 blocks: the
        // first row is there for it. The same setup is applied twice, before the window and behind it. The call allocates, but
        // the block that takes the new buses doesn't, nor do those after it.
        var low = AudioEffectSettings.LowPass(new(900f, 0.7071f));
        var high = AudioEffectSettings.HighPass(new(90f, 0.7071f));
        var compressor = AudioEffectSettings.Compressor(new(-30f, 4f, 10f, 100f, 0f));
        var limiter = AudioEffectSettings.Limiter(new(-12f, 100f));
        List<TestEffect> effects = [];
        AudioMixerSetup setup = new()
        {
            Buses = [.. BusTests.LongestRow().Resolve().Value.Select((bus, i) => bus.Bus with
            {
                Mute = i % 7 == 2,
                Solo = i % 20 == 9,
                Pan = ((i % 5) - 2) / 2f,
                Effects = own
                    ? [low, high, compressor, limiter]
                    : [.. Enumerable.Repeat(AudioEffectSettings.Custom("counted"), 4)],
            })],
        };
        using EngineRig rig = new(maxVoices: 64, setup: setup, effects: own ? null : _ =>
        {
            effects.Add(new TestEffect());
            return effects[^1];
        });
        AudioClip[] clips =
        [
            rig.Clip(ClipPayloadWriter.Int16(1, [.. ResamplerTests.Noise(700).Select(sample => (short)(sample * 32_767f))])),
            rig.Clip(ClipPayloadWriter.Int16(2, [.. ResamplerTests.Noise(1_400).Select(sample => (short)(sample * 32_767f))]), 24_000),
            rig.Clip(ClipPayloadWriter.Float32(1, ResamplerTests.Noise(700)), 44_100),
            rig.Clip(ClipPayloadWriter.Float32(2, ResamplerTests.Noise(1_400)), 96_000),
        ];
        float[] block = new float[BlockFrames * 2];
        var voices = new AudioVoice[64];
        AudioBus[] buses = [.. BusTests.LongestRow().Resolve().Value.Select(bus => rig.Engine.GetBus(bus.Bus.Name))];
        Assert.Equal(64, buses.Length);
        int changed = 0;

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int plays = RunBlocks(20);
        _ = Swap();
        long before = GC.GetAllocatedBytesForCurrentThread();
        plays += RunBlocks(count);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        allocated += Swap();
        before = GC.GetAllocatedBytesForCurrentThread();
        plays += RunBlocks(20);
        allocated += GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(64, rig.Engine.LiveVoices);
        Assert.Equal(own ? 0 : 256, effects.Count(effect => effect.Blocks == count + 1));
        Assert.True(plays > 5 * count, $"Only {plays} voices played.");
        Assert.True(changed > 5 * count, $"Only {changed} changes of a live voice.");
        Assert.True(rig.Engine.Mixer.LateStarts > count, $"Only {rig.Engine.Mixer.LateStarts} voices started late.");

        long Swap()
        {
            BusGraph graph = rig.Engine.Mixer.Buses;
            Assert.True(rig.Apply(setup).IsSuccess);
            rig.Engine.Update();
            long before = GC.GetAllocatedBytesForCurrentThread();
            rig.RenderInto(block);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.NotSame(graph, rig.Engine.Mixer.Buses);
            return allocated;
        }

        int RunBlocks(int blocks)
        {
            int plays = 0;
            for (int i = 0; i < blocks; i++)
            {
                // The first Update frees the slots of the voices that ended in the last block, the second one publishes.
                rig.Engine.Update();
                while (rig.Engine.LiveVoices < 64)
                {
                    AudioTime start = new(rig.Engine.Time.Frame + (plays % 300) - 100);
                    AudioPlayOptions options = new()
                    {
                        StartAt = start,
                        Loops = plays % 3,
                        LoopStartFrame = 600,
                        FadeInSeconds = plays % 5 * 0.004f,
                        Pitch = 1f + (plays % 7 * 0.25f),
                        Bus = buses[plays % 64],
                    };
                    AudioVoice voice = rig.Engine.Play(clips[plays % 4], options);
                    voices[voice.Value.Index] = voice;
                    plays++;
                }

                changed += rig.Engine.SetPaused(voices[i % 64], true) ? 1 : 0;
                changed += rig.Engine.SetPaused(voices[(i + 62) % 64], false) ? 1 : 0;
                changed += rig.Engine.SetVolume(voices[(i + 32) % 64], i % 3) ? 1 : 0;
                changed += rig.Engine.SetPan(voices[(i + 32) % 64], (i % 3) - 1) ? 1 : 0;
                changed += rig.Engine.SetPitch(voices[(i + 48) % 64], 0.5f + (i % 3)) ? 1 : 0;
                changed += rig.Engine.Stop(voices[(i + 16) % 64], new AudioTime(rig.Engine.Time.Frame + (i % 300)), i % 3 * 0.01f) ? 1 : 0;
                changed += rig.Engine.Stop(voices[(i + 15) % 64]) ? 1 : 0;

                rig.Engine.Update();
                rig.RenderInto(block);
            }

            return plays;
        }
    }

    [Fact]
    public void TwoThreads_FinishEveryVoice()
    {
        // The other thread renders while this one plays and updates. Every sample of the clips is 1, so the sum of one
        // side is the number of frames played: a voice lost, cut short or mixed twice changes it.
        const int Plays = 5_000;
        using EngineRig rig = new(maxVoices: 32);
        AudioClip[] clips = [rig.Clip(ClipPayloadWriter.Float32(2, Ones(700))), rig.Clip(ClipPayloadWriter.Float32(2, Ones(300)))];

        (double sum, long nans, long frames) = RenderDuring(rig, goesOn =>
        {
            for (int i = 0; i < Plays && goesOn();)
            {
                // Only while a slot is free, so every voice plays to its end.
                if (rig.Engine.LiveVoices < 32)
                {
                    _ = rig.Engine.Play(clips[i % 2], new AudioPlayOptions());
                    i++;
                }

                rig.Engine.Update();
            }
        });

        Assert.All(clips, clip => Assert.Equal(0, EngineRig.VoiceReferences(clip)));
        Assert.Equal(0, nans);

        // 2,500 plays of each clip.
        Assert.Equal(2_500_000.0, sum);
        Assert.Equal((frames + BlockFrames - 1) / BlockFrames * BlockFrames, rig.Engine.Time.Frame);
    }

    [Fact]
    public void TwoThreads_ClipsDisposedAtTheirEnd_KeepTheirSamples()
    {
        // The game lets go of each clip as soon as its voice reads finished, and the engine frees the samples right behind
        // that. They are 1 until then and NaN after it.
        const int Plays = 10_000;
        using KeepingAllocator memory = new(reuse: false);
        using EngineRig rig = new(maxVoices: 4);
        List<(AudioVoice Voice, AudioClip Clip)> playing = [];
        double expected = 0;

        (double sum, long nans, _) = RenderDuring(rig, goesOn =>
        {
            for (int i = 0; i < Plays && goesOn(); i++)
            {
                int frames = 1 + (i * 37 % 600);
                int loopStart = frames / 2;
                AudioPlayOptions options = new() { Loops = i % 3, LoopStartFrame = loopStart };
                var clip = AudioClip.Create(Ones(frames), new AudioFormat(48_000, 2), memory);
                while (rig.Engine.LiveVoices == 4 && goesOn())
                {
                    LetGo();
                }

                playing.Add((rig.Engine.Play(clip, options), clip));
                rig.Engine.Update();
                int repeated = options.Loops * (frames - loopStart);
                expected += frames + repeated;
            }

            while (playing.Count > 0 && goesOn())
            {
                LetGo();
            }
        });

        Assert.Equal(0, nans);
        Assert.Equal(expected, sum);
        Assert.Equal(0, memory.Live);

        void LetGo()
        {
            foreach ((AudioVoice voice, AudioClip clip) in playing)
            {
                if (rig.Engine.GetState(voice) == AudioVoiceState.Finished)
                {
                    clip.Dispose();
                }
            }

            _ = playing.RemoveAll(played => played.Clip.IsDisposed);
            rig.Engine.Update();
        }
    }

    [Fact]
    public void Create_OnAnEarlierEnginesMemory_StartsSilent()
    {
        // The first engine is disposed while its voice plays, and the second one gets its memory as it was left.
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using KeepingAllocator memory = new(reuse: true);
        using EngineRig rig = new();
        AudioClip clip = Ramp(rig, 2_000);
        AudioEngineOptions options = new() { Logger = logger, Allocator = memory, MaxVoices = 4, MaxStreams = 1 };
        float[] block = new float[BlockFrames * 2];
        using (var first = AudioEngine.Create(null, options))
        {
            _ = first.Play(clip, new AudioPlayOptions());
            first.Update();
            first.Mixer.Render(block);
            Assert.NotEqual(0f, block[^1]);
        }

        using var second = AudioEngine.Create(null, options);
        second.Mixer.Render(block);

        Assert.All(block, sample => Assert.Equal(0f, sample));
    }

    /// <summary>
    /// Renders on another thread, in spans of mixed lengths, while <paramref name="play"/> runs on this one and until every
    /// voice has finished, then the rest of the last block. What <paramref name="play"/> is given turns false when it has to
    /// give up. Returns the sum of the left side, the samples that were NaN or infinite and the frames rendered.
    /// </summary>
    internal static (double Sum, long NonFinite, long Frames) RenderDuring(EngineRig rig, Action<Func<bool>> play)
    {
        int[] splits = [100, 256, 7, 513];
        double sum = 0;
        long frames = 0;
        Exception? failure = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Thread audio = new(() =>
        {
            try
            {
                for (int i = 0; !stop.IsCancellationRequested; i++)
                {
                    Add(rig.Render(splits[i % splits.Length]));
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        audio.Start();
        var watch = Stopwatch.StartNew();
        try
        {
            play(GoesOn);
            while (rig.Engine.LiveVoices > 0 && GoesOn())
            {
                rig.Engine.Update();
            }
        }
        finally
        {
            // Whatever failed above, the caller must not dispose the rig while the other thread still renders.
            stop.Cancel();
            Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The audio side didn't finish.");
        }

        Assert.Null(failure);

        // The rest of the last block, now that no other thread renders.
        Add(rig.Render(BlockFrames));
        rig.Engine.Update();
        Assert.Equal(0, rig.Engine.LiveVoices);
        return (sum, rig.Engine.Mixer.NonFiniteSamples, frames);

        bool GoesOn() => audio.IsAlive && watch.Elapsed < TimeSpan.FromSeconds(30);

        void Add(float[] samples)
        {
            frames += samples.Length / 2;
            for (int i = 0; i < samples.Length; i += 2)
            {
                sum += samples[i];
            }
        }
    }

    /// <summary>The samples of a stereo clip in which every sample is 1.</summary>
    internal static float[] Ones(int frames) => [.. Enumerable.Repeat(1f, frames * 2)];

    /// <summary>A stereo clip in which every frame differs from the others, and its sides from each other.</summary>
    internal static AudioClip Ramp(EngineRig rig, int frames, int? sampleRate = null)
    {
        float[] samples = new float[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            (samples[f * 2], samples[(f * 2) + 1]) = RampFrame(f);
        }

        return rig.Clip(ClipPayloadWriter.Float32(2, samples), sampleRate);
    }

    /// <summary>What a frame of that clip plays as at a gain.</summary>
    internal static (float Left, float Right) RampFrame(long frame, float gain = 1f) => ((frame + 1) * gain, -(frame + 1) * gain);

    /// <summary>The frames of a clip in the order a voice plays them, stepped one by one, up to a limit.</summary>
    internal static List<int> PlayOrder(int frames, int startFrame, int loopStart, int loops, int limit)
    {
        List<int> order = [];
        for (int frame = startFrame; order.Count < limit; frame++)
        {
            if (frame == frames)
            {
                if (loops == 0)
                {
                    break;
                }

                loops -= loops > 0 ? 1 : 0;
                frame = loopStart;
            }

            order.Add(frame);
        }

        return order;
    }

    /// <summary>Compares every sample with what <paramref name="expected"/> gives for its frame.</summary>
    internal static void AssertFrames(int frames, Func<int, (float Left, float Right)> expected, float[] actual)
    {
        float[] samples = new float[frames * 2];
        for (int t = 0; t < frames; t++)
        {
            (samples[t * 2], samples[(t * 2) + 1]) = expected(t);
        }

        Assert.Equal(samples, actual);
    }
}
