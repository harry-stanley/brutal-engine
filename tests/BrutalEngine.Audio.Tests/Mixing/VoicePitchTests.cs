using System;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The speed of voices: their clip's rate and their pitch. Samples are compared with the polynomial in <see cref="double"/>.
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

    // 1,024 frames are mixed when the play arrives. The clip has 300 frames and repeats from frame 100 on, and `place` is
    // how much of it has passed by then, repeats included.
    [Theory]
    [InlineData(974, 48_000, 2f, 0, 100 * One)]
    [InlineData(974, 24_000, 2f, 0, 50 * One)]
    [InlineData(1_019, 48_000, 0.25f, 0, 5 * One / 4)]      // the fraction counts
    [InlineData(1_023, 44_100, 1f, 0, 3_946_001_203UL)]
    [InlineData(724, 48_000, 0.75f, 0, 225 * One)]
    [InlineData(699, 48_000, 2f, -1, 650 * One)]            // in the second repeat
    [InlineData(875, 48_000, 2f, 0, 298 * One)]
    [InlineData(874, 48_000, 2f, 0, 300 * One)]             // over by then
    public void LateStart_SkipsAtThePitch(int startAt, int clipRate, float pitch, int loops, ulong place)
    {
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        float[] noise = ResamplerTests.Noise(600);
        AudioPlayOptions options = new() { StartAt = new AudioTime(startAt), Pitch = pitch, Loops = loops, LoopStartFrame = 100 };
        AudioVoice voice = rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(2, noise), clipRate), options);
        rig.Engine.Update();

        float[] samples = rig.Render(BlockFrames);

        float[] written = WrittenOut(noise, 100, loops < 0 ? 10 : 0);
        for (int i = 0; i < BlockFrames; i++, place += StepOf(clipRate, pitch))
        {
            Assert.Equal(Expected(written, 0, place), samples[i * 2], 1e-6);
            Assert.Equal(Expected(written, 1, place), samples[(i * 2) + 1], 1e-6);
        }

        Assert.Equal(1, rig.Engine.Mixer.LateStarts);
        bool over = place >= (ulong)(written.Length / 2) * One;
        Assert.Equal(over ? AudioVoiceState.Finished : AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }

    // The step as its definition has it.
    private static ulong StepOf(int clipRate, float pitch) => (ulong)Math.Round(clipRate / 48_000.0 * pitch * 4_294_967_296.0);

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
