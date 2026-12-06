using System;
using System.Runtime.CompilerServices;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// The resource uses of every registered bind group, by the group's backend id, for the frame planner
/// (docs/design/graphics.md section 10, the usage table's bind group row).
/// </summary>
/// <remarks>
/// <para>
/// Each buffer and texture entry of a group is one <see cref="ResourceUse"/>: the buffer's backend id, or the view's
/// texture and the view's range; the state its binding type gives; and the binding's <c>Visibility</c> as its stages.
/// Samplers have no use.
/// </para>
/// <para>Not thread-safe: the device's owner thread only. Lookups allocate nothing, except the exception.</para>
/// </remarks>
internal sealed class BindGroupUses
{
    private readonly IdTable<Entry> _groups = new();

    /// <summary>The number of registered groups, for tests.</summary>
    internal int Count => _groups.Count;

    /// <summary>Registers a persistent group.</summary>
    /// <param name="group">The group's backend id.</param>
    /// <param name="uses">Its uses, in entry order. Kept, not copied.</param>
    /// <exception cref="OutOfMemoryException">The table couldn't grow.</exception>
    internal void AddPersistent(ulong group, ResourceUse[] uses) => _groups.GetOrAdd(group, out _) = new Entry(uses);

    /// <summary>Returns a registered group's uses.</summary>
    /// <param name="group">The group's backend id.</param>
    /// <returns>The uses, valid until the group is removed.</returns>
    /// <exception cref="InvalidOperationException">The group isn't registered (a front-end bug).</exception>
    internal ReadOnlySpan<ResourceUse> Get(ulong group)
    {
        ref Entry entry = ref _groups.Find(group);
        if (Unsafe.IsNullRef(ref entry))
        {
            throw new InvalidOperationException($"The frame planner has no bind group with backend id {group}.");
        }

        return entry.Uses;
    }

    /// <summary>Drops a group's entry; nothing happens for an id that has none.</summary>
    /// <param name="group">The group's backend id.</param>
    internal void Remove(ulong group) => _ = _groups.Remove(group);

    /// <summary>Drops every entry, for a device recovery.</summary>
    internal void Clear() => _groups.Clear();

    /// <summary>A group's uses.</summary>
    private readonly record struct Entry(ResourceUse[] Uses);
}
