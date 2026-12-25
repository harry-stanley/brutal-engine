using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// Gives out the handles of a material set's materials and finds the materials by them
/// (docs/design/rendering2d-materials.md, section 1, "<c>MaterialHandle</c>").
/// </summary>
/// <typeparam name="T">What a handle stands for.</typeparam>
/// <remarks>
/// <para>
/// A handle is a slot's index with the generation the slot had then. Index 0 is never given out, because
/// <c>default(MaterialHandle)</c> is the built-in sprite material, which leaves 65,535 slots. A slot's generation starts at 1
/// and grows by one each time the slot is freed. A slot freed at generation 65,535 is retired: it is never used again, so no
/// handle is given out twice.
/// </para>
/// <para>
/// Not thread-safe, and checks no thread: its owner does. There is room for 64 slots at first, the unused index 0 included,
/// and it doubles when it is full. Only that and exceptions allocate.
/// </para>
/// </remarks>
internal sealed class MaterialTable<T>
    where T : class
{
    private const int InitialSlots = 64;

    // One for every index a handle can have.
    private const int MaxSlots = ushort.MaxValue + 1;

    private readonly int _maxMaterials;
    private readonly ushort _firstGeneration;
    private Slot[] _slots = new Slot[InitialSlots];

    // The lowest index that was never used, MaxSlots when all have been.
    private int _unused = 1;

    // The slot freed last, the head of a list through Slot.FreedBefore. 0 for none.
    private ushort _lastFreed;

    /// <summary>Makes an empty table.</summary>
    /// <param name="maxMaterials">The entries it may hold at once, <c>MaterialSet2DOptions.MaxMaterials</c>.</param>
    /// <param name="firstGeneration">The generation a slot starts with. Tests start close to the last one.</param>
    internal MaterialTable(int maxMaterials, ushort firstGeneration = 1)
    {
        Debug.Assert(maxMaterials is >= 1 and < MaxSlots && firstGeneration >= 1, "The checked option, and a generation in use.");
        _maxMaterials = maxMaterials;
        _firstGeneration = firstGeneration;
    }

    /// <summary>The entries the table holds.</summary>
    internal int Count { get; private set; }

    /// <summary>The slots there is room for, the unused index 0 included.</summary>
    internal int SlotCount => _slots.Length;

    /// <summary>Makes sure that the next <see cref="Add"/> has a slot. It then neither fails nor allocates.</summary>
    /// <exception cref="InvalidOperationException">
    /// The table holds as many entries as it may; the message names <c>MaterialSet2DOptions.MaxMaterials</c>. Or every
    /// slot is in use or retired; the message names the table. Nothing has changed.
    /// </exception>
    internal void EnsureRoom()
    {
        if (Count == _maxMaterials)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"MaterialSet2DOptions.MaxMaterials allows {_maxMaterials} materials at once, and that many are live. Dispose one before making another."));
        }

        if (_lastFreed != 0)
        {
            return;
        }

        if (_unused == MaxSlots)
        {
            throw new InvalidOperationException(
                "The material table has no slot left: each of its 65,535 is in use, or retired after 65,535 materials.");
        }

        if (_unused == _slots.Length)
        {
            Array.Resize(ref _slots, _slots.Length * 2);
        }
    }

    /// <summary>Adds an entry. It takes the slot freed last, or one never used when none is free.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>Its handle, which no entry had before.</returns>
    /// <exception cref="InvalidOperationException">As <see cref="EnsureRoom"/>.</exception>
    internal MaterialHandle Add(T entry)
    {
        EnsureRoom();
        ushort index = _lastFreed;
        if (index != 0)
        {
            _lastFreed = _slots[index].FreedBefore;
        }
        else
        {
            index = (ushort)_unused;
            _slots[index].Generation = _firstGeneration;
            _unused++;
        }

        _slots[index].Entry = entry;
        Count++;
        return new MaterialHandle(index, _slots[index].Generation);
    }

    /// <summary>Finds an entry.</summary>
    /// <param name="handle">Its handle.</param>
    /// <param name="entry">The entry, or <see langword="null"/> when this returns <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="false"/> for <c>default</c>, for the handle of a removed entry and for one that was never given out.
    /// </returns>
    internal bool TryGet(MaterialHandle handle, [NotNullWhen(true)] out T? entry)
    {
        entry = null;
        if (handle.Index < _slots.Length)
        {
            ref readonly Slot slot = ref _slots[handle.Index];
            entry = slot.Generation == handle.Generation ? slot.Entry : null;
        }

        return entry is not null;
    }

    /// <summary>Removes an entry and lets go of it. Its handle is stale from then on.</summary>
    /// <param name="handle">Its handle.</param>
    /// <returns>As <see cref="TryGet"/>. Nothing changes when it is <see langword="false"/>.</returns>
    internal bool Remove(MaterialHandle handle)
    {
        if (!TryGet(handle, out _))
        {
            return false;
        }

        ref Slot slot = ref _slots[handle.Index];
        slot.Entry = null;
        Count--;

        // After its last generation the slot stays out of the list of free ones.
        if (slot.Generation != ushort.MaxValue)
        {
            slot.Generation++;
            slot.FreedBefore = _lastFreed;
            _lastFreed = handle.Index;
        }

        return true;
    }

    private struct Slot
    {
        // null when the slot is free, retired or was never used.
        public T? Entry;

        // Of the entry, or of the next one when the slot is free.
        public ushort Generation;

        // While the slot is free: the slot freed before it, or 0.
        public ushort FreedBefore;
    }
}
