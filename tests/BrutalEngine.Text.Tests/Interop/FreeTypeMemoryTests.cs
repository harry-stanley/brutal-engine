using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core.Memory;
using BrutalEngine.Text.Interop;
using Xunit;

namespace BrutalEngine.Text.Tests.Interop;

/// <summary>
/// FreeType's memory callbacks, called the way FreeType calls them, through a memory record's function pointers
/// (docs/design/text.md section 2, "Memory: FreeType through <c>INativeAllocator</c>").
/// </summary>
/// <remarks>
/// Every <c>unsafe</c> body here is sound for the same reason: a callback gets a live record on this stack frame whose
/// <c>User</c> holds a live handle, and a block is only read after the row asserted that it's one
/// <see cref="GuardedAllocator"/> handed out, which stays readable, freed or not, until the allocator is disposed.
/// </remarks>
public sealed unsafe class FreeTypeMemoryTests : IDisposable
{
    private readonly GuardedAllocator _allocator = new();
    private readonly GCHandle _handle;

    public FreeTypeMemoryTests() => _handle = GCHandle.Alloc(_allocator);

    public void Dispose()
    {
        _handle.Free();
        _allocator.Dispose();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public void Alloc_AllocatesTheSizeAlignedTo16(int size)
    {
        FtMemoryRec memory = Record();

        void* block = memory.Alloc(&memory, new CLong(size));

        Assert.Equal([((nuint)size, (nuint)16)], _allocator.Requests);
        Assert.Equal(_allocator.Block(0), (nint)block);
    }

    [Fact]
    public void Free_FreesTheBlock()
    {
        FtMemoryRec memory = Record();
        void* block = _allocator.Allocate(8, 16);

        memory.Free(&memory, block);

        Assert.Equal([(nint)block], _allocator.Freed);
    }

    // Shrink: copying currentSize bytes would write 48 pattern bytes past the new block. Grow: copying newSize bytes
    // would carry the bytes after the old block into the new one.
    [Theory]
    [InlineData(64, 16)]
    [InlineData(16, 64)]
    [InlineData(32, 32)]
    public void Realloc_CopiesMinimum(int currentSize, int newSize)
    {
        FtMemoryRec memory = Record();
        byte* block = Pattern(currentSize);

        byte* resized = (byte*)memory.Realloc(&memory, new CLong(currentSize), new CLong(newSize), block);

        Assert.Equal(2, _allocator.Requests.Count);
        Assert.Equal(((nuint)newSize, (nuint)16), _allocator.Requests[1]);
        Assert.Equal(_allocator.Block(1), (nint)resized);
        int copied = Math.Min(currentSize, newSize);
        AssertPattern(resized, copied);
        Assert.Equal(-1, new ReadOnlySpan<byte>(resized + copied, newSize - copied).IndexOfAnyExcept(GuardedAllocator.Fresh));
        Assert.Equal(-1, new ReadOnlySpan<byte>(resized + newSize, GuardedAllocator.GuardBytes).IndexOfAnyExcept(GuardedAllocator.Guard));
        Assert.Equal([(nint)block], _allocator.Freed);
    }

    // INativeAllocator documents OutOfMemoryException; any other exception must stop at the callback too.
    [Theory]
    [InlineData(typeof(InsufficientMemoryException))]
    [InlineData(typeof(InvalidOperationException))]
    public void AllocatorFails_ReturnsNullOldBlockIntact(Type failure)
    {
        FtMemoryRec memory = Record();
        byte* block = Pattern(32);
        _allocator.AllocateFailure = (Exception)Activator.CreateInstance(failure)!;

        void* allocated = memory.Alloc(&memory, new CLong(8));
        void* grown = memory.Realloc(&memory, new CLong(32), new CLong(64), block);
        void* shrunk = memory.Realloc(&memory, new CLong(32), new CLong(8), block);

        Assert.Equal((0, 0, 0), ((nint)allocated, (nint)grown, (nint)shrunk));
        Assert.Equal(3, _allocator.Failures);
        Assert.Empty(_allocator.Freed);
        AssertPattern(block, 32);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void NonPositiveSize_ReturnsNull(int size)
    {
        FtMemoryRec memory = Record();
        byte* block = Pattern(32);

        void* allocated = memory.Alloc(&memory, new CLong(size));
        void* toSize = memory.Realloc(&memory, new CLong(32), new CLong(size), block);
        void* fromSize = memory.Realloc(&memory, new CLong(size), new CLong(32), block);

        Assert.Equal((0, 0, 0), ((nint)allocated, (nint)toSize, (nint)fromSize));
        _ = Assert.Single(_allocator.Requests);
        Assert.Empty(_allocator.Freed);
        AssertPattern(block, 32);
    }

    [Fact]
    public void AllocatorRefusesAFree_NothingIsThrownAndTheResizedBlockIsReturned()
    {
        FtMemoryRec memory = Record();
        byte* block = Pattern(16);
        _allocator.FreeFailure = new InvalidOperationException("Not a live allocation.");

        memory.Free(&memory, block);
        byte* resized = (byte*)memory.Realloc(&memory, new CLong(16), new CLong(32), block);

        Assert.Equal(2, _allocator.Failures);
        Assert.Equal(_allocator.Block(1), (nint)resized);
        AssertPattern(resized, 16);
    }

    [Fact]
    public void Create_RecordReachesTheAllocator_DestroyFreesIt()
    {
        FtMemoryRec* memory = FreeTypeMemory.Create(_allocator);

        Assert.Equal([((nuint)sizeof(FtMemoryRec), (nuint)16)], _allocator.Requests);
        Assert.Equal(_allocator.Block(0), (nint)memory);
        Assert.Same(_allocator, GCHandle.FromIntPtr(memory->User).Target);
        byte* block = Pattern(16, memory);
        block = (byte*)memory->Realloc(memory, new CLong(16), new CLong(8), block);
        AssertPattern(block, 8);
        memory->Free(memory, block);
        Assert.Equal([_allocator.Block(1), _allocator.Block(2)], _allocator.Freed);

        FreeTypeMemory.Destroy(memory);

        Assert.Equal([_allocator.Block(1), _allocator.Block(2), (nint)memory], _allocator.Freed);
    }

    // A record that isn't released keeps its allocator reachable for the life of the process.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DestroyOrFailedCreate_LetsTheAllocatorGo(bool createFails)
    {
        WeakReference allocator = CreateAndDestroy(createFails);

        for (int i = 0; i < 10 && allocator.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(allocator.IsAlive);
    }

    [Fact]
    public void Callbacks_AllocateNoManagedMemory()
    {
        FtMemoryRec* memory = FreeTypeMemory.Create(new HeapAllocator());
        try
        {
            _ = BytesAllocatedByCallbacks(memory);

            Assert.Equal(0, BytesAllocatedByCallbacks(memory));
        }
        finally
        {
            FreeTypeMemory.Destroy(memory);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateAndDestroy(bool createFails)
    {
        using GuardedAllocator allocator = new();
        if (createFails)
        {
            allocator.AllocateFailure = new InsufficientMemoryException();
            _ = Assert.Throws<InsufficientMemoryException>(() => (nint)FreeTypeMemory.Create(allocator));
        }
        else
        {
            FreeTypeMemory.Destroy(FreeTypeMemory.Create(allocator));
        }

        return new WeakReference(allocator);
    }

    private static long BytesAllocatedByCallbacks(FtMemoryRec* memory)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        void* block = memory->Alloc(memory, new CLong(8));
        block = memory->Realloc(memory, new CLong(8), new CLong(16), block);
        block = memory->Realloc(memory, new CLong(16), new CLong(8), block);
        memory->Free(memory, block);
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private FtMemoryRec Record() => new()
    {
        User = GCHandle.ToIntPtr(_handle),
        Alloc = &FreeTypeMemory.Alloc,
        Free = &FreeTypeMemory.Free,
        Realloc = &FreeTypeMemory.Realloc,
    };

    // A block of size bytes holding 1, 2, 3..., from the allocator itself or through a record's alloc callback.
    private byte* Pattern(int size, FtMemoryRec* memory = null)
    {
        byte* block = (byte*)(memory == null ? _allocator.Allocate((nuint)size, 16) : memory->Alloc(memory, new CLong(size)));
        for (int i = 0; i < size; i++)
        {
            block[i] = (byte)(i + 1);
        }

        return block;
    }

    private static void AssertPattern(byte* block, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Assert.Equal(i + 1, block[i]);
        }
    }

    /// <summary>
    /// Fills every block with <see cref="Fresh"/> and puts guard bytes after it, overwrites a block when it's freed,
    /// and keeps freed blocks until it's disposed: so a copy of the wrong length, a write past a block and a read
    /// after a free are all visible, and none of them touches memory this allocator doesn't own.
    /// </summary>
    private sealed class GuardedAllocator : INativeAllocator, IDisposable
    {
        public const int GuardBytes = 64;
        public const byte Fresh = 0xAA;
        public const byte Guard = 0xEE;
        private const byte Scribble = 0xDD;

        private readonly TrackingAllocator _inner = new(new HeapAllocator(), nameof(GuardedAllocator));
        private readonly List<nint> _blocks = [];

        public List<(nuint ByteCount, nuint Alignment)> Requests { get; } = [];

        public List<nint> Freed { get; } = [];

        public Exception? AllocateFailure { get; set; }

        public Exception? FreeFailure { get; set; }

        public int Failures { get; private set; }

        public nint Block(int index) => _blocks[index];

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            ThrowIfSet(AllocateFailure);
            Requests.Add((byteCount, alignment));
            byte* block = (byte*)_inner.Allocate(byteCount + GuardBytes, alignment, callerFile, callerLine);
            _blocks.Add((nint)block);
            new Span<byte>(block, (int)byteCount).Fill(Fresh);
            new Span<byte>(block + byteCount, GuardBytes).Fill(Guard);
            return block;
        }

        public void Free(void* memory)
        {
            ThrowIfSet(FreeFailure);
            int index = _blocks.IndexOf((nint)memory);
            Assert.True(index >= 0, "Freed a block this allocator never handed out.");
            new Span<byte>(memory, (int)Requests[index].ByteCount).Fill(Scribble);
            Freed.Add((nint)memory);
        }

        public void Dispose()
        {
            foreach (nint block in _blocks)
            {
                _inner.Free((void*)block);
            }

            _inner.ThrowIfLeaks();
        }

        private void ThrowIfSet(Exception? failure)
        {
            if (failure is not null)
            {
                Failures++;
                throw failure;
            }
        }
    }
}
