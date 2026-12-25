using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BrutalEngine.Audio.Streaming;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Streaming;

/// <summary>The worker with its own thread.</summary>
public sealed class StreamWorkerThreadTests
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(30);

    [Fact]
    public void Dispose_WaitsForARead()
    {
        // The read of "a" is held until the disposing thread waits. The pass has gone by "first" then, so that one needs another
        // pass for its disposal, and "late" comes too late for its start.
        CancellationToken token = TestContext.Current.CancellationToken;
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim gate = new();
        List<string> calls = [];
        ScriptedSource held = Held(calls, entered, gate, token);
        using StreamRig rig = new(runs: true, passMilliseconds: Timeout.Infinite);
        _ = rig.Add(0, new ScriptedSource("first", calls, 10));
        _ = rig.Add(1, held);
        Thread disposer = new(rig.Worker.Dispose) { IsBackground = true };
        try
        {
            Assert.True(entered.Wait(_limit, token), "The read didn't come.");
            _ = rig.Add(2, new ScriptedSource("late", calls, 100_000));
            disposer.Start();
            Assert.True(SpinWait.SpinUntil(() => (disposer.ThreadState & (System.Threading.ThreadState.WaitSleepJoin | System.Threading.ThreadState.Stopped)) != 0, _limit));

            // It has no limit, or none as short as this at least.
            Assert.False(disposer.Join(TimeSpan.FromMilliseconds(500)), "Dispose returned during the read.");
            Assert.Equal(0, held.Disposals);
        }
        finally
        {
            gate.Set();
        }

        Assert.True(disposer.Join(_limit), "Dispose didn't return.");
        Assert.Equal(
            [
                "first Start 0 0 0", "first Format", "first Read 4096",
                "a Start 0 0 0", "a Format", "a Read 4096", "a Dispose", "late Dispose", "first Dispose",
            ],
            calls);
    }

    [Fact]
    public void Release_DuringItsOwnRead_WaitsForTheCall()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using ManualResetEventSlim entered = new();
        using ManualResetEventSlim gate = new();
        List<string> calls = [];
        ScriptedSource held = Held(calls, entered, gate, token);
        using StreamRig rig = new(runs: true, passMilliseconds: Timeout.Infinite);
        _ = rig.Add(0, held);
        try
        {
            Assert.True(entered.Wait(_limit, token), "The read didn't come.");
            rig.Worker.Release(0);
            Assert.Equal((false, 0), (rig.Worker.IsReleased(0), held.Disposals));
        }
        finally
        {
            gate.Set();
        }

        Assert.True(SpinWait.SpinUntil(() => rig.Worker.IsReleased(0), _limit), "The source wasn't disposed.");
        _ = DisposeSoon(rig);
        Assert.Equal(["a Start 0 0 0", "a Format", "a Read 4096", "a Dispose"], calls);
    }

    [Fact]
    public void InterruptFromASource_OnlyEndsAWait()
    {
        using StreamRig rig = new(runs: true, passMilliseconds: Timeout.Infinite);
        ScriptedSource source = new("a", null, 10)
        {
            OnRead = (before, given) =>
            {
                Thread.CurrentThread.Interrupt();
                return given;
            },
        };
        StreamRing[] rings = [rig.Add(0, source), rig.Add(1, new ScriptedSource("b", null, 10))];
        Assert.True(SpinWait.SpinUntil(() => rings[0].Look(out _) == StreamState.Ended, _limit));

        // The thread goes on: it still disposes the source and reads another one.
        rig.Worker.Release(0);
        Assert.True(SpinWait.SpinUntil(() => rig.Worker.IsReleased(0) && rings[1].Look(out _) == StreamState.Ended, _limit));
        _ = DisposeSoon(rig);
        Assert.Equal(1, source.Disposals);
    }

    [Fact]
    public void Calls_WakeTheThread()
    {
        // Without a call that asks for one, no pass ever comes.
        string? description = null;
        int starts = 0;
        using StreamRig rig = new(
            passMilliseconds: Timeout.Infinite,
            startThread: thread =>
            {
                starts++;
                thread.Start();
            });
        ScriptedSource first = new("a", null, 10)
        {
            OnStart = () =>
            {
                description = $"{Thread.CurrentThread.Name}, {Thread.CurrentThread.IsBackground}, {Thread.CurrentThread.Priority}";
                return Result.Success;
            },
        };
        ScriptedSource second = new("b", null, 10);

        AssertSoon(Ended(rig.Add(0, first)));
        rig.Worker.Release(0);
        AssertSoon(() => rig.Worker.IsReleased(0));
        AssertSoon(Ended(rig.Add(0, second)));
        int disposer = DisposeSoon(rig);

        // One thread makes every call, the disposals too, and it's neither of this test's.
        Assert.Equal((1, "BrutalEngine.Audio streams, True, AboveNormal"), (starts, description));
        Assert.Equal((1, 1), (first.Disposals, second.Disposals));
        int caller = Assert.Single(first.Threads.Union(second.Threads));
        Assert.NotEqual(Environment.CurrentManagedThreadId, caller);
        Assert.NotEqual(disposer, caller);

        static Func<bool> Ended(StreamRing ring) => () => ring.Look(out _) == StreamState.Ended;

        static void AssertSoon(Func<bool> condition) => Assert.True(SpinWait.SpinUntil(condition, _limit), "The thread didn't wake.");
    }

    [Fact]
    public void ThreadWithoutAStream_Ends()
    {
        // What a play that fails behind the start of the thread leaves.
        using StreamRig rig = new(runs: true, passMilliseconds: Timeout.Infinite);
        rig.Worker.Start();

        _ = DisposeSoon(rig);

        Assert.True(rig.Worker.IsReleased(0));
    }

    // The time between two passes. The stop can come at any point of the thread's first pass, and before it; or of any later
    // one, when these come without a pause and the stream has ended.
    [Theory]
    [InlineData(10, 2)]
    [InlineData(0, 1)]
    public void DisposeRightAfterAdd_DisposesTheSource(int passMilliseconds, int streams)
    {
        // Two seconds are enough on a busy machine.
        int rounds = 0;
        var watch = Stopwatch.StartNew();
        for (; rounds < 1_000 && watch.Elapsed < TimeSpan.FromSeconds(2); rounds++)
        {
            ScriptedSource[] sources = [.. Enumerable.Range(0, streams).Select(_ => new ScriptedSource("a", null, 0))];
            using (StreamRig rig = new(runs: true, passMilliseconds))
            {
                StreamRing[] rings = [.. sources.Select((source, slot) => rig.Add(slot, source))];
                Assert.True(passMilliseconds > 0 || SpinWait.SpinUntil(() => rings.All(ring => ring.Look(out _) == StreamState.Ended), _limit));
            }

            Assert.All(sources, source => Assert.Equal(1, source.Disposals));
        }

        Assert.True(rounds > 0);
    }

    [Fact]
    public void Failure_IsThereWithTheState()
    {
        // Whoever sees that a stream has failed finds the error. Two seconds are enough on a busy machine.
        HeapAllocator memory = new();
        using StreamRig rig = new(runs: true, passMilliseconds: Timeout.Infinite);
        int rounds = 0;
        int missing = 0;
        var watch = Stopwatch.StartNew();
        for (; rounds < 100_000 && watch.Elapsed < TimeSpan.FromSeconds(2); rounds++)
        {
            using StreamRing ring = new(memory);
            ScriptedSource source = new("a", null, 0) { OnStart = () => new EngineError(ErrorKind.Io, "no file") };
            StreamFeed feed = rig.Worker.Prepare(source, default, ring);
            rig.Worker.Start();
            rig.Worker.Add(0, StreamRig.VoiceOf(0), feed);
            AwaitFast(() => ring.Look(out _) == StreamState.Failed);
            missing += rig.Failures.TryRead(out _) ? 0 : 1;
            rig.Worker.Release(0);
            AwaitFast(() => rig.Worker.IsReleased(0));
            _ = rig.Failures.TryRead(out _);
        }

        _ = DisposeSoon(rig);
        Assert.Equal(0, missing);
        Assert.True(rounds > 0);

        // Without the waits of a SpinWait, which come too late to see a gap between two writes.
        void AwaitFast(Func<bool> condition)
        {
            for (uint i = 1; !condition(); i++)
            {
                if (i % 4_096 == 0)
                {
                    Assert.True(watch.Elapsed < _limit, "The thread didn't come.");
                    _ = Thread.Yield();
                }
            }
        }
    }

    // The time between two passes, and how many frames this thread waits for before it takes some. With the worker's own 10 ms
    // the rings are mostly empty; without a pause and with a reader that waits they are nearly full all the time.
    [Theory]
    [InlineData(10, 1, 400_000)]
    [InlineData(0, 12_000, 2_000_000)]
    public void RandomStream_ArrivesComplete(int passMilliseconds, int awaited, int frames)
    {
        // The worker fills two rings, and this thread takes pieces of random sizes. Sample i is i + 1.
        using StreamRig rig = new(runs: true, passMilliseconds);
        StreamRing[] rings =
            [rig.Add(0, new ScriptedSource("a", null, frames, channels: 1)), rig.Add(1, new ScriptedSource("b", null, frames + 123, channels: 2))];
        float[] piece = new float[5_000 * 2];
        long[] seen = [0, 0];
        bool[] hasEnded = [false, false];
        long wrong = 0;
        uint random = 2_463_534_242;
        var watch = Stopwatch.StartNew();
        while (hasEnded.Contains(false))
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.True(watch.Elapsed < _limit, $"Only {seen[0]} and {seen[1]} samples came.");
            bool isIdle = true;
            for (int i = 0; i < 2; i++)
            {
                StreamState state = rings[i].Look(out int there);
                hasEnded[i] = state == StreamState.Ended && there == 0;
                if (there == 0 || (state == StreamState.Running && there < awaited))
                {
                    continue;
                }

                random ^= random << 13;
                random ^= random >> 17;
                random ^= random << 5;
                int channels = i + 1;
                int samples = rings[i].Read(piece.AsSpan(0, (1 + (int)(random % 5_000)) * channels)) * channels;
                for (int sample = 0; sample < samples; sample++)
                {
                    wrong += piece[sample].Equals(++seen[i]) ? 0 : 1;
                }

                isIdle = false;
            }

            if (isIdle)
            {
                _ = Thread.Yield();
            }
        }

        Assert.Equal(0, wrong);
        Assert.Equal([frames, (frames + 123) * 2], seen);
    }

    // On another thread, whose id it returns, so a thread that doesn't wake for its end fails the row and doesn't hang the run.
    private static int DisposeSoon(StreamRig rig)
    {
        Thread disposer = new(rig.Worker.Dispose) { IsBackground = true };
        disposer.Start();
        Assert.True(disposer.Join(_limit), "Dispose didn't return.");
        return disposer.ManagedThreadId;
    }

    // A source "a" whose reads don't return before the gate is open.
    private static ScriptedSource Held(List<string> calls, ManualResetEventSlim entered, ManualResetEventSlim gate, CancellationToken token) =>
        new("a", calls, 100_000)
        {
            OnRead = (before, given) =>
            {
                entered.Set();
                _ = gate.Wait(_limit, token);
                return given;
            },
        };
}
