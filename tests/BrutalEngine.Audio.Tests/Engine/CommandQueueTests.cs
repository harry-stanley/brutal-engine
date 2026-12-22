using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Audio.Internal;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>The way of a command from the staging buffer through the ring, whole and in order whatever has room.</summary>
public sealed class CommandQueueTests
{
    private const int RingCapacity = 256;

    [Fact]
    public void AudioCommand_Layout_Is64Bytes()
    {
        AudioCommand command = default;

        Assert.Equal(64, Unsafe.SizeOf<AudioCommand>());
        Assert.Equal(0, Unsafe.ByteOffset(ref command, ref Unsafe.As<AudioCommandKind, AudioCommand>(ref command.Kind)));
        Assert.Equal(8, Unsafe.ByteOffset(ref command, ref Unsafe.As<Core.Handle, AudioCommand>(ref command.Voice)));
        Assert.Equal(16, Unsafe.ByteOffset(ref command, ref Unsafe.As<long, AudioCommand>(ref command.Frame)));
        Assert.Equal(24, Unsafe.ByteOffset(ref command, ref Unsafe.As<uint, AudioCommand>(ref command.Parameters[0])));
        Assert.Equal(32, Unsafe.SizeOf<AudioCommand.ParameterWords>());
    }

    [Fact]
    public void RingFull_RestPublishedNextUpdate_InOrder()
    {
        using EngineRig rig = new(maxVoices: 300, commandCapacity: RingCapacity);
        AudioVoice[] voices = rig.PlayMany(rig.Clip(), 300);

        rig.Engine.Update();
        Assert.Equal(44, rig.Engine.StagedCommands);

        // Nothing was taken, so the ring is still full: an update moves nothing and drops nothing.
        rig.Engine.Update();
        Assert.Equal(44, rig.Engine.StagedCommands);

        List<AudioCommand> commands = rig.TakeCommands();
        Assert.Equal(RingCapacity, commands.Count);
        Assert.Empty(rig.TakeCommands());
        rig.Engine.Update();
        Assert.Equal(0, rig.Engine.StagedCommands);
        commands.AddRange(rig.TakeCommands());
        Assert.Equal(voices.Select(v => v.Value), commands.Select(c => c.Voice));
        Assert.Equal(Enumerable.Range(0, 300).Select(i => (long)i), commands.Select(c => c.Frame));
    }

    [Fact]
    public void RingPartlyRead_TakesAsManyAsWereRead()
    {
        using EngineRig rig = new(maxVoices: 300, commandCapacity: RingCapacity);
        _ = rig.PlayMany(rig.Clip(), 300);
        rig.Engine.Update();

        for (int i = 0; i < 10; i++)
        {
            Assert.True(rig.Engine.TryTakeCommand(out AudioCommand command));
            Assert.Equal(i, command.Frame);
        }

        rig.Engine.Update();

        Assert.Equal(34, rig.Engine.StagedCommands);
        Assert.Equal(Enumerable.Range(10, RingCapacity).Select(i => (long)i), rig.TakeCommands().Select(c => c.Frame));
    }

    [Fact]
    public void StagingGrows_LoggedOnce_AllPublished()
    {
        const int Commands = 10_000;
        using EngineRig rig = new(maxVoices: 1, commandCapacity: RingCapacity);
        AudioVoice voice = Assert.Single(rig.PlayMany(rig.Clip(), 1));
        for (int i = 1; i < Commands; i++)
        {
            Assert.True(rig.Engine.Stop(voice, new AudioTime(i), 0f));
        }

        // Six growths, from 256 to 16,384.
        Assert.Equal(16_384, rig.Engine.StagingCapacity);
        Assert.Contains("grew from 256 to 512", Assert.Single(rig.Log), StringComparison.Ordinal);
        List<long> frames = [];
        for (int update = 0; update < 40; update++)
        {
            Assert.Equal(Commands - frames.Count, rig.Engine.StagedCommands);
            rig.Engine.Update();
            frames.AddRange(rig.TakeCommands().Select(c => c.Frame));
        }

        Assert.Equal(Enumerable.Range(0, Commands).Select(i => (long)i), frames);
        Assert.Equal(0, rig.Engine.StagedCommands);

        // The buffer keeps its size, in one block: the old ones are freed.
        Assert.Equal(16_384, rig.Engine.StagingCapacity);
        Assert.Equal(6, rig.EngineMemory.LiveAllocationCount);
        NativeAllocationInfo buffer = Assert.Single(rig.EngineMemory.GetLiveAllocations(), b => b.ByteCount == 16_384 * 64);
        Assert.Equal((nuint)64, buffer.Alignment);
        _ = Assert.Single(rig.Log);
    }

