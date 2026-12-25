using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Tests.Engine;
using BrutalEngine.Core;
using Xunit;
using static BrutalEngine.Audio.Tests.Streaming.StreamVoiceTests;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>What a play of a stream takes, what it leaves when it fails, and when everything is given back.</summary>
public sealed class StreamPlayTests
{
    // 256 clips have filled the staging buffer, so a play allocates its ring first and then a larger buffer. In the rows with
    // isFull they have all voice slots too, and one of them has to give way.
    [Theory]
    [InlineData("ring", false)]
    [InlineData("ring", true)]
    [InlineData("room for the command", false)]
    [InlineData("room for the command", true)]
    [InlineData("thread", false)]
    [InlineData("thread", true)]
    public void FailedStep_LeavesTheSource(string step, bool isFull)
    {
        int starts = 0;
        using EngineRig rig = new(
            maxVoices: isFull ? 256 : 300,
            startStreams: _ => starts += step == "thread" && starts == 0 ? throw new InsufficientMemoryException($"No thread, {++starts}.") : 1);
        AudioVoice[] voices = rig.PlayMany(rig.Clip(), 256);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        rig.Allocator.FailAfter = step switch { "ring" => 0, "room for the command" => 1, _ => -1 };
        List<string> calls = [];
        ScriptedSource source = new("a", calls, 100_000);

        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Engine.Play(source, new AudioPlayOptions()));

