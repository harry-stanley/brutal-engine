using System;
using System.Collections.Concurrent;
using System.Threading;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Threading;

/// <summary>
/// A producer and a consumer thread, released together by a barrier, pass a numbered sequence through each ring kind.
/// The consumer checks every entry's sequence and words as it reads it, so a lost, repeated, reordered or torn entry
/// fails the run. Exceptions are caught on each thread and asserted empty; joins are bounded, and a run that doesn't
/// finish in time is stopped and fails.
/// </summary>
public sealed class RingStressTests
{
    private const long Total = 1_000_000;

    // Small rings, so the indices wrap thousands of times and the producer often finds the ring full.
    private const int Capacity = 64;

    private static readonly TimeSpan _joinTimeout = TimeSpan.FromSeconds(60);

    [Fact]
    public void CommandSizedRing_TwoThreads_DeliversInOrder()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(RingStressTests));
        using (NativeRing<CommandPayload> ring = new(Capacity, allocator))
        {
            RunTwoThreads(
                stopped =>
                {
                    for (long i = 0; i < Total; i++)
                    {
                        if (!Produce(ring, CommandPayload.For(i), i, stopped))
                        {
                            return;
                        }
                    }

                    ring.Publish();
                },
                stopped =>
                {
                    SpinWait spin = default;
                    for (long expected = 0; expected < Total && !stopped();)
                    {
                        if (ring.TryRead(out CommandPayload entry))
                        {
                            Check(entry.Matches(expected), expected, entry.Sequence);
                            expected++;
                            spin.Reset();
                        }
                        else
                        {
                            spin.SpinOnce(sleep1Threshold: -1);
                        }
                    }
                });

            Assert.False(ring.TryRead(out _));
        }

        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void EventSizedRing_TwoThreads_DeliversInOrder()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(RingStressTests));
        using (NativeRing<EventPayload> ring = new(Capacity, allocator))
        {
            RunTwoThreads(
                stopped =>
                {
                    for (long i = 0; i < Total; i++)
                    {
                        if (!Produce(ring, EventPayload.For(i), i, stopped))
                        {
                            return;
                        }
                    }

                    ring.Publish();
                },
                stopped =>
                {
                    SpinWait spin = default;
                    for (long expected = 0; expected < Total && !stopped();)
                    {
                        if (ring.TryRead(out EventPayload entry))
                        {
                            Check(entry.Matches(expected), expected, entry.Sequence);
                            expected++;
                            spin.Reset();
                        }
                        else
                        {
                            spin.SpinOnce(sleep1Threshold: -1);
                        }
                    }
                });

            Assert.False(ring.TryRead(out _));
        }

        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void ManagedRing_TwoThreads_DeliversInOrder()
    {
        ManagedRing<ManagedPayload> ring = new(Capacity);
        object[] details = [new(), new(), new(), new(), new(), new(), new()];
        RunTwoThreads(
            stopped =>
            {
                SpinWait spin = default;
                for (long i = 0; i < Total; i++)
                {
                    ManagedPayload entry = new(i, details[i % details.Length]);
                    while (!ring.TryWrite(entry))
                    {
                        ring.Publish();
                        if (stopped())
                        {
                            return;
                        }

                        spin.SpinOnce(sleep1Threshold: -1);
                    }

                    spin.Reset();
                    if (i % 13 == 0)
                    {
                        ring.Publish();
                    }
                }

                ring.Publish();
            },
            stopped =>
            {
                SpinWait spin = default;
                for (long expected = 0; expected < Total && !stopped();)
                {
                    if (ring.TryRead(out ManagedPayload entry))
                    {
                        Check(entry.Sequence == expected && entry.Detail == details[expected % details.Length], expected, entry.Sequence);
                        expected++;
                        spin.Reset();
                    }
                    else
                    {
                        spin.SpinOnce(sleep1Threshold: -1);
                    }
                }
            });

        Assert.False(ring.TryRead(out _));
    }

    /// <summary>
    /// The event rings' pattern: the producer drops an entry the full ring refuses and counts it. The consumer reads
    /// until the producer has finished and the ring is empty; the drop count it reads never goes down, and what it read
    /// plus the final drop count is every entry.
    /// </summary>
    [Fact]
    public void DropCounter_TwoThreads_ConsumerSeesEveryDrop()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(RingStressTests));
        long received = 0;
        long dropped = 0;
        using (NativeRing<EventPayload> ring = new(4, allocator))
        {
            int producerDone = 0;
            RunTwoThreads(
                _ =>
                {
                    for (long i = 0; i < Total; i++)
                    {
                        if (ring.TryWrite(EventPayload.For(i)))
                        {
                            ring.Publish();
                        }
                        else
                        {
                            ring.RecordDrop();
                        }
                    }

                    Volatile.Write(ref producerDone, 1);
                },
                stopped =>
                {
                    long last = -1;
                    long seenDrops = 0;
                    while (!stopped())
                    {
                        // The flag first: once it is set, every entry and drop is published.
                        bool done = Volatile.Read(ref producerDone) != 0;
                        long drops = ring.DroppedCount;
                        Check(drops >= seenDrops, seenDrops, drops);
                        seenDrops = drops;
                        while (ring.TryRead(out EventPayload entry))
                        {
                            Check(entry.Sequence > last && entry.Matches(entry.Sequence), last + 1, entry.Sequence);
                            last = entry.Sequence;
                            received++;
                        }

                        if (done)
                        {
                            dropped = ring.DroppedCount;
                            return;
                        }
                    }
                });
        }

        allocator.ThrowIfLeaks();
        Assert.Equal(Total, received + dropped);
    }

    /// <summary>
    /// Writes one entry, publishing and retrying while the ring is full, and publishes every 13th entry; returns false
    /// when the run was stopped first.
    /// </summary>
    private static bool Produce<T>(NativeRing<T> ring, in T entry, long sequence, Func<bool> stopped)
        where T : unmanaged
    {
        SpinWait spin = default;
        while (!ring.TryWrite(entry))
        {
            ring.Publish();
            if (stopped())
            {
                return false;
            }

            spin.SpinOnce(sleep1Threshold: -1);
        }

        if (sequence % 13 == 0)
        {
            ring.Publish();
        }

        return true;
    }

    private static void Check(bool ok, long expected, long actual)
    {
        if (!ok)
        {
            throw new InvalidOperationException($"Expected entry {expected}, read {actual}.");
        }
    }

    /// <summary>
    /// Runs <paramref name="producer"/> and <paramref name="consumer"/> on two threads released by one barrier. Each gets
    /// a function that turns true once the run is stopped: after the other thread failed, or after the join timed out.
    /// </summary>
    private static void RunTwoThreads(Action<Func<bool>> producer, Action<Func<bool>> consumer)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using Barrier start = new(2);
        ConcurrentQueue<Exception> failures = new();
        int stop = 0;
        bool Stopped() => Volatile.Read(ref stop) != 0;

        Thread Start(Action<Func<bool>> body)
        {
            Thread thread = new(() =>
            {
                try
                {
                    start.SignalAndWait(token);
                    body(Stopped);
                }
                catch (Exception e)
                {
                    failures.Enqueue(e);
                    Volatile.Write(ref stop, 1);
                }
            })
            { IsBackground = true };
            thread.Start();
            return thread;
        }

        Thread producerThread = Start(producer);
        Thread consumerThread = Start(consumer);
        bool producerJoined = producerThread.Join(_joinTimeout);
        bool consumerJoined = consumerThread.Join(_joinTimeout);
        if (!producerJoined || !consumerJoined)
        {
            Volatile.Write(ref stop, 1);
            Assert.True(producerThread.Join(_joinTimeout), "the producer didn't stop");
            Assert.True(consumerThread.Join(_joinTimeout), "the consumer didn't stop");
        }

        Assert.Empty(failures);
        Assert.True(producerJoined, "the producer didn't finish in time");
        Assert.True(consumerJoined, "the consumer didn't finish in time");
    }
}
