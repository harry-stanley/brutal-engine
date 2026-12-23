using System;
using System.Collections.Generic;
using Xunit;
using static BrutalEngine.Audio.Tests.Mixing.MixerTests;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>
/// The events of the engine: one for each voice that ended, with its reason and the first frame without it, in the update
/// that finds it.
/// </summary>
public sealed class AudioEventTests
{
    [Theory]
    [InlineData("clip ends", 100, AudioFinishReason.Ended, 3, 612)]
    [InlineData("stopped", 3_000, AudioFinishReason.Stopped, 4, 1_008)]
    [InlineData("clip disposed", 3_000, AudioFinishReason.ClipDisposed, 4, 1_008)]
    [InlineData("starts past its end", 100, AudioFinishReason.Ended, 3, 512)]
    public void EachEnd_IsReportedOnce(string what, int frames, AudioFinishReason reason, int update, long time)
    {
        // Update i comes right before block i. The third one, number 2, brings the play, for the block from frame 512 on, and
        // the next one the stop, for the block from 768 on. The other voice plays all the time.
        using EngineRig rig = new(maxVoices: 4);
        AudioVoice other = rig.Engine.Play(rig.Clip(), new AudioPlayOptions { Loops = -1 });
        AudioClip clip = rig.Clip(frames);
        AudioVoice voice = default;
        List<AudioEvent[]> updates = [];
        for (int i = 0; i < 8; i++)
        {
            if (i == 2)
            {
                voice = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(what == "starts past its end" ? 1 : 0) });
            }
            else if (i == 3 && what == "stopped")
            {
                Assert.True(rig.Engine.Stop(voice));
            }
            else if (i == 3 && what == "clip disposed")
            {
                clip.Dispose();
            }

