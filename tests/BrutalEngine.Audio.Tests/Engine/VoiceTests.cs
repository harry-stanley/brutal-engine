using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

public sealed class VoiceTests
{
    private static readonly string[] _setters =
        ["Stop now", "Stop", "SetPaused", "SetVolume", "SetPitch", "SetPan", "SetPosition"];

    [Fact]
    public void Play_StagesCommand_AddsReference_Pending()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(frames: 100, loopStart: 40);
        _ = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        AudioPlayOptions options = new()
        {
            Bus = rig.Engine.GetBus("ui"),
            Scope = new AudioScope(new Handle(7, 8)),
            Priority = 9,
            Volume = 0.5f,
            Pitch = 2f,
            Pan = -0.25f,
            Loops = 3,
            LoopStartFrame = 7,
            StartFrame = 11,
            StartAt = new AudioTime(48_000),
            FadeInSeconds = 1.5f,
            StartPaused = true,
        };

        AudioVoice voice = rig.Engine.Play(clip, options);

        Assert.False(voice.IsNone);
        Assert.Equal(new Handle(1, 1), voice.Value);
        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(voice));
        Assert.True(rig.Engine.IsPlaying(voice));
        Assert.Equal(2, rig.Engine.LiveVoices);
        Assert.Equal(1, EngineRig.VoiceReferences(clip));

        // Staged only: the audio side sees the command after Update, once.
        Assert.Equal(2, rig.Engine.StagedCommands);
        Assert.Empty(rig.TakeCommands());
        rig.Engine.Update();
        Assert.Equal(0, rig.Engine.StagedCommands);
        AudioCommand command = rig.TakeCommands()[1];
        Assert.Equal(AudioCommandKind.Play, command.Kind);
        Assert.Equal(voice.Value, command.Voice);
        Assert.Equal(48_000, command.Frame);
        Assert.Equal(0.5f, EngineRig.Parameter(command, 0));
        Assert.Equal(2f, EngineRig.Parameter(command, 1));
        Assert.Equal(-0.25f, EngineRig.Parameter(command, 2));
        Assert.Equal(1.5f, EngineRig.Parameter(command, 3));

        // The paused word, a stop's reason, the place of the source, and a word nothing uses yet: the scope and the priority
        // aren't sent, and the bus is with the source. sfx is the bus of slot 2, and ui that of slot 3.
        Assert.Equal([1u, 0u, 1u, 0u], [command.Parameters[4], command.Parameters[5], command.Parameters[6], command.Parameters[7]]);
        VoiceSource source = rig.Engine.Sources[1];
        Assert.Equal((2, 3), (rig.Engine.Sources[0].Bus, source.Bus));
        Assert.Equal(voice.Value, source.Voice);
        Assert.Same(clip, source.Clip);
        Assert.Equal(11, source.StartFrame);
        Assert.Equal(7, source.LoopStartFrame);
        Assert.Equal(3, source.Loops);

        // Taking the command isn't a report: the voice stays pending until the audio side says otherwise.
        rig.Engine.Update();
        Assert.Empty(rig.TakeCommands());
        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(voice));
    }

    [Theory]
    [InlineData(-1, 40)]
    [InlineData(0, 0)]
    [InlineData(99, 99)]
    public void Play_LoopStart_ResolvedAgainstTheClip(long option, long expected)
    {
        using EngineRig rig = new();
        AudioPlayOptions options = new() { LoopStartFrame = option, StartFrame = 99, StartAt = new AudioTime(-5) };

        AudioVoice voice = rig.Engine.Play(rig.Clip(frames: 100, loopStart: 40), options);

        // Frame 99, the last one, passes for both options. A start in the past is recorded as given.
        VoiceSource source = rig.Engine.Sources[rig.SourceOf(voice)];
        Assert.Equal(expected, source.LoopStartFrame);
        Assert.Equal(99, source.StartFrame);
        rig.Engine.Update();
        AudioCommand command = Assert.Single(rig.TakeCommands());
        Assert.Equal(-5, command.Frame);
        Assert.Equal(0u, command.Parameters[AudioCommand.PausedWord]);
    }

    [Theory]
    [InlineData("null clip", "clip", "")]
    [InlineData("null clip, bad volume", "clip", "")]
    [InlineData("disposed clip", null, "")]
    [InlineData("disposed clip, bad volume", null, "")]
    [InlineData("disposed clip, stale bus", null, "")]
    [InlineData("volume", "options", "AudioPlayOptions.Volume")]
    [InlineData("volume NaN", "options", "AudioPlayOptions.Volume")]
    [InlineData("pitch", "options", "AudioPlayOptions.Pitch")]
    [InlineData("default options", "options", "start from new AudioPlayOptions()")]
    [InlineData("pan", "options", "AudioPlayOptions.Pan")]
    [InlineData("loops", "options", "AudioPlayOptions.Loops")]
    [InlineData("loop start below -1", "options", "AudioPlayOptions.LoopStartFrame must be -1")]
    [InlineData("start below 0", "options", "AudioPlayOptions.StartFrame must be 0 or more")]
    [InlineData("fade", "options", "AudioPlayOptions.FadeInSeconds")]
    [InlineData("start at the end", "options", "AudioPlayOptions.StartFrame must be less than the clip's FrameCount (100).")]
    [InlineData("loop start at the end", "options", "AudioPlayOptions.LoopStartFrame must be less than the clip's FrameCount (100).")]
    [InlineData("both at the end", "options", "AudioPlayOptions.LoopStartFrame must be less than")]
    [InlineData("start at the end, bad fade", "options", "AudioPlayOptions.FadeInSeconds")]
    [InlineData("start at the end, stale bus", "options", "AudioPlayOptions.StartFrame must be less than")]
    public void Play_Misuse_ThrowsBeforeStaging(string misuse, string? paramName, string message)
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(frames: 100);
        AudioClip disposed = rig.Clip();
        disposed.Dispose();
        AudioPlayOptions good = new();
        (AudioClip? played, AudioPlayOptions options, object? actual) = misuse switch
        {
            "null clip" => ((AudioClip?)null, good, (object?)null),
            "null clip, bad volume" => (null, good with { Volume = 5f }, null),
            "disposed clip" => (disposed, good, null),
            "disposed clip, bad volume" => (disposed, good with { Volume = 5f }, null),
            "disposed clip, stale bus" => (disposed, good with { Bus = new AudioBus(new Handle(9, 9)) }, null),
            "volume" => (clip, good with { Volume = 4.5f }, 4.5f),
            "volume NaN" => (clip, good with { Volume = float.NaN }, float.NaN),
            "pitch" => (clip, good with { Pitch = 0.125f }, 0.125f),
            "default options" => (clip, default, 0f),
            "pan" => (clip, good with { Pan = -1.5f }, -1.5f),
            "loops" => (clip, good with { Loops = -2 }, -2),
            "loop start below -1" => (clip, good with { LoopStartFrame = -2 }, -2L),
            "start below 0" => (clip, good with { StartFrame = -1 }, -1L),
            "fade" => (clip, good with { FadeInSeconds = 61f }, 61f),
            "start at the end" => (clip, good with { StartFrame = 100 }, 100L),
            "loop start at the end" => (clip, good with { LoopStartFrame = 100 }, 100L),
            "both at the end" => (clip, good with { LoopStartFrame = 101, StartFrame = 102 }, 101L),
            "start at the end, bad fade" => (clip, good with { StartFrame = 100, FadeInSeconds = -1f }, -1f),
            "start at the end, stale bus" => (clip, good with { StartFrame = 100, Bus = new AudioBus(new Handle(9, 9)) }, 100L),
            _ => throw new ArgumentOutOfRangeException(nameof(misuse), misuse, "Unknown misuse row."),
        };

        Exception thrown = Assert.ThrowsAny<Exception>(() => rig.Engine.Play(played!, options));

        if (ReferenceEquals(played, disposed))
        {
            Assert.Equal(typeof(AudioClip).FullName, Assert.IsType<ObjectDisposedException>(thrown).ObjectName);
        }
        else if (played is null)
        {
            Assert.Equal(paramName, Assert.IsType<ArgumentNullException>(thrown).ParamName);
        }
        else
        {
            ArgumentOutOfRangeException range = Assert.IsType<ArgumentOutOfRangeException>(thrown);
            Assert.Equal(paramName, range.ParamName);
            Assert.Equal(actual, range.ActualValue);
            Assert.Contains(message, range.Message, StringComparison.Ordinal);
        }

        Assert.Equal(0, rig.Engine.StagedCommands);
        Assert.Equal(0, rig.Engine.LiveVoices);
        Assert.Equal(0, EngineRig.VoiceReferences(clip));

        // No handle was spent either: the next voice gets the first one.
        Assert.Equal(new Handle(0, 1), rig.Engine.Play(clip, good).Value);
    }

    [Fact]
    public void Play_NoFreeVoice_ReturnsNone_ChangesNothing()
    {
        // As many voices as the staging buffer holds commands, so the refused play finds the buffer full too. None of them
        // has a priority as low as its own. What it returns is no voice, and reads finished.
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 256);
        Assert.Equal(256, voices.Distinct().Count());

        AudioVoice refused = rig.Engine.Play(clip, new AudioPlayOptions { Priority = 127 });

        Assert.Equal(new Handle(256, 1), refused.Value);
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(refused));
        Assert.All(voices, voice => Assert.True(rig.Engine.IsPlaying(voice)));
        Assert.Equal((0, 1), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(256, rig.Engine.LiveVoices);
        Assert.Equal(256, rig.Engine.StagedCommands);
        Assert.Equal(256, rig.Engine.StagingCapacity);
        Assert.Equal(256, EngineRig.VoiceReferences(clip));

        // It's misuse first, and only then a matter of free voices.
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => rig.Engine.Play(clip, default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Play_FailsWhileGrowing_LeavesNothing(bool clipDisposedMeanwhile)
    {
        // The 257th play has to grow the staging buffer. Either the allocator fails, or the clip is disposed during the
        // growth, as another thread could do after Play checked it, and refuses the voice's reference.
        using EngineRig rig = new(maxVoices: 300, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 256);
        AudioClip next = rig.Clip();
        if (clipDisposedMeanwhile)
        {
            rig.Allocator.BeforeNext = next.Dispose;
        }
        else
        {
            rig.Allocator.FailAfter = 0;
        }

        Exception thrown = Assert.ThrowsAny<Exception>(() => rig.Engine.Play(next, new AudioPlayOptions()));

        Assert.IsType(clipDisposedMeanwhile ? typeof(ObjectDisposedException) : typeof(InsufficientMemoryException), thrown);
        Assert.Equal(0, EngineRig.VoiceReferences(next));
        Assert.Equal(256, rig.Engine.LiveVoices);
        Assert.Equal(256, rig.Engine.StagedCommands);

        // The next play works, on the handle the failed one didn't take, and every command comes out in order.
        AudioVoice last = rig.Engine.Play(clip, new AudioPlayOptions { StartAt = new AudioTime(256) });
        Assert.Equal(new Handle(256, 1), last.Value);
        rig.Engine.Update();
        List<AudioCommand> commands = rig.TakeCommands();
        rig.Engine.Update();
        commands.AddRange(rig.TakeCommands());
        Assert.Equal([.. voices.Select(v => v.Value), last.Value], commands.Select(c => c.Voice));
        Assert.Equal(Enumerable.Range(0, 257).Select(i => (long)i), commands.Select(c => c.Frame));
    }

    [Fact]
    public void Play_SameClipTwice_HoldsTwoReferences()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip();
        AudioVoice first = rig.Engine.Play(clip, new AudioPlayOptions());
        AudioVoice second = rig.Engine.Play(clip, new AudioPlayOptions());

        clip.Dispose();

        Assert.NotEqual(first, second);
        Assert.Equal(2, EngineRig.VoiceReferences(clip));
        Assert.Equal(1, rig.ClipMemory.LiveAllocationCount);
    }

    [Fact]
    public void Dispose_LiveVoices_ReleasesReferencesBeforeEngineMemory()
    {
        // One allocator for the clips and the engine, so the order of the frees shows.
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        TrackingAllocator tracking = new(new HeapAllocator(), nameof(VoiceTests));
        FreeOrderAllocator allocator = new(tracking);
        using var kept = AudioClip.Create([0f, 0f], new AudioFormat(48_000, 1), allocator);
        var disposed = AudioClip.Create([0f], new AudioFormat(48_000, 1), allocator);
        int engineBlocks = tracking.LiveAllocationCount;
        AudioEngineOptions options = new() { Logger = logger, Allocator = allocator, MaxVoices = 3, MaxStreams = 1 };
        var engine = AudioEngine.Create(null, options);
        engineBlocks = tracking.LiveAllocationCount - engineBlocks;
        nint disposedBlock = SampleBlock(disposed);
        _ = engine.Play(kept, new AudioPlayOptions());
        _ = engine.Play(kept, new AudioPlayOptions());
        _ = engine.Play(disposed, new AudioPlayOptions());
        disposed.Dispose();
        Assert.Empty(allocator.Freed);

        engine.Dispose();
        engine.Dispose();

        // The disposed clip's block first, then the engine's; the clip still owned keeps its samples and plays elsewhere.
        Assert.Equal(1 + engineBlocks, allocator.Freed.Count);
        Assert.Equal(disposedBlock, allocator.Freed[0]);
        Assert.Equal(0, EngineRig.VoiceReferences(kept));
        Assert.False(kept.IsDisposed);
        Assert.Equal(1, tracking.LiveAllocationCount);
    }

    [Theory]
    [InlineData("Stop", 0f, 60f)]
    [InlineData("SetVolume", 0f, 4f)]
    [InlineData("SetPitch", 0.25f, 4f)]
    [InlineData("SetPan", -1f, 1f)]
    public void Setters_InvalidValues_Throw(string setter, float min, float max)
    {
        using EngineRig rig = new();
        AudioVoice live = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        CultureInfo culture = CultureInfo.CurrentCulture;
        var comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo.CurrentCulture = comma;
        try
        {
            // An invalid value is misuse whatever the voice, so it throws for default too, where a valid one returns false.
            foreach (AudioVoice voice in (AudioVoice[])[live, default])
            {
                foreach (float value in (float[])[float.NaN, MathF.BitDecrement(min), MathF.BitIncrement(max), float.PositiveInfinity])
                {
                    ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => Set(rig.Engine, setter, voice, value));

                    Assert.Equal(setter == "Stop" ? "fadeSeconds" : setter[3..].ToLowerInvariant(), e.ParamName);
                    Assert.Equal(value, e.ActualValue);
                    Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"from {min} to {max}."), e.Message, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }

        Assert.Equal(1, rig.Engine.StagedCommands);
    }

    [Theory]
    [InlineData("Stop now", 0f, 2, 3, 0L)]
    [InlineData("Stop", 0f, 2, 3, 48_000L)]
    [InlineData("Stop", 60f, 2, 3, -7L)]
    [InlineData("SetPaused", 0f, 3, 4, 0L)]
    [InlineData("SetPaused", 1f, 3, 4, 0L)]
    [InlineData("SetVolume", 0f, 4, 0, 0L)]
    [InlineData("SetVolume", 4f, 4, 0, 0L)]
    [InlineData("SetPitch", 0.25f, 5, 1, 0L)]
    [InlineData("SetPitch", 4f, 5, 1, 0L)]
    [InlineData("SetPan", -1f, 6, 2, 0L)]
    [InlineData("SetPan", 1f, 6, 2, 0L)]
    public void Setters_LiveVoice_QueueOne(string setter, float value, int kind, int word, long frame)
    {
        using EngineRig rig = new();
        AudioVoice voice = rig.PlayMany(rig.Clip(), 2)[1];
        rig.Engine.Update();
        _ = rig.TakeCommands();
        uint[] expected = new uint[8];
        expected[word] = setter == "SetPaused" ? (uint)value : BitConverter.SingleToUInt32Bits(value);

        // Pending, before the audio side has reported anything, then every other state a voice can be changed in.
        foreach (AudioVoiceState state in (AudioVoiceState[])
            [AudioVoiceState.Pending, AudioVoiceState.Playing, AudioVoiceState.Paused, AudioVoiceState.Stopping])
        {
            Assert.Equal(state, rig.Engine.GetState(voice));
            Assert.True(rig.Engine.IsPlaying(voice));

            Assert.True(Set(rig.Engine, setter, voice, value, frame));

            Assert.Equal(1, rig.Engine.StagedCommands);
            rig.Engine.Update();
            AudioCommand command = Assert.Single(rig.TakeCommands());
            Assert.Equal((AudioCommandKind)kind, command.Kind);
            Assert.Equal(voice.Value, command.Voice);
            Assert.Equal(frame, command.Frame);
            Assert.Equal(expected, ((ReadOnlySpan<uint>)command.Parameters).ToArray());
            rig.Engine.ReportVoice(voice.Value, state + 1, AudioFinishReason.None);
        }
    }

    [Theory]
    [InlineData("default")]
    [InlineData("reported finished")]
    [InlineData("finished")]
    [InlineData("finished, slot reused")]
    [InlineData("never issued")]
    public void Setters_FinishedOrDefault_ReturnFalse(string which)
    {
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = rig.Clip();
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Finish(voice);
        if (which != "reported finished")
        {
            rig.Engine.Update();
        }

        if (which == "finished, slot reused")
        {
            Assert.Equal(new Handle(0, 2), rig.Engine.Play(clip, new AudioPlayOptions()).Value);
        }

        voice = which == "default" ? default : which == "never issued" ? new AudioVoice(new Handle(99, 1)) : voice;
        int staged = rig.Engine.StagedCommands;

        Assert.False(rig.Engine.IsPlaying(voice));
        Assert.Equal(which == "default" ? AudioVoiceState.None : AudioVoiceState.Finished, rig.Engine.GetState(voice));
        foreach (string setter in _setters)
        {
            Assert.False(Set(rig.Engine, setter, voice, 1f));
        }

        Assert.Equal(staged, rig.Engine.StagedCommands);
    }

    [Fact]
    public void Setters_FinishedOrDefault_StagingFull_ChangeNothing()
    {
        // The buffer is full and can't grow, so a setter that made room before it looked at the voice would throw.
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioVoice finished = rig.PlayMany(rig.Clip(), 256)[0];
        rig.Finish(finished);
        rig.Allocator.FailAfter = 0;

        foreach (AudioVoice voice in (AudioVoice[])[finished, default])
        {
            foreach (string setter in _setters)
            {
                Assert.False(Set(rig.Engine, setter, voice, 1f));
            }
        }

        Assert.Equal(256, rig.Engine.StagedCommands);
        Assert.Equal(256, rig.Engine.StagingCapacity);
        Assert.Empty(rig.Log);
    }

    [Fact]
    public void SetPosition_LiveVoice_ReturnsFalse()
    {
        // No voice is spatial yet, and the position isn't checked.
        using EngineRig rig = new();
        AudioVoice voice = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());

        Assert.False(rig.Engine.SetPosition(voice, new Vector2(float.NaN, 0f)));

        Assert.Equal(1, rig.Engine.StagedCommands);
    }

    [Fact]
    public void Setter_StagingCantGrow_QueuesNothing()
    {
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioVoice voice = rig.PlayMany(rig.Clip(), 256)[0];
        rig.Allocator.FailAfter = 0;

        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Engine.SetVolume(voice, 0.5f));

        Assert.Equal(256, rig.Engine.StagedCommands);
        Assert.True(rig.Engine.SetVolume(voice, 0.5f));
        Assert.Equal(257, rig.Engine.StagedCommands);
    }

    [Fact]
    public void Update_FinishedVoice_FreesHandleAndClipReference()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip();
        AudioVoice first = rig.Engine.Play(clip, new AudioPlayOptions());
        AudioVoice second = rig.Engine.Play(clip, new AudioPlayOptions());
        clip.Dispose();
        rig.Finish(first, AudioFinishReason.Stopped);

        // Reported, but the engine lets go of the voice only at the next Update.
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(first));
        Assert.Equal(2, rig.Engine.LiveVoices);
        Assert.Equal(2, EngineRig.VoiceReferences(clip));

        rig.Engine.Update();
        rig.Engine.Update();

        Assert.False(rig.Engine.IsPlaying(first));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(first));
        Assert.Equal(AudioFinishReason.Stopped, rig.Engine.GetEntry(first.Value).FinishReason);
        Assert.Equal(1, rig.Engine.LiveVoices);
        Assert.True(rig.Engine.IsPlaying(second));

        // The disposed clip keeps its samples for the second voice, and loses them with it.
        Assert.Equal(1, EngineRig.VoiceReferences(clip));
        Assert.Equal(1, rig.ClipMemory.LiveAllocationCount);
        rig.Finish(second);
        rig.Engine.Update();
        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        Assert.Equal(0, rig.ClipMemory.LiveAllocationCount);
        Assert.Equal(AudioFinishReason.Ended, rig.Engine.GetEntry(second.Value).FinishReason);
    }

    [Fact]
    public void Update_FinishedVoice_KeepsItsClipUntilTheSourceIsDone()
    {
        // The handle and the slot are free as soon as the voice is reported finished, and its samples when the audio side has
        // marked the source done, whatever has the slot by then.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = rig.Clip();
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        int place = rig.SourceOf(voice);
        clip.Dispose();
        rig.Engine.ReportVoice(voice.Value, AudioVoiceState.Finished, AudioFinishReason.Ended);
        rig.Engine.Update();
        AudioVoice next = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        rig.Engine.Update();

        Assert.Equal(new Handle(0, 2), next.Value);
        Assert.Equal(1, EngineRig.VoiceReferences(clip));
        Assert.Equal(2, rig.ClipMemory.LiveAllocationCount);

        rig.Engine.Sources.Finish(place);
        Assert.Equal(2, rig.ClipMemory.LiveAllocationCount);
        rig.Engine.Update();
        rig.Engine.Update();

        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        Assert.Equal(1, rig.ClipMemory.LiveAllocationCount);
        Assert.True(rig.Engine.IsPlaying(next));
    }

    [Fact]
    public void Play_SourceTableFull_IsRejected_ChangesNothing()
    {
        // The audio side reports each voice finished and is done with none of the clips, so a slot is free for every play. The
        // table has 2 x 1 + 8 places.
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = rig.Clip();
        var voices = new AudioVoice[10];
        for (int i = 0; i < voices.Length; i++)
        {
            voices[i] = rig.Engine.Play(clip, new AudioPlayOptions());
            Assert.True(rig.Engine.IsPlaying(voices[i]));
            rig.Engine.ReportVoice(voices[i].Value, AudioVoiceState.Finished, AudioFinishReason.Ended);
            rig.Engine.Update();
        }

        Assert.Equal(0, rig.Engine.LiveVoices);

        for (int i = 0; i < 10_000; i++)
        {
            Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(rig.Engine.Play(clip, new AudioPlayOptions())));
        }

        Assert.Equal((0, 0), (rig.Engine.LiveVoices, rig.Engine.StagedCommands));
        Assert.Equal((0, 10_000), (rig.Engine.VoicesStolen, rig.Engine.VoicesRejected));
        Assert.Equal(10, EngineRig.VoiceReferences(clip));

        // One place is enough for the next voice, on the handle no refused play has taken.
        rig.Engine.Sources.Finish(rig.SourceOf(voices[4]));
        rig.Engine.Update();
        Assert.Equal(new Handle(0, 11), rig.Engine.Play(clip, new AudioPlayOptions()).Value);
        Assert.Equal(10, EngineRig.VoiceReferences(clip));
    }

    [Fact]
    public void Update_SlotReused_OldWordDoesNotFinishNewVoice()
    {
        using EngineRig rig = new(maxVoices: 1);
        AudioClip clip = rig.Clip();
        AudioVoice old = rig.Engine.Play(clip, new AudioPlayOptions());
        rig.Finish(old);
        rig.Engine.Update();

        // The slot's word still says that its last voice, of the older generation, has finished.
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        Assert.Equal(new Handle(0, 2), voice.Value);
        rig.Engine.Update();

        Assert.Equal(AudioVoiceState.Pending, rig.Engine.GetState(voice));
        Assert.Equal(AudioFinishReason.None, rig.Engine.GetEntry(voice.Value).FinishReason);
        Assert.Equal(1, EngineRig.VoiceReferences(clip));
        rig.Engine.ReportVoice(voice.Value, AudioVoiceState.Playing, AudioFinishReason.None);
        Assert.Equal(AudioVoiceState.Playing, rig.Engine.GetState(voice));
        Assert.Equal(AudioVoiceState.Finished, rig.Engine.GetState(old));
    }

    [Fact]
    public void Update_SlotReused_OldCommandsComeFirst()
    {
        // The ring is full, so commands of the old voice are still staged when its slot goes to a new one.
        using EngineRig rig = new(maxVoices: 1, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioVoice old = rig.Engine.Play(clip, new AudioPlayOptions());
        for (int i = 0; i < 300; i++)
        {
            Assert.True(rig.Engine.SetVolume(old, 0.5f));
        }

        rig.Engine.Update();
        rig.Finish(old);
        rig.Engine.Update();
        AudioVoice voice = rig.Engine.Play(clip, new AudioPlayOptions());
        List<AudioCommand> commands = rig.TakeCommands();
        rig.Engine.Update();
        commands.AddRange(rig.TakeCommands());

        Assert.Equal(302, commands.Count);
        Assert.All(commands[..301], c => Assert.Equal(old.Value, c.Voice));
        Assert.Equal((AudioCommandKind.Play, voice.Value), (commands[301].Kind, commands[301].Voice));
    }

    [Fact]
    public void Update_SeveralFinished_CollectsEachAndNoOther()
    {
        using EngineRig rig = new(maxVoices: 6);
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 6);
        int[] finished = [0, 2, 5];
        foreach (int i in finished)
        {
            rig.Finish(voices[i]);
        }

        rig.Engine.Update();

        Assert.Equal(3, rig.Engine.LiveVoices);
        Assert.Equal(3, EngineRig.VoiceReferences(clip));
        Assert.Equal(Enumerable.Range(0, 6).Except(finished), Enumerable.Range(0, 6).Where(i => rig.Engine.IsPlaying(voices[i])));
    }

    [Fact]
    public void Dispose_FinishedVoices_EachReleasedOnce()
    {
        // One voice live, one reported finished but not collected, one collected before, and one collected while the audio
        // side isn't done with its clip.
        using EngineRig rig = new();
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 4);
        rig.Finish(voices[0]);
        rig.Engine.ReportVoice(voices[3].Value, AudioVoiceState.Finished, AudioFinishReason.Ended);
        rig.Engine.Update();
        rig.Finish(voices[1]);
        Assert.Equal((2, 3), (rig.Engine.LiveVoices, EngineRig.VoiceReferences(clip)));

        rig.Engine.Dispose();

        Assert.Equal(0, EngineRig.VoiceReferences(clip));
        Assert.False(clip.IsDisposed);

        // Nor does the disposed engine keep the clip reachable.
        Assert.All(voices, voice => Assert.Null(rig.Engine.GetEntry(voice.Value).Clip));
        Assert.All(Enumerable.Range(0, rig.Engine.Sources.Places), place => Assert.Null(rig.Engine.Sources[place].Clip));
    }

    [Fact]
    public void AudioSideOnAnotherThread_EveryVoiceFinishes()
    {
        // The other thread is the audio side: it reads each played voice's clip through the source the play command
        // published, marks it done and reports the voice finished, while this thread keeps reusing the slots and places. Each
        // voice gives one event, with the frame of its own report and not the one its slot had before.
        const int Plays = 5_000;
        using EngineRig rig = new(maxVoices: 32, commandCapacity: 256);
        AudioClip[] clips = [rig.Clip(frames: 10), rig.Clip(frames: 20)];
        int taken = 0;
        int wrong = 0;
        Exception? failure = null;
        Dictionary<AudioVoice, long> playing = [];
        int wrongEvents = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Thread audio = new(() =>
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    if (!rig.Engine.TryTakeCommand(out AudioCommand command))
                    {
                        _ = Thread.Yield();
                        continue;
                    }

                    // Play i starts at frame i, on the clip with i's parity.
                    int place = (int)command.Parameters[AudioCommand.SourceWord];
                    VoiceSource source = rig.Engine.Sources[place];
                    wrong += ReferenceEquals(source.Clip, clips[command.Frame % 2]) && source.Voice == command.Voice ? 0 : 1;
                    rig.Engine.Sources.Finish(place);
                    rig.Engine.ReportVoice(command.Voice, AudioVoiceState.Finished, AudioFinishReason.Ended, command.Frame + 7);
                    taken++;
                }
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        audio.Start();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < Plays && watch.Elapsed < TimeSpan.FromSeconds(30);)
        {
            // Only while a slot is free, so every voice gets a report of its own.
            if (rig.Engine.LiveVoices < 32)
            {
                playing.Add(rig.Engine.Play(clips[i % 2], new AudioPlayOptions { StartAt = new AudioTime(i) }), i);
                i++;
            }

            Update();
        }

        while (rig.Engine.LiveVoices > 0 && watch.Elapsed < TimeSpan.FromSeconds(30))
        {
            Update();
        }

        stop.Cancel();
        Assert.True(audio.Join(TimeSpan.FromSeconds(30)), "The audio side didn't finish.");
        Assert.Null(failure);
        Assert.Equal((Plays, 0), (taken, wrong));
        Assert.Equal(0, rig.Engine.LiveVoices);
        Assert.Equal((0, 0), (playing.Count, wrongEvents));
        Assert.All(clips, clip => Assert.Equal(0, EngineRig.VoiceReferences(clip)));

        void Update()
        {
            rig.Engine.Update();
            foreach (AudioEvent e in rig.Engine.Events)
            {
                wrongEvents += playing.Remove(e.Voice, out long frame) && e.Time.Frame == frame + 7 ? 0 : 1;
            }
        }
    }

    [Fact]
    public void SteadyFrames_DoNotAllocate()
    {
        const int Frames = 1_000;
        using EngineRig rig = new(maxVoices: 8, commandCapacity: 256);
        AudioClip clip = rig.Clip();

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int trues = RunFrame(rig, clip);
        Assert.Equal(12, trues);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            trues += RunFrame(rig, clip);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);

        // Every frame's calls took effect, so the window measured the working paths and not the refusals.
        Assert.Equal(12 * (Frames + 1), trues);
        Assert.Equal(0, rig.Engine.LiveVoices);
        Assert.Equal(256, rig.Engine.StagingCapacity);

        // Two voices start and finish in each frame; every member runs once on a live voice and once on a finished one.
        static int RunFrame(EngineRig rig, AudioClip clip)
        {
            AudioEngine engine = rig.Engine;
            AudioVoice voice = engine.Play(clip, new AudioPlayOptions { Volume = 0.5f });
            AudioVoice other = engine.Play(clip, new AudioPlayOptions());
            int trues = CallEach(engine, voice) + CallEach(engine, other);
            engine.Update();
            while (engine.TryTakeCommand(out AudioCommand command))
            {
                if (command.Kind == AudioCommandKind.Play)
                {
                    engine.Sources.Finish((int)command.Parameters[AudioCommand.SourceWord]);
                    engine.ReportVoice(command.Voice, AudioVoiceState.Finished, AudioFinishReason.Ended);
                }
            }

            engine.Update();
            return trues + CallEach(engine, voice) + CallEach(engine, default);
        }

        static int CallEach(AudioEngine engine, AudioVoice voice) =>
            (engine.SetVolume(voice, 0.25f) ? 1 : 0) + (engine.SetPitch(voice, 2f) ? 1 : 0) + (engine.SetPan(voice, -1f) ? 1 : 0)
            + (engine.SetPaused(voice, false) ? 1 : 0) + (engine.SetPosition(voice, Vector2.One) ? 1 : 0)
            + (engine.Stop(voice, new AudioTime(5), 1f) ? 1 : 0) + (engine.Stop(voice) ? 1 : 0)
            + (engine.IsPlaying(voice) && engine.GetState(voice) == AudioVoiceState.Paused ? 1 : 0);
    }

    [Fact]
    public void RefusedPlayAndFullRing_DoNotAllocate()
    {
        // Every voice is live and nothing reads the ring, so each play is refused and each update leaves 44 commands staged.
        const int Frames = 1_000;
        using EngineRig rig = new(maxVoices: 300, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        _ = rig.PlayMany(clip, 300);
        rig.Engine.Update();

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        int refused = RunFrame(rig.Engine, clip);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            refused += RunFrame(rig.Engine, clip);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(Frames + 1, refused);
        Assert.Equal(44, rig.Engine.StagedCommands);

        static int RunFrame(AudioEngine engine, AudioClip clip)
        {
            int refused = engine.IsPlaying(engine.Play(clip, new AudioPlayOptions { Priority = 127 })) ? 0 : 1;
            engine.Update();
            return refused;
        }
    }

    // "Stop now" is the overload without a time; SetPaused takes any value but 0 as true.
    private static bool Set(AudioEngine engine, string setter, AudioVoice voice, float value, long frame = 0) => setter switch
    {
        "Stop now" => engine.Stop(voice),
        "Stop" => engine.Stop(voice, new AudioTime(frame), value),
        "SetPaused" => engine.SetPaused(voice, value != 0f),
        "SetVolume" => engine.SetVolume(voice, value),
        "SetPitch" => engine.SetPitch(voice, value),
        "SetPan" => engine.SetPan(voice, value),
        "SetPosition" => engine.SetPosition(voice, new Vector2(value, value)),
        _ => throw new ArgumentOutOfRangeException(nameof(setter), setter, "Unknown setter."),
    };

    // Only the address is used, to tell the blocks apart.
    private static unsafe nint SampleBlock(AudioClip clip) => (nint)clip.SampleData;

    /// <summary>Passes calls through to another allocator and lists the blocks freed, in order.</summary>
    private sealed unsafe class FreeOrderAllocator(INativeAllocator inner) : INativeAllocator
    {
        public List<nint> Freed { get; } = [];

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            inner.Allocate(byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory)
        {
            Freed.Add((nint)memory);
            inner.Free(memory);
        }
    }
}
