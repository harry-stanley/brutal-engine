using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// A device's bind group checks and tracking (docs/design/graphics.md sections 1 and 8): a description against its layout
/// and the live resources it names, the resources a persistent group references, and the open frame's frame groups and
/// the textures they bind, for the encoding rule that a pass can't sample its own attachments (section 9).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Validate"/> needs the description to have passed the pipeline validator (lifetime defined, no null resource,
/// no binding and array element twice), so an entry count equal to the layout's slot count means every slot is filled
/// once. Its exceptions name the entry and the group's debug name, with <c>description</c> as the parameter.
/// </para>
/// <para>
/// Not thread-safe: the device calls it on its owner thread only. <see cref="Validate"/>, <see cref="ReserveFrameGroup"/>
/// once the lists have room, <see cref="AddFrameGroup"/>, <see cref="ReleaseFrameGroups"/>, <see cref="FindTexture"/> and
/// <see cref="ThrowIfReferencesDestroyed"/> allocate nothing, except an exception they throw; <see cref="CopyReferences"/>
/// allocates the copy.
/// </para>
/// </remarks>
internal sealed class BindGroupTracking
{
    private const string Description = "description";

    private Handle[] _frameGroups = new Handle[16];
    private int _frameGroupCount;
    private Handle[] _frameTextures = new Handle[16];
    private int _frameTextureCount;

    /// <summary>
    /// Makes room for one more frame group and the textures it binds, so <see cref="AddFrameGroup"/> can't fail after the
    /// backend created it.
    /// </summary>
    /// <param name="description">The group's validated description.</param>
    /// <exception cref="OutOfMemoryException">A list couldn't grow; the lists keep their entries.</exception>
    /// <remarks>Allocates only when a list is full: past the most frame groups or textures an earlier frame had.</remarks>
    public void ReserveFrameGroup(in BindGroupDescription description)
    {
        if (_frameGroupCount == _frameGroups.Length)
        {
            Array.Resize(ref _frameGroups, _frameGroups.Length * 2);
        }

        int needed = _frameTextureCount + TextureCount(description.Entries);
        if (needed > _frameTextures.Length)
        {
            Array.Resize(ref _frameTextures, Math.Max(needed, _frameTextures.Length * 2));
        }
    }

    /// <summary>
    /// Records a frame group of the open frame, with its layout and the textures its views belong to, in the room
    /// <see cref="ReserveFrameGroup"/> made.
    /// </summary>
    /// <param name="group">The group's live handle.</param>
    /// <param name="description">The description it was created from, whose views are live.</param>
    /// <param name="handles">The device's handle tables, which record the group's layout and texture range.</param>
    public void AddFrameGroup(Handle group, in BindGroupDescription description, HandleTables handles)
    {
        int first = _frameTextureCount;
        foreach (BindGroupEntry entry in description.Entries)
        {
            if (entry.Kind == BindGroupEntryKind.Texture)
            {
                _frameTextures[_frameTextureCount++] = handles.GetLink(BackendObjectKind.TextureView, entry.View.Value);
            }
        }

        _frameGroups[_frameGroupCount++] = group;
        handles.SetGroup(group, new HandleTables.GroupEntry(description.Layout.Value, first, _frameTextureCount - first));
    }

    /// <summary>Finds the first of some textures that a live, usable bind group binds a view of.</summary>
    /// <param name="handles">The device's handle tables.</param>
    /// <param name="group">A live bind group whose references are all live (a persistent group's checked by
    /// <see cref="ThrowIfReferencesDestroyed"/>).</param>
    /// <param name="textures">The textures to look for.</param>
    /// <returns>The first texture of <paramref name="textures"/>, in the group's entry order, that the group binds; the null handle for none.</returns>
    public Handle FindTexture(HandleTables handles, Handle group, ReadOnlySpan<Handle> textures)
    {
        HandleTables.GroupEntry entry = handles.GetGroup(group);
        foreach (Handle texture in _frameTextures.AsSpan(entry.FirstTexture, entry.TextureCount))
        {
            if (textures.Contains(texture))
            {
                return texture;
            }
        }

        foreach (Reference reference in handles.GetGroupReferences(group))
        {
            Handle texture = reference.Kind == BackendObjectKind.TextureView ? handles.GetLink(BackendObjectKind.TextureView, reference.Resource) : default;
            if (!texture.IsNull && textures.Contains(texture))
            {
                return texture;
            }
        }

        return default;
    }

    /// <summary>Makes every frame group of the closing frame stale; their backend groups are their slot pool's to release.</summary>
    /// <param name="handles">The device's handle tables, which issued the groups.</param>
    public void ReleaseFrameGroups(HandleTables handles)
    {
        for (int i = 0; i < _frameGroupCount; i++)
        {
            _ = handles.Remove(BackendObjectKind.BindGroup, _frameGroups[i], nameof(handles));
        }

        Array.Clear(_frameGroups, 0, _frameGroupCount);
        _frameGroupCount = 0;
        _frameTextureCount = 0;
    }

