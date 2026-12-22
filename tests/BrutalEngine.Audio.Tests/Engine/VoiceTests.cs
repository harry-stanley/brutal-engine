using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

public sealed class VoiceTests
{
    [Fact]
    public void Play_StagesCommand_AddsReference()
    {
        using EngineRig rig = new();
        AudioClip clip = rig.Clip(frames: 100, loopStart: 40);
        _ = rig.Engine.Play(rig.Clip(), new AudioPlayOptions());
        AudioPlayOptions options = new()
        {
            Bus = new AudioBus(new Handle(5, 6)),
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

        // The paused word, then three words no option uses yet: the bus, the scope and the priority aren't sent.
        Assert.Equal([1u, 0u, 0u, 0u], [command.Parameters[4], command.Parameters[5], command.Parameters[6], command.Parameters[7]]);
        VoiceEntry entry = rig.Engine.GetEntry(command.Voice);
        Assert.Same(clip, entry.Clip);
        Assert.Equal(11, entry.StartFrame);
        Assert.Equal(7, entry.LoopStartFrame);
        Assert.Equal(3, entry.Loops);

        rig.Engine.Update();
        Assert.Empty(rig.TakeCommands());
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
        VoiceEntry entry = rig.Engine.GetEntry(voice.Value);
        Assert.Equal(expected, entry.LoopStartFrame);
        Assert.Equal(99, entry.StartFrame);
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
        // As many voices as the staging buffer holds commands, so the refused play finds the buffer full too.
        using EngineRig rig = new(maxVoices: 256, commandCapacity: 256);
        AudioClip clip = rig.Clip();
        AudioVoice[] voices = rig.PlayMany(clip, 256);
        Assert.Equal(256, voices.Distinct().Count());

        AudioVoice refused = rig.Engine.Play(clip, new AudioPlayOptions());

        Assert.Equal(default, refused);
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

    [Fact]
    public void PlayAndUpdate_DoNotAllocate()
    {
        const int Frames = 500;
        using EngineRig rig = new(maxVoices: 1024, commandCapacity: 256);
        AudioClip clip = rig.Clip();

        // Warm up the exact calls first, so first-use runtime work isn't counted.
        RunFrame(rig, clip);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Frames; i++)
        {
            RunFrame(rig, clip);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(2 * (Frames + 1), rig.Engine.LiveVoices);

        static void RunFrame(EngineRig rig, AudioClip clip)
        {
            AudioPlayOptions options = new() { Volume = 0.5f };
            _ = rig.Engine.Play(clip, options);
            _ = rig.Engine.Play(clip, options);
            rig.Engine.Update();
            while (rig.Engine.TryTakeCommand(out _))
            {
            }
        }
    }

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