        Assert.All(voices, voice => Assert.True(rig.Engine.IsPlaying(voice)));
        Assert.Equal((256, 256, 0, 0), (rig.Engine.LiveVoices, rig.Engine.StagedCommands, rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(blocks, rig.EngineMemory.LiveAllocationCount);
        rig.Engine.Streams.RunOnce();
        Assert.Empty(calls);

        // The engine has one slot for streams, and the source takes it now.
        AudioVoice voice = rig.Engine.Play(source, new AudioPlayOptions());
        Assert.Equal(isFull ? new Handle(0, 2) : new Handle(256, 1), voice.Value);
        rig.Engine.Update();
        rig.Engine.Streams.RunOnce();
        _ = rig.Render(256);
        rig.Engine.Update();
        _ = rig.Render(256);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
        Assert.Equal("a Start 0 0 -1", calls[0]);
        Assert.Equal(isFull ? 1 : 0, rig.Engine.VoicesStolen);
        Assert.Equal(step == "thread" ? 2 : 1, starts);
    }

    [Theory]
    [InlineData("null", typeof(ArgumentNullException), "source")]
    [InlineData("playing", typeof(ArgumentException), "source")]
    [InlineData("playing, bad pitch", typeof(ArgumentException), "source")]
    [InlineData("over, not disposed", typeof(ArgumentException), "source")]
    [InlineData("bad pitch", typeof(ArgumentOutOfRangeException), "options")]
    [InlineData("bad pitch, stale bus", typeof(ArgumentOutOfRangeException), "options")]
    [InlineData("stale bus", typeof(StaleHandleException), null)]
    public void Misuse_Throws(string what, Type type, string? paramName)
    {
        using EngineRig rig = new(maxStreams: 2);
        ScriptedSource source = Source(2, 48_000, 100);
        if (what.StartsWith("playing", StringComparison.Ordinal) || what.StartsWith("over", StringComparison.Ordinal))
        {
            _ = rig.Engine.Play(source, new AudioPlayOptions());
            if (what.StartsWith("over", StringComparison.Ordinal))
            {
                _ = rig.RenderStreams(256);
                rig.Engine.Update();
                Assert.Equal((0, 0), (rig.Engine.LiveVoices, source.Disposals));
            }
        }

        int live = rig.Engine.LiveVoices;
        AudioPlayOptions options = new()
        {
            Pitch = what.Contains("bad pitch", StringComparison.Ordinal) ? 5f : 1f,
            Bus = what.Contains("stale bus", StringComparison.Ordinal) ? new AudioBus(new Handle(9, 9)) : default,
        };

        Exception thrown = Assert.ThrowsAny<Exception>(() => rig.Engine.Play(what == "null" ? null! : source, options));

        Assert.IsType(type, thrown);
        Assert.Equal(paramName, (thrown as ArgumentException)?.ParamName);
        Assert.Equal((live, 0, 0), (rig.Engine.LiveVoices, rig.Engine.VoicesRejected, source.Disposals));

        // Another one plays, and so does this one unless the engine has it.
        Assert.True(rig.Engine.IsPlaying(rig.Engine.Play(live > 0 || what[0] == 'o' ? Source(2, 48_000, 100) : source, new AudioPlayOptions())));
    }

    // A setup without the built-in music bus has it all the same, as it has sfx for a clip.
    [Theory]
    [InlineData(false, null, "music")]
    [InlineData(true, null, "music")]
    [InlineData(true, "ui", "ui")]
    public void Bus_IsMusicUnlessNamed(bool isListed, string? named, string expected)
    {
        using EngineRig rig = new(setup: new AudioMixerSetup { Buses = isListed ? [new() { Name = "ui" }, new() { Name = "music", Volume = 0.5f }] : [new() { Name = "ui" }] });
        AudioVoice voice = rig.Engine.Play(Source(2, 48_000, 1_000), new AudioPlayOptions { Bus = named is null ? default : rig.Engine.GetBus(named) });
        AudioVoice clip = rig.Engine.Play(rig.Clip(1_000), new AudioPlayOptions { Bus = rig.Engine.GetBus(expected) });

        float[] samples = rig.RenderStreams(256);

        Assert.Equal(rig.RecordOf(clip).Bus, rig.RecordOf(voice).Bus);
        Assert.Equal(Wave(0) * (isListed && named is null ? 0.5f : 1f), samples[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Stealing_IsForStreamsToo(bool stolenIsStream)
    {
        // Two voice slots: the first voice gives way to the third, one of the two is a stream, and the second goes on.
        using EngineRig rig = new(maxVoices: 2);
        ScriptedSource source = Source(1, 48_000, 100_000);
        AudioVoice Play(bool isStream) => isStream
            ? rig.Engine.Play(source, new AudioPlayOptions { Pan = -1f, Priority = 9 })
            : rig.Engine.Play(rig.Clip(ClipPayloadWriter.Float32(1, [.. Enumerable.Range(0, 1_000).Select(i => Wave(i))])), new AudioPlayOptions { Pan = -1f, Priority = 9 });
        AudioVoice stolen = Play(stolenIsStream);
        AudioVoice second = rig.Engine.Play(rig.Clip(10_000), new AudioPlayOptions { Priority = 9 });
        _ = rig.RenderStreams(256);

        AudioVoice voice = Play(!stolenIsStream);
        float[] samples = rig.RenderStreams(512);

        Assert.Equal((stolen.Value.Index, 1L), (voice.Value.Index, rig.Engine.VoicesStolen));
        Assert.Equal(
            Enumerable.Range(0, 512).Select(t => Wave(t) + (t < 240 ? Wave(t + 256) * (1f - ((t + 1) / 240f)) : 0f)),
            samples.Where((_, i) => i % 2 == 0));
        Assert.Equal([Finished(stolen, AudioFinishReason.Stolen, 0)], rig.Events);
        Assert.True(rig.Engine.IsPlaying(voice) && rig.Engine.IsPlaying(second));
        Assert.Equal(stolenIsStream ? 1 : 0, source.Disposals);
    }

    [Fact]
    public void DisposedClip_LeavesTheStream()
    {
        using EngineRig rig = new();
        AudioVoice stream = rig.Engine.Play(Source(2, 48_000, 100_000), new AudioPlayOptions());
        AudioClip clip = rig.Clip(10_000);
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        _ = rig.RenderStreams(256);
        clip.Dispose();

        _ = rig.RenderStreams(1_024);

        Assert.Equal([Finished(voice, AudioFinishReason.ClipDisposed, 256 + 240)], rig.Events);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(stream));
    }

    // What the stream is doing when the engine is disposed. The last rows call the engine, which only its owner thread may do.
    [Theory]
    [InlineData("not started")]
    [InlineData("pending")]
    [InlineData("playing")]
    [InlineData("paused")]
    [InlineData("stolen")]
    [InlineData("failing")]
    [InlineData("over")]
    [InlineData("over, let go of")]
    [InlineData("rejected")]
    [InlineData("calls from Start")]
    [InlineData("calls from Read")]
    public void Dispose_EndsEverySource(string what)
    {
        int blocks = 0;
        using EngineRig rig = new(maxVoices: 1);
        ScriptedSource source = new("a", null, what.StartsWith("over", StringComparison.Ordinal) ? 100 : 100_000)
        {
            OnStart = () =>
            {
                if (what == "calls from Start")
                {
                    rig.Engine.Update();
                }

                return Result.Success;
            },
            OnRead = (before, given) => what switch
            {
                "calls from Read" => rig.Engine.IsPlaying(default) ? 0 : 0,
                "failing" => new EngineError(ErrorKind.Io, "disk gone"),
                _ => given,
            },
            OnDispose = () => blocks -= rig.EngineMemory.LiveAllocationCount,
        };
        AudioVoice voice = rig.Engine.Play(source, new AudioPlayOptions { StartPaused = what == "paused", StartAt = new AudioTime(what == "pending" ? 9_999 : 0) });
        rig.Engine.Update();
        if (what != "not started")
        {
            // On another thread, as the worker's own would.
            Thread pass = new(rig.Engine.Streams.RunOnce);
            pass.Start();
            Assert.True(pass.Join(TimeSpan.FromSeconds(30)), "The pass didn't end.");
            _ = rig.Render(256);
        }

        if (what == "stolen")
        {
            _ = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        }
        else if (what == "over, let go of")
        {
            rig.Engine.Update();
        }
        else if (what == "rejected")
        {
            ScriptedSource rejected = new("b", null, 100);
            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(rig.Engine.Play(rejected, new AudioPlayOptions())));
            Assert.Equal(1, rejected.Disposals);
        }
        else if (what.StartsWith("calls", StringComparison.Ordinal))
        {
            rig.Engine.Update();
            Assert.Equal([AudioEventKind.StreamFailed, AudioEventKind.VoiceFinished], rig.Engine.Events.ToArray().Select(e => e.Kind));
            Assert.Equal(new AudioEvent(AudioEventKind.VoiceFinished, voice, AudioFinishReason.Failed, default, null), rig.Engine.Events[1]);
            EngineError error = Assert.NotNull(rig.Engine.Events[0].Error);
            Assert.Contains(what.EndsWith("Start", StringComparison.Ordinal) ? "AudioEngine.Update" : "AudioEngine.IsPlaying", error.Message, StringComparison.Ordinal);
        }

        // Nothing is freed before the source is gone, which may still write to its ring.
        Assert.Equal(0, source.Disposals);
        blocks = rig.EngineMemory.LiveAllocationCount;

        rig.Engine.Dispose();
        rig.Engine.Dispose();

        Assert.Equal((1, 0, 0), (source.Disposals, blocks, rig.EngineMemory.LiveAllocationCount));
    }

    [Fact]
    public void Slot_IsFreeOnceTheSourceIsGone()
    {
        // The mixer is done with the voice, but the stream thread may still write to the ring until it disposes the source.
        using EngineRig rig = new(maxVoices: 1);
        int blocks = rig.EngineMemory.LiveAllocationCount;
        ScriptedSource source = Source(2, 48_000, 100);
        AudioVoice voice = rig.Engine.Play(source, new AudioPlayOptions());
        int place = rig.SourceOf(voice);
        _ = rig.RenderStreams(256);
        for (int i = 0; i < 3; i++)
        {
            rig.Engine.Update();
            Assert.Equal((voice.Value, 0, blocks + 1), (rig.Engine.Sources[place].Voice, source.Disposals, rig.EngineMemory.LiveAllocationCount));
        }

        // The voice's slot is free, the one for streams isn't, and no voice gets the place.
        AudioVoice clip = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        Assert.True(rig.Engine.IsPlaying(clip));
        Assert.NotEqual(place, rig.SourceOf(clip));
        Assert.False(rig.Engine.IsPlaying(rig.Engine.Play(Source(2, 48_000, 100), new AudioPlayOptions())));

        // A play finds out by itself that the source is gone, without an update.
        rig.Engine.Streams.RunOnce();
        Assert.Equal((1, blocks + 1), (source.Disposals, rig.EngineMemory.LiveAllocationCount));
        Assert.True(rig.Engine.IsPlaying(rig.Engine.Play(Source(2, 48_000, 100), new AudioPlayOptions())));
        Assert.Equal(blocks + 1, rig.EngineMemory.LiveAllocationCount);
    }

    // Both are found by one update, or by a play that looks for a free slot, and the failure still has a voice.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailureAndEnd_ComeInOrder(bool isFoundByPlay)
    {
        EngineError error = new(ErrorKind.Io, "no file");
        using EngineRig rig = new(maxVoices: 1);
        AudioVoice voice = rig.Engine.Play(new ScriptedSource("a", null, 10) { OnStart = () => error }, new AudioPlayOptions());
        rig.Engine.Update();
        rig.Engine.Streams.RunOnce();
        _ = rig.Render(256);
        if (isFoundByPlay)
        {
            Assert.Equal(new Handle(0, 2), rig.Engine.Play(rig.Clip(), new AudioPlayOptions()).Value);
        }

        rig.Engine.Update();

        Assert.Equal(
            [new AudioEvent(AudioEventKind.StreamFailed, voice, AudioFinishReason.None, default, error), Finished(voice, AudioFinishReason.Failed, 0)],
            rig.Engine.Events.ToArray());
    }

    [Fact]
    public void FailureOfAVoiceThatIsGone_GivesNoEvent()
    {
        // The voice is stopped and its slot given away while the stream thread is in a read, which then fails.
        using EngineRig rig = new(maxVoices: 1);
        AudioVoice voice = default;
        AudioVoice next = default;
        AudioEvent[] events = [];
        ScriptedSource source = new("a", null, 100_000)
        {
            OnRead = (before, given) =>
            {
                if (before == 0)
                {
                    return given;
                }

                _ = rig.Render(256);
                _ = rig.Engine.Stop(voice);
                rig.Engine.Update();
                _ = rig.Render(256);
                rig.Engine.Update();
                events = rig.Engine.Events.ToArray();
                next = rig.Engine.Play(rig.Clip(10_000), new AudioPlayOptions());
                return new EngineError(ErrorKind.Io, "disk gone");
            },
        };
        voice = rig.Engine.Play(source, new AudioPlayOptions { StartPaused = true });
        rig.Engine.Update();
        rig.Engine.Streams.RunOnce();
        Assert.Equal([Finished(voice, AudioFinishReason.Stopped, 256)], events);
        Assert.Equal(1, rig.StreamEventCount);

        rig.Engine.Update();

        Assert.Empty(rig.Engine.Events.ToArray());
        Assert.Equal((0, 1), (rig.StreamEventCount, source.Disposals));
        Assert.True(rig.Engine.IsPlaying(next));
    }
}
