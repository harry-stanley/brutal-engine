using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// Derives the resource uses of a recorded frame's passes and copies (docs/design/graphics.md section 10, the usage
/// table), from the backend ids the command stream holds and the views and bind groups the device registered.
/// </summary>
/// <remarks>
/// <para>
/// <b>The table.</b> A color attachment is <see cref="ResourceState.ColorTarget"/> and the depth attachment
/// <see cref="ResourceState.DepthReadWrite"/> (whatever their load op), over the attachment view's mip and layer range. A
/// bound group contributes every buffer and texture use registered for it (<see cref="BindGroupUses"/>), at the
/// entry's <c>Visibility</c> stages limited to the stages the pass runs (vertex and fragment for a render pass, compute
/// for a compute pass); an entry no stage of the pass sees contributes nothing. A vertex buffer is
/// <see cref="ResourceState.VertexBuffer"/>, the index buffer <see cref="ResourceState.IndexBuffer"/>. A copy's source is
/// <see cref="ResourceState.CopySource"/> and its destination <see cref="ResourceState.CopyDestination"/>, a texture side
/// over the one mip level and layer it copies. No recorded command reads indirect arguments yet, so
/// <see cref="ResourceState.IndirectBuffer"/> is never derived. Every other record contributes nothing.
/// </para>
/// <para>
/// <b>Lookups.</b> Views are registered with <see cref="AddView"/> and bind groups through <see cref="Groups"/>; a stream
/// naming a view or group that isn't registered is a front-end bug and throws <see cref="InvalidOperationException"/>.
/// The device drops an entry when the object is destroyed and empties everything on recovery (<see cref="Clear"/>).
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread only. <see cref="ForPass"/> allocates nothing once its use list has grown
/// to the most uses a pass has had, except the exception; registering a view allocates only when the view table grows.
/// </para>
/// </remarks>
internal sealed class UsageDerivation
{
    private const ShaderStages RenderStages = ShaderStages.Vertex | ShaderStages.Fragment;

    private readonly IdTable<ViewEntry> _views = new();

    /// <summary>The use lists of the registered bind groups.</summary>
    internal BindGroupUses Groups { get; } = new();

    /// <summary>Makes room for one more view, so the next <see cref="AddView"/> can't fail.</summary>
    /// <exception cref="OutOfMemoryException">The view table couldn't grow; it keeps its entries.</exception>
    internal void ReserveView() => _views.EnsureRoom(1);

    /// <summary>Registers a texture view: the texture it belongs to and the range it covers.</summary>
    /// <param name="view">The view's backend id: non-zero.</param>
    /// <param name="texture">Its texture's backend id: non-zero.</param>
    /// <param name="range">The mip levels and array layers the view covers, inside the texture.</param>
    /// <exception cref="OutOfMemoryException">The view table couldn't grow (no room was reserved).</exception>
    internal void AddView(ulong view, ulong texture, SubresourceRange range) => _views.GetOrAdd(view, out _) = new ViewEntry(texture, range);

    /// <summary>Drops a view's entry; nothing happens for an id that has none.</summary>
    /// <param name="view">The view's backend id.</param>
    internal void RemoveView(ulong view) => _ = _views.Remove(view);

    /// <summary>Looks up a registered view.</summary>
    /// <param name="view">The view's backend id.</param>
    /// <param name="texture">Its texture's backend id.</param>
    /// <param name="range">The range the view covers.</param>
    /// <exception cref="InvalidOperationException">The view isn't registered (a front-end bug).</exception>
    internal void GetView(ulong view, out ulong texture, out SubresourceRange range)
    {
        ref ViewEntry entry = ref _views.Find(view);
        if (Unsafe.IsNullRef(ref entry))
        {
            throw new InvalidOperationException($"The frame planner has no texture view with backend id {view}.");
        }

        (texture, range) = (entry.Texture, entry.Range);
    }

    /// <summary>Drops every view and bind group entry, for a device recovery.</summary>
    internal void Clear()
    {
        _views.Clear();
        Groups.Clear();
    }

