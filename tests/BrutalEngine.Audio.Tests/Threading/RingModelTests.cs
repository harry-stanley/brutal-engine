using System;
using System.Collections.Generic;
using BrutalEngine.Audio.Threading;
using BrutalEngine.Core.Memory;
using CsCheck;
using Xunit;

namespace BrutalEngine.Audio.Tests.Threading;

/// <summary>
/// Random sequences of writes, publishes and reads on one thread, against a model of two queues: the staged entries
/// and the published ones. After every step the ring's results, <c>Count</c> and <c>FreeSlots</c> match the model.
/// </summary>
public sealed class RingModelTests
{
    private const int Cases = 2_000;
    private static readonly int[] _capacities = [2, 4, 8, 16];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RandomOperations_MatchQueueModel(bool native)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(RingModelTests));
        int refusedWrites = 0;
        int wrappedCases = 0;

        Gen.Select(Gen.Int[0, _capacities.Length - 1], Gen.Int[0, 99].Array[1, 300]).Sample(
            (pick, steps) =>
            {
                int capacity = _capacities[pick];
                using IRing ring = native ? new Native(capacity, allocator) : new Managed(capacity);
                (int refused, bool wrapped) = Run(ring, capacity, steps);
                refusedWrites += refused;
                wrappedCases += wrapped ? 1 : 0;
            },
            iter: Cases,
            threads: 1);

        allocator.ThrowIfLeaks();
        Assert.True(refusedWrites > 100, $"only {refusedWrites} writes found the ring full");
        Assert.True(wrappedCases > 100, $"only {wrappedCases} cases wrapped the indices");
    }

    private static (int Refused, bool Wrapped) Run(IRing ring, int capacity, int[] steps)
    {
        Queue<long> staged = new();
        Queue<long> published = new();
        long next = 1;
        long read = 0;
        int refused = 0;
        foreach (int step in steps)
        {
            if (step < 45)
            {
                bool fits = staged.Count + published.Count < capacity;
                Assert.Equal(fits, ring.TryWrite(next));
                if (fits)
                {
                    staged.Enqueue(next++);
                }
                else
                {
                    refused++;
                }
            }
            else if (step < 60)
            {
                ring.Publish();
                while (staged.TryDequeue(out long entry))
                {
                    published.Enqueue(entry);
                }
            }
            else
            {
                bool any = published.TryDequeue(out long expected);
                Assert.Equal(any, ring.TryRead(out long entry));
                Assert.Equal(expected, entry);
                read += any ? 1 : 0;
            }

            Assert.Equal(published.Count, ring.Count);
            Assert.Equal(capacity - staged.Count - published.Count, ring.FreeSlots);
        }

        return (refused, read > capacity);
    }

    private interface IRing : IDisposable
    {
        public int Count { get; }

        public int FreeSlots { get; }

        public bool TryWrite(long entry);

        public void Publish();

        public bool TryRead(out long entry);
    }

    private sealed class Native(int capacity, INativeAllocator allocator) : IRing
    {
        private readonly NativeRing<long> _ring = new(capacity, allocator);

        public int Count => _ring.Count;

        public int FreeSlots => _ring.FreeSlots;

        public bool TryWrite(long entry) => _ring.TryWrite(entry);

        public void Publish() => _ring.Publish();

        public bool TryRead(out long entry) => _ring.TryRead(out entry);

        public void Dispose() => _ring.Dispose();
    }

    private sealed class Managed(int capacity) : IRing
    {
        private readonly ManagedRing<long> _ring = new(capacity);

        public int Count => _ring.Count;

        public int FreeSlots => _ring.FreeSlots;

        public bool TryWrite(long entry) => _ring.TryWrite(entry);

        public void Publish() => _ring.Publish();

        public bool TryRead(out long entry) => _ring.TryRead(out entry);

        public void Dispose()
        {
        }
    }
}
