using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// Memory for tests of what a map stores. A block comes with a 1 in each 4 bytes, which a store that doesn't clear it takes
/// for tiles and slots, and gets the same again when it is freed. Bytes written behind a block are found then. One call can be
/// made to fail. It allocates no managed memory. Not thread-safe.
/// </summary>
internal sealed unsafe class StoreAllocator : INativeAllocator
{
    // Bytes in front of a block, which hold its size, and behind it, which nobody may write to. Also the largest alignment.
    private const int Guard = 64;
    private const byte GuardByte = 0xA5;

    private Exception? _failure;
    private int _callsToFailure;

    /// <summary>Gets how often memory was asked for, the call that failed included.</summary>
    public int Calls { get; private set; }

    /// <summary>Gets how many of these calls asked for another alignment than 64 bytes.</summary>
    public int OtherAlignments { get; private set; }

    /// <summary>Makes one of the next calls throw.</summary>
    /// <param name="call">Which one: 1 is the next.</param>
    /// <param name="failure">What it throws.</param>
    public void FailAt(int call, Exception failure)
    {
        _callsToFailure = call;
        _failure = failure;
    }

    public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
    {
        Calls++;
        OtherAlignments += alignment == Guard ? 0 : 1;
        if (_failure is not null && --_callsToFailure == 0)
        {
            Exception failure = _failure;
            _failure = null;
            throw failure;
        }

        // Sound: the block has a guard on each side of the bytes that were asked for, and room for the size in the first.
        byte* block = (byte*)NativeMemory.AlignedAlloc(byteCount + (2 * Guard), Guard);
        *(nuint*)block = byteCount;
        Dirty(block);
        new Span<byte>(block + Guard + byteCount, Guard).Fill(GuardByte);
        return block + Guard;
    }

    public void Free(void* memory)
    {
        if (memory == null)
        {
            return;
        }

        // Sound: Allocate gave out the address one guard behind the start of a block that begins with its size.
        byte* block = (byte*)memory - Guard;
        bool intact = !new Span<byte>(block + Guard + *(nuint*)block, Guard).ContainsAnyExcept(GuardByte);
        Dirty(block);
        NativeMemory.AlignedFree(block);
        if (!intact)
        {
            throw new InvalidOperationException("Something was written behind the end of a block.");
        }
    }

    // Sound: a block's own size is at its start.
    private static void Dirty(byte* block) => new Span<uint>(block + Guard, checked((int)(*(nuint*)block / sizeof(uint)))).Fill(1);
}
