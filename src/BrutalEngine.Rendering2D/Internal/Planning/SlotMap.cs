namespace BrutalEngine.Rendering2D.Internal.Planning;

/// <summary>
/// The memory of one open-addressing table from 64-bit handle values to their slots in the current frame. Only
/// <see cref="SlotTable"/> reads and writes it.
/// </summary>
/// <remarks>
/// Plain data over one unmanaged block: <see cref="Capacity"/> values, then as many slots. A copy refers to the same
/// block, so the owner passes it by reference. <c>default</c> holds no memory.
/// </remarks>
internal unsafe struct SlotMap
{
    /// <summary>The start of the block: the handle value of each used entry, undefined for an empty one.</summary>
    public ulong* Values;

    /// <summary>The number of entries, a power of two; at most half of them are used.</summary>
    public int Capacity;

    /// <summary>The number of used entries, which is also the next slot to give out.</summary>
    public int Count;

    /// <summary>
    /// Per entry 0 when it is empty, otherwise its slot plus 1. A handle value of 0 is a real key, so the values can't
    /// mark empty entries.
    /// </summary>
    // Sound: the block holds Capacity values followed by Capacity slots, so the address is inside it. It's aligned for a
    // uint, because it follows ulongs. A default map gives null.
    public readonly uint* Slots => (uint*)(Values + Capacity);
}
