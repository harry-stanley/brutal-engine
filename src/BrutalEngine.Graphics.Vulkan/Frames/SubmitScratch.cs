using System;
using Brutal.VulkanApi;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Graphics.Vulkan.Frames;

/// <summary>
/// The frame slots' scratch block for submits with more semaphores than fit on the stack
/// (docs/design/graphics-vulkan.md section 5): an array of <c>VkSemaphoreSubmitInfo</c> from the device request's
/// allocator that only grows.
/// </summary>
/// <remarks>
/// The first growth takes <see cref="InitialCapacity"/> entries and each later one doubles the capacity until the request
/// fits. A growth allocates the new block before freeing the old one, so a throwing allocator leaves both as they were.
/// Owned by one <c>FrameSlots</c>; not thread-safe. Allocates no managed memory itself: <see cref="Reserve"/> calls the
/// allocator only when it grows.
/// </remarks>
/// <param name="allocator">Where the block comes from; it outlives this object.</param>
internal sealed unsafe class SubmitScratch(INativeAllocator allocator) : IDisposable
{
    /// <summary>The capacity of the first block, in entries: the stack's 8 waits and 8 signals.</summary>
    internal const int InitialCapacity = 16;

    private VkSemaphoreSubmitInfo* _block;
    private bool _disposed;

    /// <summary>Gets the block's capacity in entries; 0 before the first growth and after <see cref="Dispose"/>.</summary>
    public int Capacity { get; private set; }

    /// <summary>Returns the block, grown first when it holds fewer than <paramref name="count"/> entries.</summary>
    /// <param name="count">The entries the caller fills; positive.</param>
    /// <returns>
    /// The block, valid until the next growth or <see cref="Dispose"/>. Its contents are undefined: the caller writes
    /// every entry it passes on.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The block was disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 1.</exception>
    /// <exception cref="OutOfMemoryException">The allocator failed; the old block and its capacity are kept.</exception>
    public VkSemaphoreSubmitInfo* Reserve(int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        if (count <= Capacity)
        {
            return _block;
        }

        int capacity = Math.Max(Capacity, InitialCapacity);
        while (capacity < count)
        {
            capacity = checked(capacity * 2);
        }

        // The new block first, so a throwing allocator leaves the old one in place.
        var block = (VkSemaphoreSubmitInfo*)allocator.Allocate((nuint)capacity * (nuint)sizeof(VkSemaphoreSubmitInfo), (nuint)sizeof(nint));
        allocator.Free(_block);
        _block = block;
        Capacity = capacity;
        return block;
    }

    /// <summary>Frees the block once; later calls do nothing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        allocator.Free(_block);
        _block = null;
        Capacity = 0;
    }
}