    /// <summary>
    /// Derives the uses of the unit of work that starts at a record: a render or compute pass through its end record, or
    /// a single record outside a pass (a copy has uses; a debug-group record has none).
    /// </summary>
    /// <param name="stream">A well-formed command stream, as the front end writes it.</param>
    /// <param name="offset">The byte offset of the unit's first record: less than the stream's length.</param>
    /// <param name="uses">Receives the unit's uses, appended in record order; not cleared first.</param>
    /// <returns>The byte offset just past the unit's last record.</returns>
    /// <exception cref="InvalidOperationException">A view or bind group the stream names isn't registered.</exception>
    internal int ForPass(ReadOnlySpan<byte> stream, int offset, UseList uses)
    {
        var reader = new CommandReader(stream[offset..]);
        _ = reader.MoveNext();
        int end = offset + RecordSize(stream, offset);
        switch (reader.Kind)
        {
            case CommandKind.BeginRenderPass:
                Attachments(reader.Payload<BeginRenderPassCommand>().ColorCount, reader.Trailing<AttachmentCommand>(), uses);
                return Pass(stream, end, RenderStages, uses);
            case CommandKind.BeginComputePass:
                return Pass(stream, end, ShaderStages.Compute, uses);
            default:
                Record(ref reader, ShaderStages.None, uses);
                return end;
        }
    }

    /// <summary>The padded size of the record at an offset, from its header.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="offset">The record's offset.</param>
    /// <returns>The bytes from the record's start to the next record's.</returns>
    internal static int RecordSize(ReadOnlySpan<byte> stream, int offset) =>
        (int)CommandRecordHeader.AlignUp(MemoryMarshal.Read<CommandRecordHeader>(stream[offset..]).Size);

    // The records after a pass's begin record, through its end record.
    private int Pass(ReadOnlySpan<byte> stream, int offset, ShaderStages stages, UseList uses)
    {
        var reader = new CommandReader(stream[offset..]);
        while (reader.MoveNext())
        {
            offset += RecordSize(stream, offset);
            if (reader.Kind is CommandKind.EndRenderPass or CommandKind.EndComputePass)
            {
                break;
            }

            Record(ref reader, stages, uses);
        }

        return offset;
    }

    private void Attachments(int colorCount, ReadOnlySpan<AttachmentCommand> attachments, UseList uses)
    {
        for (int i = 0; i < attachments.Length; i++)
        {
            GetView(attachments[i].View, out ulong texture, out SubresourceRange range);
            uses.Add(ResourceUse.Texture(texture, i < colorCount ? ResourceState.ColorTarget : ResourceState.DepthReadWrite, range));
        }
    }

    private void Record(ref CommandReader reader, ShaderStages passStages, UseList uses)
    {
        switch (reader.Kind)
        {
            case CommandKind.SetBindGroup:
                foreach (ResourceUse use in Groups.Get(reader.Payload<SetBindGroupCommand>().BindGroup))
                {
                    ShaderStages stages = use.Stages & passStages;
                    if (stages != ShaderStages.None)
                    {
                        uses.Add(use with { Stages = stages });
                    }
                }

                break;
            case CommandKind.SetVertexBuffer:
                uses.Add(ResourceUse.Buffer(reader.Payload<SetVertexBufferCommand>().Buffer, ResourceState.VertexBuffer));
                break;
            case CommandKind.SetIndexBuffer:
                uses.Add(ResourceUse.Buffer(reader.Payload<SetIndexBufferCommand>().Buffer, ResourceState.IndexBuffer));
                break;
            case CommandKind.CopyBufferToBuffer:
                ref readonly CopyBufferToBufferCommand buffers = ref reader.Payload<CopyBufferToBufferCommand>();
                uses.Add(ResourceUse.Buffer(buffers.Source, ResourceState.CopySource));
                uses.Add(ResourceUse.Buffer(buffers.Destination, ResourceState.CopyDestination));
                break;
            case CommandKind.CopyBufferToTexture or CommandKind.CopyTextureToBuffer:
                ref readonly CopyBufferTextureCommand copy = ref reader.Payload<CopyBufferTextureCommand>();
                bool toTexture = reader.Kind == CommandKind.CopyBufferToTexture;
                uses.Add(ResourceUse.Buffer(copy.Buffer, toTexture ? ResourceState.CopySource : ResourceState.CopyDestination));
                uses.Add(ResourceUse.Texture(copy.Texture, toTexture ? ResourceState.CopyDestination : ResourceState.CopySource, SubresourceRange.Single(copy.MipLevel, copy.ArrayLayer)));
                break;
            case CommandKind.CopyTextureToTexture:
                ref readonly CopyTextureToTextureCommand textures = ref reader.Payload<CopyTextureToTextureCommand>();
                uses.Add(ResourceUse.Texture(textures.Source, ResourceState.CopySource, SubresourceRange.Single(textures.SourceMipLevel, textures.SourceArrayLayer)));
                uses.Add(ResourceUse.Texture(textures.Destination, ResourceState.CopyDestination, SubresourceRange.Single(textures.DestinationMipLevel, textures.DestinationArrayLayer)));
                break;
        }
    }

