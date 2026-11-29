using System;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Frames;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Frames;

// docs/design/graphics-vulkan.md section 5: submits with more semaphores than the stack holds use a scratch block from
// the request's allocator that only grows. Sizes are in VkSemaphoreSubmitInfo entries of 48 bytes: sType 4, padding 4,
// pNext 8, semaphore 8, value 8, stageMask 8, deviceIndex 4, padding 4
// (Brutal.Vulkan/Generated/Structs/VkSemaphoreSubmitInfo.gen.cs:26-62).
public sealed unsafe class SubmitScratchTests
{
    private const int EntryBytes = 48;

    [Fact]
    public void Entry_Size_Is48Bytes() => Assert.Equal(EntryBytes, Unsafe.SizeOf<VkSemaphoreSubmitInfo>());

    [Fact]
    public void Reserve_FirstGrowth_TakesSixteenEntries()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(Reserve_FirstGrowth_TakesSixteenEntries));
        using (SubmitScratch scratch = new(allocator))
        {
            Assert.Equal(0, scratch.Capacity);
            Assert.Equal(0, allocator.TotalAllocationCount);

            VkSemaphoreSubmitInfo* block = scratch.Reserve(1);

            Assert.True(block != null);
            Assert.Equal(16, scratch.Capacity);
            NativeAllocationInfo live = Assert.Single(allocator.GetLiveAllocations());
            Assert.Equal((nuint)(16 * EntryBytes), live.ByteCount);
            Assert.Equal((nuint)8, live.Alignment);
            Assert.Equal((nint)block, live.Address);
        }

        allocator.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(9)]
    [InlineData(16)] // exactly the capacity still fits
    public void Reserve_WithinCapacity_ReusesTheBlock(int count)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(Reserve_WithinCapacity_ReusesTheBlock));
        using (SubmitScratch scratch = new(allocator))
        {
            VkSemaphoreSubmitInfo* first = scratch.Reserve(9);
            Assert.True(scratch.Reserve(count) == first);
            Assert.True(scratch.Reserve(1) == first);
            Assert.Equal(16, scratch.Capacity);
            Assert.Equal(1, allocator.TotalAllocationCount);
        }

        allocator.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(17, 32)]
    [InlineData(32, 32)]
    [InlineData(33, 64)]
    [InlineData(100, 128)]
    public void Reserve_Beyond_DoublesUntilItFits(int count, int expected)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(Reserve_Beyond_DoublesUntilItFits));
        using (SubmitScratch scratch = new(allocator))
        {
            _ = scratch.Reserve(16);

            VkSemaphoreSubmitInfo* grown = scratch.Reserve(count);

            Assert.Equal(expected, scratch.Capacity);
            Assert.Equal(2, allocator.TotalAllocationCount);
            NativeAllocationInfo live = Assert.Single(allocator.GetLiveAllocations());
            Assert.Equal((nuint)(expected * EntryBytes), live.ByteCount);
            Assert.Equal((nint)grown, live.Address);
        }

        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Reserve_AllocatorThrows_KeepsTheOldBlock()
    {
        FailingAllocator allocator = new();
        using SubmitScratch scratch = new(allocator.Tracking);
        VkSemaphoreSubmitInfo* block = scratch.Reserve(16);
        allocator.Fail = true;

        _ = Assert.Throws<OutOfMemoryException>(() => scratch.Reserve(17));

        Assert.Equal(16, scratch.Capacity);
        Assert.Equal(1, allocator.Tracking.LiveAllocationCount);
        Assert.True(scratch.Reserve(16) == block);
        allocator.Fail = false;
        scratch.Dispose();
        allocator.Tracking.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void Reserve_NotPositive_Throws(int count)
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(Reserve_NotPositive_Throws));
        using SubmitScratch scratch = new(allocator);
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => scratch.Reserve(count));
        Assert.Equal("count", error.ParamName);
        Assert.Equal(0, allocator.TotalAllocationCount);
    }

    [Fact]
    public void Dispose_FreesTheBlockOnce()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), nameof(Dispose_FreesTheBlockOnce));
        SubmitScratch scratch = new(allocator);
        _ = scratch.Reserve(20);

        scratch.Dispose();
        scratch.Dispose();

        allocator.ThrowIfLeaks();
        Assert.Equal(0, scratch.Capacity);
        _ = Assert.Throws<ObjectDisposedException>(() => scratch.Reserve(1));
        Assert.Equal(1, allocator.TotalAllocationCount);

        // One that never grew frees nothing (Free(null) is ignored).
        new SubmitScratch(allocator).Dispose();
        Assert.Equal(1, allocator.TotalAllocationCount);
    }

    // Fails on demand the way INativeAllocator documents for exhausted memory: a request the heap can't satisfy makes the
    // runtime throw OutOfMemoryException. Counts through a tracker.
    private sealed class FailingAllocator : INativeAllocator
    {
        private readonly HeapAllocator _heap = new();

        public FailingAllocator() => Tracking = new TrackingAllocator(this, nameof(FailingAllocator));

        public TrackingAllocator Tracking { get; }

        public bool Fail { get; set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            _heap.Allocate(Fail ? nuint.MaxValue / 2 : byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory) => _heap.Free(memory);
    }
}
