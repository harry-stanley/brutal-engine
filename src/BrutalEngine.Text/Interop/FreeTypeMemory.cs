using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Text.Interop;

/// <summary>
/// Routes FreeType's memory through an <see cref="INativeAllocator"/>: the memory record handed to
/// <c>FT_New_Library</c> and its three callbacks (docs/design/text.md section 2, "Memory: FreeType through
/// <c>INativeAllocator</c>").
/// </summary>
/// <remarks>
/// <para>
/// The record's <see cref="FtMemoryRec.User"/> holds a <see cref="GCHandle"/> to the allocator, which each callback
/// reads. The callbacks need nothing else from the record, and no static state.
/// </para>
/// <para>
/// Nothing is thrown into FreeType's native frames. An allocation the allocator refuses, with any exception, returns
/// null, which FreeType reports as <c>Out_Of_Memory</c>. A free it refuses is dropped: FreeType's callback has no way
/// to report it, so an owner that needs to know observes its own allocator. <see cref="Destroy"/> treats the record's
/// own free the same way.
/// </para>
/// <para>
/// Thread safety: FreeType calls the callbacks on the thread that called FreeType, so they run on the thread that owns
/// the library. They allocate no managed memory of their own.
/// </para>
/// </remarks>
internal static unsafe class FreeTypeMemory
{
    /// <summary>The alignment of every block FreeType gets, in bytes: what <c>malloc</c> gives it on both OSes.</summary>
    internal const int Alignment = 16;

    /// <summary>Allocates a memory record whose callbacks use <paramref name="allocator"/>.</summary>
    /// <param name="allocator">Where the record and every block FreeType asks for come from. Kept alive by the record.</param>
    /// <returns>The record. Free it with <see cref="Destroy"/>, after <c>FT_Done_Library</c> has returned.</returns>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the record; nothing is left allocated.</exception>
    /// <remarks>Allocates the record from <paramref name="allocator"/> and one <see cref="GCHandle"/>.</remarks>
    internal static FtMemoryRec* Create(INativeAllocator allocator)
    {
        // The handle comes first, so a refused record leaves only the handle to release.
        var handle = GCHandle.Alloc(allocator);
        FtMemoryRec* memory;
        try
        {
            memory = (FtMemoryRec*)allocator.Allocate((nuint)sizeof(FtMemoryRec), Alignment);
        }
        catch
        {
            handle.Free();
            throw;
        }

        // Sound: the block is new and holds sizeof(FtMemoryRec) bytes; static [UnmanagedCallersOnly] methods have fixed
        // native entry points for the process's lifetime.
        *memory = new FtMemoryRec { User = GCHandle.ToIntPtr(handle), Alloc = &Alloc, Free = &Free, Realloc = &Realloc };
        return memory;
    }

    /// <summary>Frees a record <see cref="Create"/> returned, and its hold on the allocator.</summary>
    /// <param name="memory">The record. No library may still use it: <c>FT_Done_Library</c> has returned.</param>
    /// <remarks>
    /// Doesn't throw when the allocator refuses to free the record: the block stays allocated, and the hold on the
    /// allocator still ends.
    /// </remarks>
    internal static void Destroy(FtMemoryRec* memory)
    {
        // Sound: the record is live and nothing calls back through it any more. The handle is read before the record is
        // freed, and released after TryFree has used it.
        var handle = GCHandle.FromIntPtr(memory->User);
        TryFree(memory, memory);
        handle.Free();
    }

    /// <summary><c>FT_Alloc_Func</c> (<c>freetype/ftsystem.h:87-88</c>).</summary>
    /// <param name="memory">The record FreeType was given.</param>
    /// <param name="size">The bytes to allocate.</param>
    /// <returns>
    /// The block, aligned to <see cref="Alignment"/>; null when <paramref name="size"/> isn't positive (the allocator
    /// isn't called) or the allocator throws.
    /// </returns>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void* Alloc(FtMemoryRec* memory, CLong size) => TryAllocate(memory, size.Value);

    /// <summary><c>FT_Free_Func</c> (<c>freetype/ftsystem.h:108-109</c>).</summary>
    /// <param name="memory">The record FreeType was given.</param>
    /// <param name="block">The block to free, from <see cref="Alloc"/> or <see cref="Realloc"/>.</param>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void Free(FtMemoryRec* memory, void* block) => TryFree(memory, block);

    /// <summary><c>FT_Realloc_Func</c> (<c>freetype/ftsystem.h:141-144</c>): moves a block to a new size.</summary>
    /// <param name="memory">The record FreeType was given.</param>
    /// <param name="currentSize">The bytes <paramref name="block"/> holds.</param>
    /// <param name="newSize">The bytes the new block holds; FreeType shrinks blocks as well as growing them.</param>
    /// <param name="block">The block to resize, from <see cref="Alloc"/> or <see cref="Realloc"/>.</param>
    /// <returns>
    /// A new block holding the first <c>min(currentSize, newSize)</c> bytes of the old one, which is freed after the
    /// copy; null when either size isn't positive (the allocator isn't called) or the allocator throws, and then
    /// <paramref name="block"/> is still valid and unchanged.
    /// </returns>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    internal static void* Realloc(FtMemoryRec* memory, CLong currentSize, CLong newSize, void* block)
    {
        void* resized = currentSize.Value > 0 ? TryAllocate(memory, newSize.Value) : null;
        if (resized == null)
        {
            return null;
        }

        // Sound: FreeType says block holds currentSize bytes and resized was just allocated with newSize, so both hold
        // the smaller number, and two live blocks don't overlap. The old block is freed only once it has been copied.
        NativeMemory.Copy(block, resized, (nuint)Math.Min(currentSize.Value, newSize.Value));
        TryFree(memory, block);
        return resized;
    }

    // Sound, for every callback: FreeType passes back the record it was given, which outlives its library, and so does
    // the handle in it (Destroy).
    private static INativeAllocator AllocatorOf(FtMemoryRec* memory) =>
        (INativeAllocator)GCHandle.FromIntPtr(memory->User).Target!;

    private static void* TryAllocate(FtMemoryRec* memory, nint size)
    {
        if (size <= 0)
        {
            return null;
        }

        // Catches everything, as TryFree does: an exception must not unwind into FreeType's frames.
        try
        {
            return AllocatorOf(memory).Allocate((nuint)size, Alignment);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void TryFree(FtMemoryRec* memory, void* block)
    {
        try
        {
            AllocatorOf(memory).Free(block);
        }
        catch (Exception)
        {
            // Neither FreeType's callback nor Destroy reports it (see the remarks).
        }
    }
}