    /// <summary>A registered view: its texture and the range it covers.</summary>
    private readonly record struct ViewEntry(ulong Texture, SubresourceRange Range);
}

/// <summary>A range of a texture's mip levels and array layers; all zero for a buffer.</summary>
/// <param name="BaseMipLevel">The first mip level.</param>
/// <param name="MipLevelCount">The number of mip levels: at least 1 for a texture.</param>
/// <param name="BaseArrayLayer">The first array layer.</param>
/// <param name="ArrayLayerCount">The number of array layers: at least 1 for a texture.</param>
internal readonly record struct SubresourceRange(int BaseMipLevel, int MipLevelCount, int BaseArrayLayer, int ArrayLayerCount)
{
    /// <summary>One mip level of one layer.</summary>
    /// <param name="mipLevel">The mip level.</param>
    /// <param name="arrayLayer">The layer.</param>
    /// <returns>The range.</returns>
    internal static SubresourceRange Single(int mipLevel, int arrayLayer) => new(mipLevel, 1, arrayLayer, 1);
}

/// <summary>
/// One use of a buffer or a texture range by a pass or a copy: the state it needs the resource in, and for a shader state
/// the stages that use it (<see cref="ShaderStages.None"/> otherwise).
/// </summary>
/// <param name="Resource">The buffer's or texture's backend id.</param>
/// <param name="IsTexture">Whether <paramref name="Resource"/> is a texture id.</param>
/// <param name="State">The state the use needs.</param>
/// <param name="Stages">The shader stages, for a shader state.</param>
/// <param name="Range">The texture range used; all zero for a buffer.</param>
internal readonly record struct ResourceUse(ulong Resource, bool IsTexture, ResourceState State, ShaderStages Stages, SubresourceRange Range)
{
    /// <summary>A use of a whole buffer.</summary>
    /// <param name="buffer">The buffer's backend id.</param>
    /// <param name="state">The state.</param>
    /// <param name="stages">The shader stages, for a shader state.</param>
    /// <returns>The use.</returns>
    internal static ResourceUse Buffer(ulong buffer, ResourceState state, ShaderStages stages = ShaderStages.None) => new(buffer, false, state, stages, default);

    /// <summary>A use of a texture range.</summary>
    /// <param name="texture">The texture's backend id.</param>
    /// <param name="state">The state.</param>
    /// <param name="range">The range.</param>
    /// <param name="stages">The shader stages, for a shader state.</param>
    /// <returns>The use.</returns>
    internal static ResourceUse Texture(ulong texture, ResourceState state, SubresourceRange range, ShaderStages stages = ShaderStages.None) => new(texture, true, state, stages, range);
}

/// <summary>
/// A list of <see cref="ResourceUse"/> that keeps its array: it allocates only when it grows past the most uses it has
/// held. Not thread-safe.
/// </summary>
internal sealed class UseList
{
    private ResourceUse[] _items = new ResourceUse[16];

    /// <summary>The number of uses.</summary>
    internal int Count { get; private set; }

    /// <summary>The uses, valid until the next <see cref="Add"/> or <see cref="Clear"/>.</summary>
    internal ReadOnlySpan<ResourceUse> Items => _items.AsSpan(0, Count);

    /// <summary>Appends a use, doubling the array when it is full.</summary>
    /// <param name="use">The use.</param>
    internal void Add(in ResourceUse use)
    {
        if (Count == _items.Length)
        {
            Array.Resize(ref _items, _items.Length * 2);
        }

        _items[Count++] = use;
    }

    /// <summary>Empties the list and keeps the array.</summary>
    internal void Clear() => Count = 0;
}

