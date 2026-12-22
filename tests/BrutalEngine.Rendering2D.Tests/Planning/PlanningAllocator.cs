using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Rendering2D.Tests.Planning;

/// <summary>
/// A tracking allocator for the planner's tests. It fills every new block with 0xCD bytes, so memory used before it's
/// written shows, and can fail one chosen allocation.
/// </summary>
internal sealed unsafe class PlanningAllocator : INativeAllocator
{
    private readonly TrackingAllocator _inner = new(new HeapAllocator(), "Planner");

    /// <summary>The allocations that still succeed before one fails; negative (the default) for no failure.</summary>
    public int FailAfter { get; set; } = -1;

    /// <summary>What the failing allocation throws: by default the out-of-memory failure the interface documents.</summary>
    public Exception Failure { get; set; } = new InsufficientMemoryException("Injected by the test.");

    /// <summary>The size of the last request, a failed one included.</summary>
    public ulong LastByteCount { get; private set; }

    public int LiveAllocations => _inner.LiveAllocationCount;

    public long TotalAllocations => _inner.TotalAllocationCount;

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        LastByteCount = byteCount;
        if (FailAfter-- == 0)
        {
            throw Failure;
        }

        void* memory = _inner.Allocate(byteCount, alignment, callerFile, callerLine);

        // Sound: memory is a new block of byteCount bytes.
        new Span<byte>(memory, checked((int)byteCount)).Fill(0xCD);
        return memory;
    }

    public void Free(void* memory) => _inner.Free(memory);

    public void ThrowIfLeaks() => _inner.ThrowIfLeaks();
}