            rig.Engine.Update();
            updates.Add(rig.Engine.Events.ToArray());
            _ = rig.Render(BlockFrames);
        }

        AudioEvent expected = new(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(time), null);
        Assert.All(updates, (events, i) => Assert.Equal(i == update ? [expected] : [], events));
        Assert.Equal((AudioVoiceState.Finished, true), (rig.Engine.GetState(voice), rig.Engine.IsPlaying(other)));
    }

    // What happens to a clip that starts at frame 1,000, its frames, and the first frame without it. A ramp to 0 has its last
    // frame at 0 already, so the one two before is the last that can be heard in every row.
    [Theory]
    [InlineData("nothing", 300, 1_300)]
    [InlineData("nothing", 280, 1_280)]                      // the end of a block
    [InlineData("nothing", 281, 1_281)]
    [InlineData("pitch 2", 300, 1_150)]
    [InlineData("pitch 2 from 1,280 on", 480, 1_434)]        // 280 frames, then 200 more while the pitch ramps up
    [InlineData("pitch 2 from 1,280 on, a stop", 480, 1_434)]    // the same, and the fade from 1,300 on isn't over
    [InlineData("44,100 Hz", 300, 1_327)]
    [InlineData("repeats from 100", 300, 1_700)]             // 300 frames and twice 200
    [InlineData("starts at 100, too late", 1_300, 1_400)]    // the mixer takes it at 1,024, and it skips 924 frames
    [InlineData("fades from 1,100", 3_000, 1_580)]           // over 480 frames
    [InlineData("fades from 1,100", 300, 1_300)]             // and the clip ends sooner
    [InlineData("stopped at 1,290", 535, 1_530)]             // over 240 frames, 5 before the clip ends in the same block
    [InlineData("paused in its fade", 3_000, 1_776)]         // from 1,536 on, over 240 frames
    [InlineData("stopped while paused", 3_000, 1_400)]
    [InlineData("stopped before its start", 3_000, 900)]
    public void Time_IsTheLastFrame(string what, int frames, int time)
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioClip clip = rig.Clip(ClipPayloadWriter.Float32(2, Ones(frames)), what == "44,100 Hz" ? 44_100 : null);
        bool late = what == "starts at 100, too late";
        AudioPlayOptions options = new()
        {
            StartAt = new AudioTime(late ? 100 : 1_000),
            Pitch = what == "pitch 2" ? 2f : 1f,
            Loops = what == "repeats from 100" ? 2 : 0,
            LoopStartFrame = 100,
            StartPaused = what == "stopped while paused",
        };
        (long at, float seconds) = what switch
        {
            "fades from 1,100" => (1_100, 0.01f),
            "pitch 2 from 1,280 on, a stop" => (1_300, 0f),
            "stopped at 1,290" => (1_290, 0f),
            "paused in its fade" => (1_290, 1f),
            "stopped while paused" => (1_400, 1f),
            "stopped before its start" => (900, 1f),
            _ => (long.MaxValue, 0f),
        };
        AudioVoice voice = default;
        List<AudioEvent> events = [];
        List<float> samples = [];
        for (int block = 0; block < 10; block++)
        {
            if (block == (late ? 4 : 0))
            {
                voice = rig.Engine.Play(clip, options);
                Assert.True(at == long.MaxValue || rig.Engine.Stop(voice, new AudioTime(at), seconds));
            }
            else if (block == 5 && what.StartsWith("pitch 2 from", StringComparison.Ordinal))
            {
                Assert.True(rig.Engine.SetPitch(voice, 2f));
            }
            else if (block == 6 && what == "paused in its fade")
            {
                Assert.True(rig.Engine.SetPaused(voice, true));
            }

            rig.Engine.Update();
            events.AddRange(rig.Engine.Events);
            samples.AddRange(rig.Render(BlockFrames));
        }

        AudioFinishReason reason = at == long.MaxValue ? AudioFinishReason.Ended : AudioFinishReason.Stopped;
        Assert.Equal([new AudioEvent(AudioEventKind.VoiceFinished, voice, reason, new AudioTime(time), null)], events);
        Assert.DoesNotContain(samples[(time * 2)..], sample => sample != 0f);
        Assert.Equal(what is not ("stopped while paused" or "stopped before its start"), samples[(time - 2) * 2] != 0f);
    }

    [Fact]
    public void Events_LastOneUpdate()
    {
        using EngineRig rig = new(maxVoices: 2);
        AudioVoice first = Play(rig, 100);
        AudioVoice second = Play(rig, 300);
        Assert.True(rig.Engine.Events.IsEmpty);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        Assert.True(rig.Engine.Events.IsEmpty);
        rig.Engine.Update();
        ReadOnlySpan<AudioEvent> events = rig.Engine.Events;
        Assert.Equal([Ended(first, 100)], events);

        // The second voice ends, and the fourth play needs its slot, but the game goes on reading what the update collected.
        _ = rig.Render(BlockFrames);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(second));
        _ = Play(rig, 3_000);
        _ = Play(rig, 3_000);
        Assert.Equal([Ended(first, 100)], rig.Engine.Events);
        Assert.Equal([Ended(first, 100)], events);

        rig.Engine.Update();
        events = rig.Engine.Events;
        Assert.Equal([Ended(second, 300)], events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);

        // Managed memory, so a span the game still has is no danger, not even behind the engine's end.
        rig.Engine.Dispose();
        Assert.Equal([Ended(second, 300)], events);
    }

    [Fact]
    public void EndsBetweenUpdates_AreKept()
    {
        // Both voices are over before an update has seen that, and the next play finds them because it needs a slot. They come
        // in the order of their slots, not of their ends; the one that ends later comes behind them.
        using EngineRig rig = new(maxVoices: 2);
        AudioVoice first = Play(rig, 200);
        AudioVoice second = Play(rig, 100);
        rig.Engine.Update();
        _ = rig.Render(BlockFrames);
        AudioVoice third = Play(rig, 50);
        Assert.Equal(1, rig.Engine.LiveVoices);
        Finish(rig, third, 7);

        rig.Engine.Update();

        Assert.Equal([Ended(first, 200), Ended(second, 100), Ended(third, 7)], rig.Engine.Events);
        rig.Engine.Update();
        Assert.True(rig.Engine.Events.IsEmpty);
    }

    private static AudioVoice Play(EngineRig rig, int frames) => rig.Engine.Play(rig.Clip(frames), new AudioPlayOptions());

    // Ends a voice in the mixer's place.
    private static void Finish(EngineRig rig, AudioVoice voice, long frame)
    {
        rig.Engine.Sources.Finish(rig.SourceOf(voice));
        rig.Engine.ReportVoice(voice.Value, AudioVoiceState.Finished, AudioFinishReason.Ended, frame);
    }

    private static AudioEvent Ended(AudioVoice voice, long frame) =>
        new(AudioEventKind.VoiceFinished, voice, AudioFinishReason.Ended, new AudioTime(frame), null);
}