    /// <summary>Checks a bind group description against its live layout, the live resources and the device's limits.</summary>
    /// <param name="description">The description, already through the pipeline validator; its layout live.</param>
    /// <param name="handles">The device's handle tables.</param>
    /// <param name="limits">The device's limits.</param>
    /// <exception cref="ArgumentException">
    /// An entry's binding isn't in the layout or holds another resource type; a resource lacks the usage its binding needs;
    /// a buffer offset isn't a multiple of the binding's offset alignment; a persistent group holds a transient allocation;
    /// or a binding slot isn't filled. A null resource handle is caught by the validator first.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// An entry's array element is beyond its binding's count, or a buffer range is negative or not inside its buffer.
    /// </exception>
    /// <exception cref="StaleHandleException">An entry's resource isn't a live object of this device.</exception>
    public static void Validate(in BindGroupDescription description, HandleTables handles, in GraphicsLimits limits)
    {
        ReadOnlySpan<BindGroupLayoutEntry> layout = handles.GetLayoutEntries(description.Layout.Value);
        ReadOnlySpan<BindGroupEntry> entries = description.Entries;
        for (int i = 0; i < entries.Length; i++)
        {
            BindGroupEntry entry = entries[i];
            BindGroupLayoutEntry binding = FindBinding(layout, entry.Binding, description, i);
            if (entry.ArrayElement >= binding.Count)
            {
                throw new ArgumentOutOfRangeException(Description, Message(description, i, $"element {entry.ArrayElement} is beyond binding {entry.Binding}'s count of {binding.Count}"));
            }

            BindGroupEntryKind expected = binding.Type switch
            {
                BindingType.SampledTexture or BindingType.StorageTexture => BindGroupEntryKind.Texture,
                BindingType.Sampler => BindGroupEntryKind.Sampler,
                _ => BindGroupEntryKind.Buffer,
            };
            if (entry.Kind != expected)
            {
                throw new ArgumentException(Message(description, i, $"is a {entry.Kind} entry, but binding {entry.Binding} is a {binding.Type}"), Description);
            }

            switch (entry.Kind)
            {
                case BindGroupEntryKind.Buffer:
                    ValidateBuffer(description, i, entry.Buffer, binding.Type, handles, limits);
                    break;
                case BindGroupEntryKind.Texture:
                    ValidateView(description, i, entry.View, binding.Type, handles);
                    break;
                default:
                    handles.ThrowIfNotLive(BackendObjectKind.Sampler, entry.Sampler.Value, Description);
                    break;
            }
        }

        long slots = 0;
        foreach (BindGroupLayoutEntry binding in layout)
        {
            slots += binding.Count;
        }

        if (entries.Length != slots)
        {
            ThrowUnfilled(description, layout);
        }
    }

    /// <summary>Copies the resources a persistent group's entries reference, for <see cref="ThrowIfReferencesDestroyed"/>.</summary>
    /// <param name="description">The validated description.</param>
    /// <param name="handles">The device's handle tables, to keep each resource's debug name.</param>
    /// <returns>One reference per entry, in entry order. Allocates the array.</returns>
    public static Reference[] CopyReferences(in BindGroupDescription description, HandleTables handles)
    {
        ReadOnlySpan<BindGroupEntry> entries = description.Entries;
        var references = new Reference[entries.Length];
        for (int i = 0; i < entries.Length; i++)
        {
            BindGroupEntry entry = entries[i];
            (BackendObjectKind kind, Handle resource) = entry.Kind switch
            {
                BindGroupEntryKind.Buffer => (BackendObjectKind.Buffer, entry.Buffer.Buffer.Value),
                BindGroupEntryKind.Texture => (BackendObjectKind.TextureView, entry.View.Value),
                _ => (BackendObjectKind.Sampler, entry.Sampler.Value),
            };
            references[i] = new Reference(kind, resource, entry.Binding, entry.ArrayElement, handles.GetDebugName(kind, resource));
        }

        return references;
    }

