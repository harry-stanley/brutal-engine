using System;
using System.Diagnostics;
using System.Numerics;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// Gives textures and materials their dense 16-bit slots for one frame, in first-seen order (docs/design/rendering2d.md,
/// section 3, "Sprites and sort keys").
/// </summary>
/// <remarks>
/// <para>
/// The first 65,535 distinct values of a frame get slots 0 to 65,534. Every later one shares <see cref="SharedSlot"/> and
/// isn't stored, so a table never holds more than 65,535 values and never grows past <see cref="MaxCapacity"/> entries.
/// </para>
/// <para>
/// Not thread-safe: a table belongs to one <see cref="SpritePlanScratch"/>. No member allocates managed memory, except
/// the exception when one throws.
/// </para>
/// </remarks>
internal static unsafe class SlotTable
{
    /// <summary>The slot shared by every value after the first 65,535 of a frame.</summary>
    internal const int SharedSlot = 65_535;

    /// <summary>The entries of a new table.</summary>
    internal const int InitialCapacity = 256;

    /// <summary>The most entries a table grows to: 65,535 values fill it to just under half.</summary>
    internal const int MaxCapacity = 131_072;

    // 2^64 divided by the golden ratio, odd: the product's top bits spread values that differ in few bits, as handles do.
    private const ulong HashMultiplier = 0x9E37_79B9_7F4A_7C15;

    /// <summary>Allocates an empty table.</summary>
    /// <param name="allocator">Source of the table's block; <see cref="Free"/> takes the same one.</param>
    /// <param name="capacity">The number of entries: a power of two, at least 2.</param>
    /// <returns>The table.</returns>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the block.</exception>
    internal static SlotMap Create(INativeAllocator allocator, int capacity = InitialCapacity)
    {
        Debug.Assert(capacity >= 2 && BitOperations.IsPow2(capacity), "The probing needs a power of two.");
        SlotMap map = default;
        map.Values = (ulong*)allocator.Allocate((nuint)capacity * (sizeof(ulong) + sizeof(uint)), SpritePlanScratch.BlockAlignment);
        map.Capacity = capacity;
        Clear(ref map);
        return map;
    }

    /// <summary>Forgets every value, whatever the table's size: the next new value gets slot 0. Keeps the capacity.</summary>
    /// <param name="map">The table.</param>
    internal static void Clear(ref SlotMap map)
    {
        // Sound: the live block holds Capacity ulongs followed by the Capacity uints that Slots points to.
        new Span<uint>(map.Slots, map.Capacity).Clear();
        map.Count = 0;
    }

    /// <summary>Frees the table's block and resets <paramref name="map"/> to <c>default</c>. Does nothing to a default one.</summary>
    /// <param name="map">The table.</param>
    /// <param name="allocator">The allocator the table came from.</param>
    internal static void Free(ref SlotMap map, INativeAllocator allocator)
    {
        allocator.Free(map.Values);
        map = default;
    }

    /// <summary>Returns the slot of a value, giving a new value the next one.</summary>
    /// <param name="map">The table. It doubles when a new value would fill more than half of it; slots already given don't change.</param>
    /// <param name="allocator">The allocator the table came from.</param>
    /// <param name="value">The handle's value; 0 is a value like any other.</param>
    /// <returns>0 to 65,534, or <see cref="SharedSlot"/> for a value first seen after 65,535 others.</returns>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the larger block. The table is unchanged.</exception>
    internal static ushort Assign(ref SlotMap map, INativeAllocator allocator, ulong value)
    {
        int at = Find(map, value);
        if (map.Slots[at] != 0)
        {
            return (ushort)(map.Slots[at] - 1);
        }

        if (map.Count == SharedSlot)
        {
            return SharedSlot;
        }

        if (map.Count >= map.Capacity / 2)
        {
            Grow(ref map, allocator);
            at = Find(map, value);
        }

        // Sound: Find returns an index below Capacity.
        map.Values[at] = value;
        map.Count++;
        map.Slots[at] = (uint)map.Count;
        return (ushort)(map.Count - 1);
    }

    // Can't overflow: a table grows only while it holds fewer than 65,535 values and is half full, so from at most
    // 65,536 entries to at most MaxCapacity.
    private static void Grow(ref SlotMap map, INativeAllocator allocator)
    {
        // The new block first, so a throwing allocator leaves the table as it was.
        SlotMap larger = Create(allocator, map.Capacity * 2);

        // Sound: i is below map's Capacity and Find returns an index below larger's. Both blocks are live, and separate.
        for (int i = 0; i < map.Capacity; i++)
        {
            if (map.Slots[i] != 0)
            {
                int at = Find(larger, map.Values[i]);
                larger.Values[at] = map.Values[i];
                larger.Slots[at] = map.Slots[i];
            }
        }

        larger.Count = map.Count;
        Free(ref map, allocator);
        map = larger;
    }

    // The index of the entry that holds value, or of the empty entry where it belongs (linear probing).
    private static int Find(in SlotMap map, ulong value)
    {
        int at = (int)(unchecked(value * HashMultiplier) >> (64 - BitOperations.Log2((uint)map.Capacity)));
        for (int probe = 0; probe < map.Capacity; probe++)
        {
            // Sound: at is below Capacity, which is a power of two: the shift keeps its log2 bits, and the mask wraps.
            if (map.Slots[at] == 0 || map.Values[at] == value)
            {
                return at;
            }

            at = (at + 1) & (map.Capacity - 1);
        }

        throw new UnreachableException("A slot table is at most half full.");
    }
}
