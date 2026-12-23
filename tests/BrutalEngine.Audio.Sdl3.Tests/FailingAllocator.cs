using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>A heap allocator that throws <see cref="Failure"/> instead, while there is one.</summary>
internal sealed unsafe class FailingAllocator : INativeAllocator
{
    private readonly HeapAllocator _heap = new();

    public Exception? Failure { get; set; }

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
        Failure is null ? _heap.Allocate(byteCount, alignment, callerFile, callerLine) : throw Failure;

    public void Free(void* memory) => _heap.Free(memory);
}
