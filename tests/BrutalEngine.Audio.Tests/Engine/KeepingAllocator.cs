using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Audio.Tests.Engine;

/// <summary>
/// Keeps every freed block until it is disposed itself. With <paramref name="reuse"/> it hands a freed block out again as
/// it was left, as a heap may. Without, it overwrites the block with NaN bytes and never hands it out again, so a read of
/// freed memory shows, and can't crash the test. One thread only.
/// </summary>
internal sealed unsafe class KeepingAllocator(bool reuse) : INativeAllocator, IDisposable
{
    private readonly HeapAllocator _heap = new();
    private readonly Dictionary<nint, nuint> _live = [];
    private readonly Dictionary<nint, nuint> _freed = [];

    /// <summary>The blocks that aren't freed yet.</summary>
    public int Live => _live.Count;

    /// <summary>The managed ids of the threads that freed a block.</summary>
    public HashSet<int> FreeingThreads { get; } = [];

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        nint block = reuse ? _freed.FirstOrDefault(freed => freed.Value == byteCount).Key : 0;
        if (block == 0)
        {
            block = (nint)_heap.Allocate(byteCount, alignment, callerFile, callerLine);
        }

        _ = _freed.Remove(block);
        _live.Add(block, byteCount);
        return (void*)block;
    }

    public void Free(void* memory)
    {
        if (memory == null)
        {
            return;
        }

        _ = FreeingThreads.Add(Environment.CurrentManagedThreadId);
        Assert.True(_live.Remove((nint)memory, out nuint byteCount), "The block was freed twice, or isn't from this allocator.");
        if (!reuse)
        {
            new Span<byte>(memory, (int)byteCount).Fill(0xFF);
        }

        _freed.Add((nint)memory, byteCount);
    }

    public void Dispose()
    {
        foreach (nint block in _freed.Keys)
        {
            _heap.Free((void*)block);
        }
    }
}
