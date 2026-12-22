using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Tests.Engine;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// The ramps of a voice's volume and pan. Every expected gain is worked out from its frame's own number,
/// as the mixer does, and compared exactly.
/// </summary>
public sealed class VoiceRampTests
{
    // The clip is 1 everywhere, so a sample is the gain of its side: at first 1, or the square root of 1/2 for a mono clip.
    // It repeats every 100 frames, so a ramp goes on over the clip's end. The voice starts at frame 300, and the change is
    // made when `mixed` frames are mixed.
    [Theory]
    [InlineData(2, 512, 0f, 0f, 0f, 0f)]
    [InlineData(2, 512, 4f, 0f, 4f, 4f)]
    [InlineData(2, 512, 1f, 1f, 0f, 1f)]
    [InlineData(2, 512, 0.5f, -0.5f, 0.5f, 0.25f)]
    [InlineData(1, 512, 1f, 1f, 0f, 1f)]
    [InlineData(1, 512, 0.5f, -1f, 0.5f, 0f)]
    [InlineData(2, 256, 0.5f, -0.5f, 0.5f, 0.25f)]     // in the block of the voice's first frame: no ramp
    [InlineData(2, 0, 0.5f, -0.5f, 0.5f, 0.25f)]       // before that block
    public void Parameters_RampOverABlock(int channels, int mixed, float volume, float pan, float left, float right)
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(channels, Ones(100)[..(100 * channels)]));
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(300), Loops = -1 });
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

    [Theory]
    [InlineData((int)AudioCommandKind.SetVolume)]
    [InlineData((int)AudioCommandKind.SetPan)]
    public void CommandForTheSlotsOldVoice_IsDropped(int kind)
    {
        // The engine queues no command for a voice it knows has finished, so the test queues one, behind the play of the
        // voice that has the slot now. Every word is 1, and each of these would change what is heard.
        using EngineRig rig = new(maxVoices: 1);
        AudioVoice old = rig.Engine.Play(Ramp(rig, 100), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        rig.Engine.Update();
        AudioVoice voice = rig.Engine.Play(Ramp(rig, 1_000), new AudioPlayOptions { Volume = 0.5f });
        rig.Engine.Update();
        List<float> samples = [.. rig.Render(BlockFrames)];
        AudioCommand command = new() { Kind = (AudioCommandKind)kind, Voice = old.Value };
        ((Span<uint>)command.Parameters).Fill(BitConverter.SingleToUInt32Bits(1f));
        rig.Queue(in command);
        rig.Engine.Update();

        samples.AddRange(rig.Render(2 * BlockFrames));

        Assert.Equal(old.Value.Index, voice.Value.Index);
        AssertFrames(3 * BlockFrames, t => RampFrame(t, 0.5f), [.. samples]);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
    }
}
