using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>
/// Passes calls through to another allocator, and throws <see cref="InsufficientMemoryException"/> for the allocation
/// after <see cref="FailAfter"/> more successes. <see cref="BeforeNext"/> runs code in the middle of a call that allocates.
/// Every block starts out dirty: each of its words reads as the completion word of a finished voice of generation 1.
/// </summary>
internal sealed unsafe class FailingAllocator(INativeAllocator inner) : INativeAllocator
{
    /// <summary>The successful allocations left before one fails; negative (the default) for none.</summary>
    public int FailAfter { get; set; } = -1;

    /// <summary>Runs once, at the start of the next allocation; null (the default) for nothing.</summary>
    public Action? BeforeNext { get; set; }

    /// <summary>The allocations that succeeded.</summary>
    public int Allocations { get; private set; }

    /// <summary>The calls of <see cref="Free"/>.</summary>
    public int Frees { get; private set; }

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        Action? before = BeforeNext;
        BeforeNext = null;
        before?.Invoke();
        if (FailAfter == 0)
        {
            FailAfter = -1;
            throw new InsufficientMemoryException("Injected allocation failure.");
        }

        if (FailAfter > 0)
        {
            FailAfter--;
        }

        Allocations++;
        void* memory = inner.Allocate(byteCount, alignment, callerFile, callerLine);
        new Span<ulong>(memory, (int)(byteCount / sizeof(ulong))).Fill((1ul << 32) | (ulong)AudioVoiceState.Finished);
        return memory;
    }

    public void Free(void* memory)
    {
        Frees++;
        inner.Free(memory);
    }
}
