using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// The resource uses of every registered bind group, by the group's backend id, derived from the group's description
/// (docs/design/graphics.md section 10, the usage table's bind group row), for the frame planner.
/// </summary>
/// <remarks>
/// <para>
/// Each buffer and texture entry of a group becomes one <see cref="ResourceUse"/>: the buffer's backend id, or the
/// view's texture and the view's range; the state its layout entry's <see cref="BindingType"/> gives
/// (<see cref="BindingType.UniformBuffer"/> to <see cref="ResourceState.UniformRead"/>,
/// <see cref="BindingType.StorageBuffer"/> and <see cref="BindingType.StorageTexture"/> to
/// <see cref="ResourceState.StorageReadWrite"/>, <see cref="BindingType.ReadOnlyStorageBuffer"/> to
/// <see cref="ResourceState.StorageRead"/>, <see cref="BindingType.SampledTexture"/> to
/// <see cref="ResourceState.SampledRead"/>); and the layout entry's <c>Visibility</c> as its stages. Samplers have no
/// use. A transient allocation's buffer resolves to its staging block, like any other buffer.
/// </para>
/// <para>
/// <b>Memory.</b> A persistent group's uses are an array <see cref="Derive"/> makes. A frame group's go into a list kept
/// across frames and emptied, with the frame groups' entries, by <see cref="ReleaseFrame"/>; <see cref="Reserve"/> makes
/// the room first, so <see cref="AddPersistent"/> and <see cref="AddFrame"/> can't fail after it. Once the table and the
/// list have grown to the most a frame has needed, frame groups allocate nothing.
/// </para>
/// <para>Not thread-safe: the device's owner thread only.</para>
/// </remarks>
internal sealed class BindGroupUses
{
    private readonly IdTable<Entry> _groups = new();
    private ResourceUse[] _frameUses = new ResourceUse[16];
    private int _frameUseCount;
    private ulong[] _frameGroups = new ulong[16];
    private int _frameGroupCount;

    /// <summary>The number of registered groups, for tests.</summary>
    internal int Count => _groups.Count;

    /// <summary>Derives a persistent group's uses into a new array.</summary>
    /// <param name="description">The group's validated description, whose layout and resources are live.</param>
    /// <param name="handles">The device's handle tables.</param>
    /// <param name="views">The registered views.</param>
    /// <returns>The uses, in entry order.</returns>
    internal static ResourceUse[] Derive(in BindGroupDescription description, HandleTables handles, UsageDerivation views)
    {
        var uses = new ResourceUse[description.Entries.Length];
        int count = Write(description, handles, views, uses);
        return count == uses.Length ? uses : uses.AsSpan(0, count).ToArray();
    }

    /// <summary>
    /// Makes room for one more group and, for a frame group, its place in the frame list and its uses, so
    /// <see cref="AddPersistent"/> or <see cref="AddFrame"/> can't fail after the backend created the group.
    /// </summary>
    /// <param name="frame">Whether the group is a frame group; a frame group with no entries still takes a place.</param>
    /// <param name="entryCount">The group's entry count; used only for a frame group.</param>
    /// <exception cref="OutOfMemoryException">A list couldn't grow; nothing changed.</exception>
    internal void Reserve(bool frame, int entryCount)
    {
        _groups.EnsureRoom(1);
        if (frame)
        {
            Grow(ref _frameUses, _frameUseCount + entryCount);
            Grow(ref _frameGroups, _frameGroupCount + 1);
        }
    }

    /// <summary>Registers a persistent group, in the room <see cref="Reserve"/> made.</summary>
    /// <param name="group">The group's backend id.</param>
    /// <param name="uses">What <see cref="Derive"/> returned for it. Kept, not copied.</param>
    internal void AddPersistent(ulong group, ResourceUse[] uses) => _groups.GetOrAdd(group, out _) = new Entry(uses, 0, uses.Length);