    /// <summary>Throws when a live bind group references a resource destroyed since the group was created.</summary>
    /// <param name="handles">The device's handle tables.</param>
    /// <param name="group">A live bind group.</param>
    /// <param name="groupName">The group's debug name, for the message.</param>
    /// <exception cref="StaleHandleException">
    /// A referenced buffer, texture view or sampler is no longer live; the message names the group, the binding, the
    /// resource's kind, handle and debug name.
    /// </exception>
    public static void ThrowIfReferencesDestroyed(HandleTables handles, Handle group, string? groupName)
    {
        foreach (Reference reference in handles.GetGroupReferences(group))
        {
            if (!handles.IsLive(reference.Kind, reference.Resource))
            {
                throw new StaleHandleException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"BindGroup '{groupName}': binding {reference.Binding} element {reference.ArrayElement} references {reference.Kind} {reference.Resource} '{reference.DebugName}', which was destroyed after the group was created."));
            }
        }
    }

    private static int TextureCount(ReadOnlySpan<BindGroupEntry> entries)
    {
        int count = 0;
        foreach (BindGroupEntry entry in entries)
        {
            count += entry.Kind == BindGroupEntryKind.Texture ? 1 : 0;
        }

        return count;
    }

    private static BindGroupLayoutEntry FindBinding(ReadOnlySpan<BindGroupLayoutEntry> layout, int binding, in BindGroupDescription description, int index)
    {
        foreach (BindGroupLayoutEntry entry in layout)
        {
            if (entry.Binding == binding)
            {
                return entry;
            }
        }

        throw new ArgumentException(Message(description, index, $"names binding {binding}, which the layout doesn't have"), Description);
    }

    private static void ValidateBuffer(in BindGroupDescription description, int index, in BufferBinding range, BindingType type, HandleTables handles, in GraphicsLimits limits)
    {
        Handle buffer = range.Buffer.Value;
        handles.ThrowIfNotLive(BackendObjectKind.Buffer, buffer, Description);
        if (handles.IsAlias(buffer) && description.Lifetime != BindGroupLifetime.Frame)
        {
            throw new ArgumentException(Message(description, index, "is a transient allocation, which only a Frame group of its frame may hold"), Description);
        }

        ref readonly BufferDescription target = ref handles.GetBuffer(buffer);
        (BufferUsage usage, long alignment, string limit) = type == BindingType.UniformBuffer
            ? (BufferUsage.Uniform, limits.MinUniformBufferOffsetAlignment, nameof(GraphicsLimits.MinUniformBufferOffsetAlignment))
            : (BufferUsage.Storage, limits.MinStorageBufferOffsetAlignment, nameof(GraphicsLimits.MinStorageBufferOffsetAlignment));
        if ((target.Usage & usage) == 0)
        {
            throw new ArgumentException(Message(description, index, $"binds a buffer without {usage} usage (it has {target.Usage}) to a {type} binding"), Description);
        }

        // Offset and size are non-negative after the first check, and the offset is below the size after the second, so
        // the sum can't overflow.
        if (range.Offset < 0 || range.Size < 0 || range.Offset >= target.Size || range.Size > target.Size - range.Offset)
        {
            throw new ArgumentOutOfRangeException(Description, Message(description, index, $"range at offset {range.Offset}, size {range.Size} isn't inside its {target.Size}-byte buffer"));
        }

        if (range.Offset % alignment != 0)
        {
            throw new ArgumentException(Message(description, index, $"offset {range.Offset} isn't a multiple of the device's {limit} ({alignment})"), Description);
        }
    }

    private static void ValidateView(in BindGroupDescription description, int index, TextureViewHandle view, BindingType type, HandleTables handles)
    {
        handles.ThrowIfNotLive(BackendObjectKind.TextureView, view.Value, Description);
        TextureUsage usage = type == BindingType.SampledTexture ? TextureUsage.Sampled : TextureUsage.Storage;
        TextureUsage has = handles.GetTexture(handles.GetLink(BackendObjectKind.TextureView, view.Value)).Usage;
        if ((has & usage) == 0)
        {
            throw new ArgumentException(Message(description, index, $"binds a view of a texture without {usage} usage (it has {has}) to a {type} binding"), Description);
        }
    }

    // Every entry named a distinct slot of the layout, so some slot has no entry: name the first.
    [DoesNotReturn]
    private static void ThrowUnfilled(in BindGroupDescription description, ReadOnlySpan<BindGroupLayoutEntry> layout)
    {
        foreach (BindGroupLayoutEntry binding in layout)
        {
            for (int element = 0; element < binding.Count; element++)
            {
                if (!Fills(description.Entries, binding.Binding, element))
                {
                    throw new ArgumentException(Message(description, -1, $"leave binding {binding.Binding} element {element} ({binding.Type}) empty; every slot of the layout needs one entry"), Description);
                }
            }
        }

        throw new ArgumentException(Message(description, -1, "don't fill the layout's slots"), Description);
    }

    private static bool Fills(ReadOnlySpan<BindGroupEntry> entries, int binding, int element)
    {
        foreach (BindGroupEntry entry in entries)
        {
            if (entry.Binding == binding && entry.ArrayElement == element)
            {
                return true;
            }
        }

        return false;
    }

    private static string Message(in BindGroupDescription description, int index, string problem)
    {
        string entry = index < 0 ? "Entries" : string.Create(CultureInfo.InvariantCulture, $"Entries[{index}]");
        string name = description.DebugName is null ? "no debug name" : $"debug name '{description.DebugName}'";
        return $"{nameof(BindGroupDescription)}.{entry} {problem} ({name}).";
    }

    /// <summary>A resource a persistent bind group references, at a binding and array element.</summary>
    /// <param name="Kind">The resource's kind: a buffer, texture view or sampler.</param>
    /// <param name="Resource">The resource's handle when the group was created.</param>
    /// <param name="Binding">The entry's binding number.</param>
    /// <param name="ArrayElement">The entry's array element.</param>
    /// <param name="DebugName">The resource's debug name when the group was created, for the message once it is gone.</param>
    internal readonly record struct Reference(BackendObjectKind Kind, Handle Resource, int Binding, int ArrayElement, string? DebugName);
}
