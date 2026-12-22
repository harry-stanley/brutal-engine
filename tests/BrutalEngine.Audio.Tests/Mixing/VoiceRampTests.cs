using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Tests.Engine;
using CsCheck;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The ramps of a voice's volume and pan, and its fade-in. Every expected gain is worked out from its frame's own number,
/// as the mixer does, and compared exactly.
/// </summary>
public sealed class VoiceRampTests
{
    // The clip is 1 everywhere, so a sample is the gain of its side: at first 1, or the square root of 1/2 for a mono clip.
    // It repeats every 100 frames, so a ramp goes on over the clip's end, and it starts at its second frame, so the silence
    // before the first one isn't heard. The voice starts at frame 300, and the change is made when `mixed` frames are mixed.
    [Theory]
    [InlineData(2, 512, 0f, 0f, 0f, 0f)]
    [InlineData(2, 512, 4f, 0f, 4f, 4f)]
    [InlineData(2, 512, 1f, 1f, 0f, 1f)]
    [InlineData(2, 512, 0.5f, -0.5f, 0.5f, 0.25f)]
    [InlineData(1, 512, 1f, 1f, 0f, 1f)]
    [InlineData(1, 512, 0.5f, -1f, 0.5f, 0f)]
    [InlineData(2, 256, 0.5f, -0.5f, 0.5f, 0.25f)]     // in the block of the voice's first frame: no ramp
    [InlineData(2, 0, 0.5f, -0.5f, 0.5f, 0.25f)]       // before that block
    [InlineData(2, 512, 0.5f, -0.5f, 0.5f, 0.25f, 44_100)]     // at any rate
    [InlineData(1, 512, 1f, 1f, 0f, 1f, 96_000)]
    public void Parameters_RampOverABlock(
        int channels, int mixed, float volume, float pan, float left, float right, int clipRate = 48_000)
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(channels, Ones(100)[..(100 * channels)]), clipRate);
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(300), StartFrame = 1, Loops = -1 });
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(mixed)];

        // Two changes in one block, in two updates: the last one counts.
        Set(3f, -0.25f);
        Set(volume, pan);
        samples.AddRange(rig.Render(1_024 - mixed));

        // And back, from where the first ramp ended.
        Set(1f, 0f);
        samples.AddRange(rig.Render(512));

        float full = channels == 1 ? 0.70710678f : 1f;
        AssertFrames(1_536, t => t < 300 ? default : (Gain(t, left), Gain(t, right)), [.. samples]);

        float Gain(int t, float changed) => t switch
        {
            < 512 => mixed == 512 ? full : changed,
            < 768 => mixed == 512 ? full + ((changed - full) * ((t - 512 + 1) / 256f)) : changed,
            < 1_024 => changed,
            < 1_280 => changed + ((full - changed) * ((t - 1_024 + 1) / 256f)),
            _ => full,
        };

        void Set(float volume, float pan)
        {
            Assert.True(rig.Engine.SetVolume(voice, volume));
            Assert.True(rig.Engine.SetPan(voice, pan));
            rig.Engine.Update();
        }
    }

    // The voice starts at frame 100 and repeats its clip of 300 frames, so the longer fades go on through several blocks and
    // the clip's end.
    [Theory]
    [InlineData(0f, 48_000, 0)]
    [InlineData(0.001f, 48_000, 240)]
    [InlineData(0.00505f, 48_000, 242)]     // 242.4
    [InlineData(0.0051f, 48_000, 245)]      // 244.8
    [InlineData(0.1f, 48_000, 4_800)]
    [InlineData(0f, 44_100, 0)]
    [InlineData(0.001f, 44_100, 221)]       // 5 ms are 220.5
    [InlineData(0.1f, 44_100, 4_410)]
    public void FadeIn_HasExactGains(float seconds, int sampleRate, int frames)
    {
        using EngineRig rig = new(sampleRate: sampleRate);
        AudioPlayOptions options = new() { StartAt = new AudioTime(100), Loops = -1, LoopStartFrame = 0, FadeInSeconds = seconds };
        _ = rig.Engine.Play(Ramp(rig, 300), options);
        rig.Engine.Update();

        float[] samples = rig.Render(5_120);

        AssertFrames(5_120, t => t < 100 ? default : RampFrame((t - 100) % 300, t - 100 < frames ? (t - 99) / (float)frames : 1f), samples);
    }

    [Theory]
    [InlineData(1_000, 24, 1)]
    [InlineData(1_000, 24, 2)]
    [InlineData(784, 240, 1)]
    [InlineData(700, 324, 1)]
    public void FadeIn_OfALateStart_IsThatFarOn(int startAt, int late, int pitch)
    {
        // 1,024 frames are mixed when the play arrives; its fade-in is 240 output frames long, at any pitch.
        using EngineRig rig = new();
        _ = rig.Render(1_024);
        AudioPlayOptions options = new() { StartAt = new AudioTime(startAt), FadeInSeconds = 0.001f, Pitch = pitch };
        _ = rig.Engine.Play(Ramp(rig, 2_000), options);
        rig.Engine.Update();

        AssertFrames(512, t => RampFrame(pitch * (late + t), Math.Min((late + t + 1) / 240f, 1f)), rig.Render(512));
    }

    [Fact]
    public void RandomCalls_NeverJump()
    {
        // The clip is 1 everywhere, so a sample is the product of its side's gain, the fade's and the pause's. In one frame
        // they move by at most 1/256, 1/240 and 1/240. Only a voice that starts without a fade-in may jump, from silence.
        const float Limit = 3f / 240f;
        int plays = 0;
        int pauses = 0;
        int fadeOuts = 0;

        // A call, the number that picks its values, and the frames rendered after it.
        Gen.Select(Gen.Int[0, 6], Gen.Int[0, 999], Gen.Int[1, 700]).Array[40].Sample(
            calls =>
            {
                using EngineRig rig = new(maxVoices: 1);
                AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(300)));
                AudioVoice voice = default;
                (float Left, float Right) last = default;
                long frame = 0;
                long jumpFrom = long.MaxValue;
                foreach ((int call, int number, int frames) in calls)
                {
                    // The first frame that isn't mixed yet.
                    long next = (frame + BlockFrames - 1) / BlockFrames * BlockFrames;
                    rig.Engine.Update();
                    if (rig.Engine.LiveVoices == 0)
                    {
                        plays++;
                        bool fadesIn = number % 3 > 0;
                        jumpFrom = fadesIn ? long.MaxValue : next;
                        voice = rig.Engine.Play(clip, new AudioPlayOptions
                        {
                            Loops = -1,
                            Volume = number % 7 / 6f,
                            Pan = (number % 5 / 2f) - 1f,
                            StartAt = new AudioTime(number % 2 == 0 ? 0 : next + number),
                            StartPaused = number % 11 == 0,
                            FadeInSeconds = fadesIn ? number / 50_000f : 0f,
                        });
                    }

                    Assert.True(call switch
                    {
                        0 => rig.Engine.SetVolume(voice, number / 999f),
                        1 => rig.Engine.SetPan(voice, (number % 9 / 4f) - 1f),
                        2 => rig.Engine.SetPaused(voice, true),
                        3 or 4 => rig.Engine.SetPaused(voice, false),
                        5 => rig.Engine.Stop(voice, new AudioTime(next + number - 100), number % 4 * 0.02f),
                        _ => rig.Engine.Stop(voice, AudioTime.Immediate, number / 10_000f),
                    });
                    rig.Engine.Update();
                    float[] samples = rig.Render(frames);
                    pauses += rig.Engine.GetState(voice) == AudioVoiceState.Paused ? 1 : 0;
                    fadeOuts += rig.Engine.GetState(voice) == AudioVoiceState.Stopping ? 1 : 0;
                    for (int i = 0; i < samples.Length; i += 2, frame++)
                    {
                        (float Left, float Right) sides = (samples[i], samples[i + 1]);
                        float step = Math.Max(Math.Abs(sides.Left - last.Left), Math.Abs(sides.Right - last.Right));
                        if (step > Limit)
                        {
                            Assert.True(last == default && frame >= jumpFrom, $"Frame {frame} jumps from {last} to {sides}.");
                        }

                        jumpFrom = sides != default && frame >= jumpFrom ? long.MaxValue : jumpFrom;
                        last = sides;
                    }
                }
            },
            iter: 200,
            threads: 1);

        Assert.True(plays > 500, $"Only {plays} voices played.");
        Assert.True(pauses > 200, $"Only {pauses} calls left a voice paused.");
        Assert.True(fadeOuts > 200, $"Only {fadeOuts} calls left a voice fading out.");
    }

    [Theory]
    [InlineData((int)AudioCommandKind.SetVolume)]
    [InlineData((int)AudioCommandKind.SetPan)]
    [InlineData((int)AudioCommandKind.SetPitch)]
    [InlineData((int)AudioCommandKind.SetPaused)]
    [InlineData((int)AudioCommandKind.Stop)]
    public void CommandForTheSlotsOldVoice_IsDropped(int kind)
    {
        // The engine queues no command for a voice it knows has finished, so the test queues one, behind the play of the
        // voice that has the slot now. Every word is 1, and each of these would change what is heard.
        using EngineRig rig = new(maxVoices: 1);
        AudioVoice old = rig.Engine.Play(Ramp(rig, 100), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 2_000), new AudioPlayOptions { Volume = 0.5f, Pitch = 2f });
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(BlockFrames)];
        AudioCommand command = new() { Kind = (AudioCommandKind)kind, Voice = old.Value };
        ((Span<uint>)command.Parameters).Fill(BitConverter.SingleToUInt32Bits(1f));
        rig.Queue(in command);
        rig.Engine.Update();

        samples.AddRange(rig.Render(2 * BlockFrames));

        Assert.Equal(old.Value.Index, voice.Value.Index);
        AssertFrames(3 * BlockFrames, t => RampFrame(2 * t, 0.5f), [.. samples]);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }
}