    [Fact]
    public void Engine_StagingGrows_WarnsOnceWithBothSizes()
    {
        using EngineRig rig = new(maxVoices: 1024, commandCapacity: RingCapacity);
        AudioClip clip = rig.Clip();
        _ = rig.PlayMany(clip, 256);
        Assert.Equal(256, rig.Engine.StagingCapacity);
        Assert.Empty(rig.Log);

        _ = rig.PlayMany(clip, 1);
        Assert.Equal(512, rig.Engine.StagingCapacity);
        string entry = Assert.Single(rig.Log);
        Assert.StartsWith("Warning Audio: ", entry, StringComparison.Ordinal);
        Assert.Contains("grew from 256 to 512", entry, StringComparison.Ordinal);
        Assert.Contains("AudioEngineOptions.CommandCapacity", entry, StringComparison.Ordinal);
        Assert.Contains("the mixer isn't taking them", entry, StringComparison.Ordinal);

        _ = rig.PlayMany(clip, 256);
        Assert.Equal(1024, rig.Engine.StagingCapacity);
        _ = Assert.Single(rig.Log);
    }

    [Fact]
    public void StagingGrows_OldestMidBuffer_KeepsOrder()
    {
        // The first 100 commands go out, so the oldest of the next 256 sits in slot 100 and the buffer wraps when it fills.
        using Rig rig = new(RingCapacity);
        for (int i = 0; i < 100; i++)
        {
            rig.Staging.Stage(new AudioCommand { Frame = i });
        }

        rig.Staging.PublishTo(rig.Ring);
        Assert.Equal(100, rig.Take().Count);
        for (int i = 100; i < 357; i++)
        {
            Assert.Equal(256, rig.Staging.Capacity);
            rig.Staging.Stage(new AudioCommand { Frame = i });
        }

        Assert.Equal(512, rig.Staging.Capacity);
        rig.Staging.PublishTo(rig.Ring);
        List<long> frames = rig.Take();
        rig.Staging.PublishTo(rig.Ring);
        frames.AddRange(rig.Take());
        Assert.Equal(Enumerable.Range(100, 257).Select(i => (long)i), frames);
    }

    [Fact]
    public void PublishTo_ReaderOnAnotherThread_SeesWholeBatches()
    {
        // This thread stages, publishes and takes batch after batch. The other one, which stands in for the audio side,
        // only looks: it must see no command or all 200. Any other count is a batch published in parts, unless a batch
        // is being taken at that moment. Neither thread waits for the other, because on a busy machine each such wait
        // costs a time slice. Without waits the writer can also lose its core in the middle of a batch, so the other
        // thread finds a batch published in parts even when both share a core.
        const int Batches = 40_000;
        const int BatchSize = 200;
        const int LimitSeconds = 30;
        using Rig rig = new(RingCapacity);
        bool looking = false;
        int taking = 0;
        int partial = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(LimitSeconds));
        Thread audio = new(() =>
        {
            Volatile.Write(ref looking, true);
            for (int look = 1; !stop.IsCancellationRequested; look++)
            {
                // Odd while a batch is being taken; when it changes, the count can mix two moments.
                int before = Volatile.Read(ref taking);
                int count = rig.Ring.Count;
                if (count is not (0 or BatchSize) && before % 2 == 0 && before == Volatile.Read(ref taking))
                {
                    partial = count;
                    stop.Cancel();
                }

                if (look % 1_000 == 0)
                {
                    _ = Thread.Yield();
                }
            }
        })
        { IsBackground = true };
        audio.Start();
        while (!Volatile.Read(ref looking) && !stop.IsCancellationRequested)
        {
            _ = Thread.Yield();
        }