    /// <summary>Registers a frame group of the open frame, in the room <see cref="Reserve"/> made.</summary>
    /// <param name="group">The group's backend id.</param>
    /// <param name="description">The group's validated description, whose layout and resources are live.</param>
    /// <param name="handles">The device's handle tables.</param>
    /// <param name="views">The registered views.</param>
    internal void AddFrame(ulong group, in BindGroupDescription description, HandleTables handles, UsageDerivation views)
    {
        int count = Write(description, handles, views, _frameUses.AsSpan(_frameUseCount));
        _groups.GetOrAdd(group, out _) = new Entry(null, _frameUseCount, count);
        _frameUseCount += count;
        _frameGroups[_frameGroupCount++] = group;
    }

    /// <summary>Returns a registered group's uses.</summary>
    /// <param name="group">The group's backend id.</param>
    /// <returns>The uses, valid until the group is removed or, for a frame group, its frame is released.</returns>
    /// <exception cref="InvalidOperationException">The group isn't registered (a front-end bug).</exception>
    internal ReadOnlySpan<ResourceUse> Get(ulong group)
    {
        ref Entry entry = ref _groups.Find(group);
        if (Unsafe.IsNullRef(ref entry))
        {
            throw new InvalidOperationException($"The frame planner has no bind group with backend id {group}.");
        }

        return (entry.Uses ?? _frameUses).AsSpan(entry.First, entry.Count);
    }

    /// <summary>Drops a persistent group's entry; nothing happens for an id that has none.</summary>
    /// <param name="group">The group's backend id.</param>
    internal void Remove(ulong group) => _ = _groups.Remove(group);

    /// <summary>Drops every frame group's entry and empties the frame list, once their frame is submitted.</summary>
    internal void ReleaseFrame()
    {
        for (int i = 0; i < _frameGroupCount; i++)
        {
            _ = _groups.Remove(_frameGroups[i]);
        }

        (_frameGroupCount, _frameUseCount) = (0, 0);
    }

    /// <summary>Drops every entry, for a device recovery.</summary>
    internal void Clear()
    {
        _groups.Clear();
        (_frameGroupCount, _frameUseCount) = (0, 0);
    }

    // Writes the uses of a description's buffer and texture entries; returns how many.
    private static int Write(in BindGroupDescription description, HandleTables handles, UsageDerivation views, Span<ResourceUse> uses)
    {
        ReadOnlySpan<BindGroupLayoutEntry> layout = handles.GetLayoutEntries(description.Layout.Value);
        int count = 0;
        foreach (BindGroupEntry entry in description.Entries)
        {
            BindGroupLayoutEntry binding = Find(layout, entry.Binding);
            if (entry.Kind == BindGroupEntryKind.Buffer)
            {
                ulong buffer = handles.GetId(BackendObjectKind.Buffer, entry.Buffer.Buffer.Value, nameof(description));
                uses[count++] = ResourceUse.Buffer(buffer, StateOf(binding.Type), binding.Visibility);
            }
            else if (entry.Kind == BindGroupEntryKind.Texture)
            {
                views.GetView(handles.GetId(BackendObjectKind.TextureView, entry.View.Value, nameof(description)), out ulong texture, out SubresourceRange range);
                uses[count++] = ResourceUse.Texture(texture, StateOf(binding.Type), range, binding.Visibility);
            }
        }

        return count;
    }

    private static BindGroupLayoutEntry Find(ReadOnlySpan<BindGroupLayoutEntry> layout, int binding)
    {
        foreach (BindGroupLayoutEntry entry in layout)
        {
            if (entry.Binding == binding)
            {
                return entry;
            }
        }

        // The bind group validator matched every entry to a binding before the group could be created.
        throw new InvalidOperationException($"The bind group's layout has no binding {binding}.");
    }

    private static ResourceState StateOf(BindingType type) => type switch
    {
        BindingType.UniformBuffer => ResourceState.UniformRead,
        BindingType.ReadOnlyStorageBuffer => ResourceState.StorageRead,
        BindingType.SampledTexture => ResourceState.SampledRead,
        _ => ResourceState.StorageReadWrite,
    };

    private static void Grow<T>(ref T[] array, int needed)
    {
        if (needed > array.Length)
        {
            Array.Resize(ref array, Math.Max(needed, array.Length * 2));
        }
    }

    /// <summary>A group's uses: its own array for a persistent group, else a range of the frame list.</summary>
    private readonly record struct Entry(ResourceUse[]? Uses, int First, int Count);
}
