using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Audio.Tests.Engine;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The speed of voices: their clip's rate, their pitch and its ramps. Samples are compared with the polynomial in
/// <see cref="double"/>, and the place a voice has reached to 2^-32 of a frame.
/// </summary>
public sealed class VoicePitchTests
{
    private const ulong One = 1UL << 32;

    // The clip has 300 frames. Frame f holds f + 1, a line, which is met exactly up to where the silence behind it counts.
    [Theory]
    [InlineData(48_000, 300)]
    [InlineData(24_000, 600)]
    [InlineData(96_000, 150)]
    [InlineData(8_000, 1_800)]
    public void ClipRate_SetsTheSpeed(int clipRate, int frames)
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 300, clipRate), new AudioPlayOptions());
        rig.Engine.Update();

        float[] samples = rig.Render(frames - 1);
        Assert.NotEqual(0f, samples[^1]);
        for (int t = 0; t * clipRate <= 297 * 48_000; t++)
        {
            Assert.Equal(1f + (t * (clipRate / 48_000f)), samples[t * 2], 1e-3f);
        }

        Assert.NotEqual(0f, rig.Render(1)[0]);
        Assert.All(rig.Render(300), sample => Assert.Equal(0f, sample));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(voice));
    }

    // Each number is a pitch that is set in its block; 0 is none.
    [Theory]
    [InlineData(48_000, 1f, new[] { 0f, 2f, 0f, 0f })]
    [InlineData(48_000, 4f, new[] { 0f, 0.25f, 0f, 4f })]
    [InlineData(44_100, 1f, new[] { 0f, 1.1f, 0.7f, 0f, 1.3f })]
    [InlineData(192_000, 0.3f, new[] { 0f, 0.3f, 3.9f })]
    public void SetPitch_RampsTheStep(int clipRate, float pitch, float[] pitches)
    {
        using EngineRig rig = new();
        float[] noise = ResamplerTests.Noise(20_000);
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), clipRate), new AudioPlayOptions { Pitch = pitch });
        ulong place = 0;
        ulong last = StepOf(clipRate, pitch);
        foreach (float next in pitches)
        {
            if (next > 0f)
            {
                // Another one before it in the same block counts for nothing.
                Assert.True(rig.Engine.SetPitch(voice, 2.5f));
                rig.Engine.Update();
                Assert.True(rig.Engine.SetPitch(voice, next));
            }

            rig.Engine.Update();
            float[] samples = rig.Render(BlockFrames);
            ulong to = next > 0f ? StepOf(clipRate, next) : last;
            for (int i = 0; i < BlockFrames; i++)
            {
                Assert.Equal(Expected(noise, 0, place), samples[i * 2], 1e-6);
                Assert.Equal(Expected(noise, 1, place), samples[(i * 2) + 1], 1e-6);
                place += StepBehind(i, last, to);
            }

            // The sum of the block's steps, to the last unit.
            Assert.Equal(place, rig.PlaceOf(voice));
            last = to;
        }
    }

    // The pitch is set behind the play in the same block, or a block later, and the voice is still silent: its start is to
    // come, or it was paused from the start and is resumed at frame 512.
    [Theory]
    [InlineData(100, false, 0, 100)]
    [InlineData(300, false, 256, 300)]
    [InlineData(0, true, 0, 512)]
    [InlineData(0, true, 256, 512)]
    [InlineData(0, true, 512, 512)]     // with the resume
    public void SetPitch_BeforeTheFirstFrame_IsInPlaceAtOnce(int startAt, bool paused, int setAt, int first)
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(
            Ramp(rig, 3_000), new AudioPlayOptions { StartAt = new AudioTime(startAt), StartPaused = paused, Pitch = 0.5f });
        List<float> samples = [];
        for (int at = 0; at < 4 * BlockFrames; at += BlockFrames)
        {
            Assert.True(at != setAt || rig.Engine.SetPitch(voice, 2f));
            Assert.True(at != 512 || rig.Engine.SetPaused(voice, false));
            rig.Engine.Update();
            samples.AddRange(rig.Render(BlockFrames));
        }

        AssertFrames(4 * BlockFrames, t => t < first ? default : RampFrame(2 * (t - first)), [.. samples]);
    }

    // 1,024 frames are mixed when the play arrives. The clip has 300 frames and repeats from frame 100 on, and `place` is
    // how much of it has passed by then, repeats included.
    [Theory]
    [InlineData(974, 48_000, 2f, 0f, 0, 100 * One)]
    [InlineData(974, 48_000, 1f, 2f, 0, 100 * One)]             // the pitch it starts with is set behind the play
    [InlineData(974, 24_000, 2f, 0f, 0, 50 * One)]
    [InlineData(1_019, 48_000, 0.25f, 0f, 0, 5 * One / 4)]      // the fraction counts
    [InlineData(1_023, 44_100, 1f, 0f, 0, 3_946_001_203UL)]
    [InlineData(724, 48_000, 0.75f, 0f, 0, 225 * One)]
    [InlineData(699, 48_000, 2f, 0f, -1, 650 * One)]            // in the second repeat
    [InlineData(875, 48_000, 2f, 0f, 0, 298 * One)]
    [InlineData(874, 48_000, 2f, 0f, 0, 300 * One)]             // over by then
    public void LateStart_SkipsAtThePitch(int startAt, int clipRate, float pitch, float changed, int loops, ulong place)
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        float[] noise = ResamplerTests.Noise(600);
        AudioPlayOptions options = new() { StartAt = new AudioTime(startAt), Pitch = pitch, Loops = loops, LoopStartFrame = 100 };
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), clipRate), options);
        Assert.True(changed == 0f || rig.Engine.SetPitch(voice, changed));
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        float[] written = WrittenOut(noise, 100, loops < 0 ? 10 : 0);
        for (int i = 0; i < BlockFrames; i++, place += StepOf(clipRate, changed > 0f ? changed : pitch))
        {
            Assert.Equal(Expected(written, 0, place), samples[i * 2], 1e-6);
            Assert.Equal(Expected(written, 1, place), samples[(i * 2) + 1], 1e-6);
        }

        Assert.Equal(1, rig.Engine.Mixer.LateStarts);
        bool over = place >= (ulong)(written.Length / 2) * One;
        Assert.Equal(over ? AudioVoiceState.Finished : AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }

    // The voice is paused and silent, between two frames of its clip. Then these calls reach the mixer in one block: p
    // pauses, r resumes, and 2 and 3 are pitches. The voice moves only when the last of p and r resumes it.
    [Theory]
    [InlineData("2")]
    [InlineData("p2")]
    [InlineData("2p")]
    [InlineData("2rp")]
    [InlineData("r2p")]
    [InlineData("rp2")]
    [InlineData("2r")]
    [InlineData("r2")]
    [InlineData("3r2")]
    [InlineData("rpr2")]
    public void CallsInOneBlock_OnAPausedVoice(string calls)
    {
        const int Rate = 44_100;
        using EngineRig rig = new();
        float[] noise = ResamplerTests.Noise(8_000);
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), Rate), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        _ = Next("p");

        // 256 frames, and the 240 of the pause's ramp.
        ulong place = 496 * StepOf(Rate, 1f);
        Assert.NotEqual(0u, (uint)place);
        Assert.Equal(place, rig.PlaceOf(voice));

        // The pitch's ramp is over with its block, whether the voice was heard or not.
        ulong from = StepOf(Rate, 1f);
        ulong to = StepOf(Rate, 2f);
        int heard = 0;
        foreach (string next in (string[])[calls, "r"])
        {
            float[] samples = Next(next);
            bool resumed = heard > 0 || next.LastIndexOf('r') > next.LastIndexOf('p');
            for (int i = 0; i < BlockFrames; i++)
            {
                heard += resumed ? 1 : 0;
                Assert.Equal(Expected(noise, 0, place) * Math.Min(heard / 240.0, 1.0), samples[i * 2], 1e-6);
                place += resumed ? StepBehind(i, from, to) : 0;
            }

            Assert.Equal(place, rig.PlaceOf(voice));
            from = to;
        }

        float[] Next(string calls)
        {
            foreach (char call in calls)
            {
                Assert.True(char.IsAsciiDigit(call) ? rig.Engine.SetPitch(voice, call - '0') : rig.Engine.SetPaused(voice, call == 'p'));
            }

            rig.Engine.Update();
            return rig.Render(BlockFrames);
        }
    }

    [Fact]
    public void SetPitch_WithAStopInItsBlock_LeavesTheFadesLength()
    {
        // The clip is 1 everywhere, so a sample is the fade's gain. The fade takes 960 output frames from frame 600 on, in
        // the middle of the block in which the pitch rises to 4.
        const int Rate = 44_100;
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(6_000)), Rate);
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { StartFrame = 1 });
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(512)];
        Assert.True(rig.Engine.Stop(voice, new AudioTime(600), 0.02f));
        Assert.True(rig.Engine.SetPitch(voice, 4f));
        rig.Engine.Update();
        samples.AddRange(rig.Render(BlockFrames));

        // The ramp goes on over the frame at which the fade begins.
        ulong place = One + (512 * StepOf(Rate, 1f));
        for (int i = 0; i < BlockFrames; i++)
        {
            place += StepBehind(i, StepOf(Rate, 1f), StepOf(Rate, 4f));
        }

        Assert.Equal(place, rig.PlaceOf(voice));
        samples.AddRange(rig.Render(1_024));
        AssertFrames(1_792, t => (Gain(t), Gain(t)), [.. samples]);

        static float Gain(int t) => t < 600 ? 1f : t < 1_559 ? 1f - ((t - 599) / 960f) : 0f;
    }

    [Fact]
    public void RandomCalls_MatchReference()
    {
        int[] rates = [8_000, 22_050, 44_100, 48_000, 96_000, 192_000];
        int late = 0;
        int joints = 0;
        int rampedJoints = 0;
        int rampedEnds = 0;
        int held = 0;

        // One voice, and up to three calls before each of 8 blocks. The numbers pick what they do.
        Gen.Select(Gen.Int[0, 999_999].Array[8], Gen.Int[0, 7].Array[24], Gen.Float[0.25f, 4f].Array[24]).Sample(
            (n, calls, pitches) =>
            {
                using EngineRig rig = new();
                int frames = 1 + (n[0] % (n[1] % 3 == 0 ? 5 : 1_500));
                int loopStart = n[2] % frames;
                int loops = (n[3] % 4) - 1;
                int startFrame = n[4] % frames;
                int rate = rates[n[5] % 6];
                bool paused = n[7] % 5 == 0;
                float[] noise = [.. ResamplerTests.Noise(frames * 2).Select(sample => sample / 2f)];
                AudioPlayOptions options = new()
                {
                    StartAt = new AudioTime((n[6] % 1_600) - 200),
                    StartFrame = startFrame,
                    LoopStartFrame = loopStart,
                    Loops = loops,
                    Pitch = pitches[0],
                    StartPaused = paused,
                };

                // The clip written out, for as far as the voice can get, so the reference knows no loop.
                int loopFrames = frames - loopStart;
                float[] written = WrittenOut(noise, loopStart, loops < 0 ? (45_000 / loopFrames) + 1 : loops);
                ulong end = (ulong)(written.Length / 2) * One;
                ulong place = (ulong)startFrame * One;
                ulong from = StepOf(rate, pitches[0]);
                ulong to = from;
                bool started = false;
                bool over = false;
                (double gain, double rampFrom, double rampTo, int rampLeft) = paused ? (0.0, 0.0, 0.0, 0) : (1.0, 1.0, 1.0, 0);
                long stopAt = long.MaxValue;
                int fadeLeft = -1;

                // The play arrives when 512 frames are mixed.
                _ = rig.Render(512);
                AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), rate), options);
                long startAt = options.StartAt.Frame > 0 ? options.StartAt.Frame : 512;
                for (int block = 0; block < 8 && !over; block++)
                {
                    long blockStart = 512 + (block * BlockFrames);
                    for (int c = block * 3; c < (block + 1) * 3; c++)
                    {
                        if (calls[c] is 0 or 1)
                        {
                            Assert.True(rig.Engine.SetPitch(voice, pitches[c]));
                            to = StepOf(rate, pitches[c]);
                            from = started ? from : to;
                        }
                        else if (calls[c] is 2 or 3 or 4)
                        {
                            bool pause = calls[c] < 4;
                            Assert.True(rig.Engine.SetPaused(voice, pause));
                            startAt = paused && !pause ? Math.Max(startAt, blockStart) : startAt;
                            if (pause != paused)
                            {
                                (rampFrom, rampTo) = (gain, pause ? 0.0 : 1.0);
                                rampLeft = !started || (pause && gain == 0.0) ? 0 : 240;
                                gain = rampLeft == 0 ? rampTo : gain;
                                paused = pause;
                            }
                        }
                        else if (calls[c] == 5 && stopAt == long.MaxValue)
                        {
                            stopAt = blockStart + (int)(pitches[c] * 100f);
                            Assert.True(rig.Engine.Stop(voice, new AudioTime(stopAt), 0.01f));
                        }
                    }

                    rig.Engine.Update();
                    float[] samples = rig.Render(BlockFrames);
                    if (!started && !paused && startAt < blockStart)
                    {
                        late++;
                        for (; startAt < blockStart && place < end; startAt++)
                        {
                            place += to;
                        }

                        over = place >= end;
                    }

                    double worst = 0.0;
                    for (int i = 0; i < BlockFrames; i++)
                    {
                        long t = blockStart + i;
                        if (t == stopAt)
                        {
                            over |= !started || gain == 0.0;
                            fadeLeft = 480;
                        }

                        double left = 0.0;
                        double right = 0.0;
                        if (!over && t >= startAt && !(paused && rampLeft == 0))
                        {
                            started = true;
                            rampLeft = Math.Max(rampLeft - 1, 0);
                            gain = rampTo + ((rampFrom - rampTo) * (rampLeft / 240.0));
                            fadeLeft -= fadeLeft > 0 ? 1 : 0;
                            double loud = gain * (fadeLeft < 0 ? 1.0 : fadeLeft / 480.0);
                            left = Expected(written, 0, place) * loud;
                            right = Expected(written, 1, place) * loud;
                            long pass = PassOf(place);
                            place += StepBehind(i, from, to);
                            bool joint = place < end && PassOf(place) > pass;
                            joints += joint ? 1 : 0;
                            rampedJoints += joint && from != to ? 1 : 0;
                            rampedEnds += place >= end && from != to ? 1 : 0;
                            over = place >= end || fadeLeft == 0 || (fadeLeft > 0 && paused && rampLeft == 0);
                        }

                        worst = Math.Max(worst, Math.Max(Math.Abs(left - samples[i * 2]), Math.Abs(right - samples[(i * 2) + 1])));
                    }

                    Assert.True(worst < 1e-6, $"Block {block} is off by {worst}.");
                    Assert.Equal(over, rig.Engine.GetState(voice) == AudioVoiceState.Finished);
                    if (!over)
                    {
                        Assert.Equal(OnTheClip(place), rig.PlaceOf(voice));
                        held += paused && started && rampLeft == 0 && (uint)place != 0 ? 1 : 0;
                    }

                    from = to;
                }

                long PassOf(ulong place) => place < (ulong)frames * One ? 0 : 1 + ((long)((place / One) - (ulong)frames) / loopFrames);

                ulong OnTheClip(ulong place) =>
                    place < (ulong)frames * One ? place : ((ulong)loopStart * One) + ((place - ((ulong)frames * One)) % ((ulong)loopFrames * One));
            },
            iter: 600,
            threads: 1);

        Assert.True(late > 25, $"Only {late} voices were late.");
        Assert.True(joints > 1_000, $"Only {joints} steps over a joint.");
        Assert.True(rampedJoints > 500, $"Only {rampedJoints} of them during a ramp of the pitch.");
        Assert.True(rampedEnds > 10, $"Only {rampedEnds} clips ended during a ramp of the pitch.");
        Assert.True(held > 25, $"Only {held} blocks held a voice between two frames.");
    }

    // The step as its definition has it.
    private static ulong StepOf(int clipRate, float pitch) => (ulong)Math.Round(clipRate / 48_000.0 * pitch * 4_294_967_296.0);

    // The step behind frame i of a block that takes the step from one value to another, cut to a whole unit.
    private static ulong StepBehind(int i, ulong from, ulong to) =>
        (ulong)(from + decimal.Truncate(((decimal)to - from) * (i + 1) / BlockFrames));

    // What a stereo clip without a loop plays at a place; nothing once it is over.
    private static double Expected(float[] clip, int side, ulong place) =>
        place >= (ulong)(clip.Length / 2) * One ? 0.0 : ResamplerTests.Reference(clip, 2, side, place);

    // A stereo clip with its repeats behind it.
    private static float[] WrittenOut(float[] clip, int loopStart, int loops)
    {
        float[] loop = clip[(loopStart * 2)..];
        float[] written = new float[clip.Length + (loops * loop.Length)];
        clip.CopyTo(written, 0);
        for (int i = 0; i < loops; i++)
        {
            loop.CopyTo(written, clip.Length + (i * loop.Length));
        }

        return written;
    }
}