/// <summary>
/// A map from backend ids to values, by open addressing with linear probing over arrays it keeps: no
/// <c>Dictionary</c>, and nothing allocated except when it grows (doubling, at half full).
/// </summary>
/// <remarks>
/// Id 0 marks a free slot, so 0 is never a key: backend ids are non-zero. A reference a lookup returns is valid until
/// the next call that can add or remove an entry. Removal shifts the following entries back, so there are no tombstones
/// and a lookup's probe never grows with churn. Not thread-safe.
/// </remarks>
/// <typeparam name="T">The value type.</typeparam>
internal sealed class IdTable<T>
    where T : struct
{
    private ulong[] _keys = new ulong[16];
    private T[] _values = new T[16];

    /// <summary>The number of entries.</summary>
    internal int Count { get; private set; }

    /// <summary>Finds an entry.</summary>
    /// <param name="id">A non-zero id.</param>
    /// <returns>A reference to the entry's value, or a null reference (<see cref="Unsafe.IsNullRef{T}(ref readonly T)"/>) when there is none.</returns>
    internal ref T Find(ulong id)
    {
        Debug.Assert(id != 0, "Id 0 marks a free slot.");
        int mask = _keys.Length - 1;

        // The table is at most half full, so a probe meets a free slot well before it has seen every slot.
        for (int i = Home(id, mask), probed = 0; probed < _keys.Length; i = (i + 1) & mask, probed++)
        {
            ulong key = _keys[i];
            if (key == id)
            {
                return ref _values[i];
            }

            if (key == 0)
            {
                break;
            }
        }

        return ref Unsafe.NullRef<T>();
    }

    /// <summary>Finds an entry, adding one with the default value when there is none.</summary>
    /// <param name="id">A non-zero id.</param>
    /// <param name="added">Whether the entry is new.</param>
    /// <returns>A reference to the entry's value.</returns>
    /// <exception cref="OutOfMemoryException">The table couldn't grow; it keeps its entries.</exception>
    internal ref T GetOrAdd(ulong id, out bool added)
    {
        Debug.Assert(id != 0, "Id 0 marks a free slot.");
        EnsureRoom(1);
        int mask = _keys.Length - 1;
        int i = Home(id, mask);
        while (_keys[i] != 0 && _keys[i] != id)
        {
            i = (i + 1) & mask;
        }

        added = _keys[i] == 0;
        if (added)
        {
            (_keys[i], _values[i]) = (id, default);
            Count++;
        }

        return ref _values[i];
    }

    /// <summary>Grows the table now, if needed, so <paramref name="extra"/> more entries fit without growing.</summary>
    /// <param name="extra">The entries to make room for: at least 0.</param>
    /// <exception cref="OutOfMemoryException">The table couldn't grow; it keeps its entries.</exception>
    internal void EnsureRoom(int extra)
    {
        long needed = (long)Count + extra;
        int capacity = _keys.Length;
        if (needed * 2 <= capacity)
        {
            return;
        }

        while (needed * 2 > capacity)
        {
            capacity = checked(capacity * 2);
        }

        ulong[] keys = new ulong[capacity];
        var values = new T[capacity];
        int mask = capacity - 1;
        for (int i = 0; i < _keys.Length; i++)
        {
            if (_keys[i] != 0)
            {
                int j = Home(_keys[i], mask);
                while (keys[j] != 0)
                {
                    j = (j + 1) & mask;
                }

                (keys[j], values[j]) = (_keys[i], _values[i]);
            }
        }

        (_keys, _values) = (keys, values);
    }

    /// <summary>Removes an entry.</summary>
    /// <param name="id">The id.</param>
    /// <returns>Whether there was an entry.</returns>
    internal bool Remove(ulong id)
    {
        Debug.Assert(id != 0, "Id 0 marks a free slot.");
        int mask = _keys.Length - 1;
        int hole = Home(id, mask);
        while (_keys[hole] != id)
        {
            if (_keys[hole] == 0)
            {
                return false;
            }

            hole = (hole + 1) & mask;
        }

        // Backward shift: an entry later in the run moves into the hole unless its home lies after the hole, so every
        // remaining entry stays reachable from its home without tombstones.
        for (int j = (hole + 1) & mask; _keys[j] != 0; j = (j + 1) & mask)
        {
            if (((j - Home(_keys[j], mask)) & mask) >= ((j - hole) & mask))
            {
                (_keys[hole], _values[hole]) = (_keys[j], _values[j]);
                hole = j;
            }
        }

        (_keys[hole], _values[hole]) = (0, default);
        Count--;
        return true;
    }

    /// <summary>Removes every entry and keeps the arrays.</summary>
    internal void Clear()
    {
        Array.Clear(_keys);
        Array.Clear(_values);
        Count = 0;
    }

    // Fibonacci hashing: ids are often small consecutive integers, which the multiply spreads over the table.
    private static int Home(ulong id, int mask) => (int)((id * 0x9E3779B97F4A7C15UL) >> 40) & mask;
}
