using System.Linq;
using System.Numerics;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>What a play does when every voice is in use.</summary>
public sealed class VoiceStealingTests
{
    [Fact]
    public void Rejected_StaysFinished()
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = Side(rig, 0, frames: 100);
        AudioClip unheard = Side(rig, 0);
        _ = rig.PlayMany(clip, 2);

        AudioVoice rejected = rig.Engine.Play(unheard, new AudioPlayOptions());
        AudioVoice other = rig.Engine.Play(unheard, new AudioPlayOptions());

        Assert.False(rejected.IsNone);
        Assert.NotEqual(rejected, other);
        AssertFinished(rig, rejected);
        AssertFinished(rig, other);
        Assert.Equal((2, 0), (rig.Engine.StagedCommands, EngineRig.VoiceReferences(unheard)));
        for (int i = 0; i < 500; i++)
        {
            // Both voices end in the block, and make room for the next two.
            rig.Engine.Update();
            _ = rig.Render(BlockFrames);
            _ = rig.PlayMany(clip, 2);
            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(rejected));
        }

        AssertFinished(rig, rejected);
        Assert.Equal(2, rig.Engine.VoicesRejected);
    }

    [Fact]
    public void FinishedVoice_IsReusedFirst()
    {
        // The first voice has finished, and no update has seen it yet.
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = Side(rig, 0, frames: 100);
        AudioVoice finished = rig.Engine.Play(clip, new AudioPlayOptions());
        AudioVoice playing = rig.Engine.Play(Side(rig, 0), new AudioPlayOptions());
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);

        AudioVoice next = rig.Engine.Play(Side(rig, 1), new AudioPlayOptions());

        Assert.Equal(new Handle(finished.Value.Index, 2), next.Value);
        Assert.True(rig.Engine.IsPlaying(playing));
        Assert.Equal(0, rig.Engine.VoicesRejected);
        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        rig.Engine.Update();
        AssertFrames(BlockFrames, _ => (1f, 1f), rig.Render(BlockFrames));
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
}