        int batches = 0;
        int taken = BatchSize;
        while (batches < Batches && taken == BatchSize && !stop.IsCancellationRequested)
        {
            for (int i = 0; i < BatchSize; i++)
            {
                rig.Staging.Stage(default);
            }

            rig.Staging.PublishTo(rig.Ring);
            Volatile.Write(ref taking, taking + 1);
            taken = 0;
            while (rig.Ring.TryRead(out _))
            {
                taken++;
            }

            Volatile.Write(ref taking, taking + 1);
            batches++;
        }

        stop.Cancel();
        Assert.True(audio.Join(TimeSpan.FromSeconds(60)), "The audio side didn't finish.");
        Assert.Equal(0, partial);
        Assert.Equal(BatchSize, taken);
        Assert.True(
            batches == Batches,
            $"Stopped by the limit of {LimitSeconds} s or from outside, not by a wrong batch: {batches} of {Batches} batches were published, each whole.");
    }

    [Fact]
    public void RandomOperations_MatchQueueModel()
    {
        int grown = 0;
        int leftStaged = 0;

        // Each step is a kind and a count: stage that many commands, publish, or take that many.
        Gen.Select(Gen.Int[0, 9], Gen.Int[0, 12]).Array[1, 60].Sample(
            steps =>
            {
                using Rig rig = new(capacity: 8);
                Queue<long> staged = new();
                Queue<long> published = new();
                long next = 1;
                foreach ((int kind, int count) in steps)
                {
                    if (kind < 5)
                    {
                        for (int i = 0; i < count; i++)
                        {
                            rig.Staging.Stage(new AudioCommand { Frame = next });
                            staged.Enqueue(next++);
                        }
                    }
                    else if (kind < 8)
                    {
                        rig.Staging.PublishTo(rig.Ring);
                        while (published.Count < 8 && staged.TryDequeue(out long moved))
                        {
                            published.Enqueue(moved);
                        }

                        leftStaged += staged.Count > 0 ? 1 : 0;
                    }
                    else
                    {
                        for (int i = 0; i < count; i++)
                        {
                            Assert.Equal(published.TryDequeue(out long expected), rig.Ring.TryRead(out AudioCommand command));
                            Assert.Equal(expected, command.Frame);
                        }
                    }

                    Assert.Equal(staged.Count, rig.Staging.Count);
                    Assert.Equal(published.Count, rig.Ring.Count);
                }

                grown += rig.Staging.Capacity > 8 ? 1 : 0;
            },
            iter: 1_000,
            threads: 1);

        Assert.True(grown > 100, $"only {grown} cases grew the buffer");
        Assert.True(leftStaged > 100, $"only {leftStaged} publishes left commands staged");
    }

    /// <summary>A staging buffer and a ring of the same capacity, without an engine.</summary>
    private sealed class Rig : IDisposable
    {
        public Rig(int capacity)
        {
            Memory = new TrackingAllocator(new HeapAllocator(), nameof(CommandQueueTests));
            Staging = new CommandStaging(capacity, Memory, default(LogCategory));
            Ring = new NativeRing<AudioCommand>(capacity, Memory);
        }

        public TrackingAllocator Memory { get; }

        public CommandStaging Staging { get; }

        public NativeRing<AudioCommand> Ring { get; }

        /// <summary>Takes every published command and returns their frames.</summary>
        public List<long> Take()
        {
            List<long> frames = [];
            while (Ring.TryRead(out AudioCommand command))
            {
                frames.Add(command.Frame);
            }

            return frames;
        }

        public void Dispose()
        {
            Staging.Dispose();
            Staging.Dispose();
            Ring.Dispose();
            Memory.ThrowIfLeaks();
        }
    }
}
