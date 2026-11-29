using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Records structural changes to a world (spawns, despawns, sets and removes) into an unmanaged stream, to be applied
/// later in recording order (docs/design/world.md, section 6).
/// </summary>
/// <remarks>
/// <para>
/// <b>Recording.</b> Each call appends one 8-byte aligned record to the buffer's stream, with every component value
/// copied when the call is made, so later changes to the caller's values don't reach the buffer. The world's storage
/// isn't touched: archetypes are resolved when the buffer is applied, never while recording. A component type is
/// registered with the world on its first use, as by the world's own members, because a record names it by its
/// <see cref="ComponentId"/>.
/// </para>
/// <para>
/// <b>Reservation.</b> <see cref="Spawn()"/> and its overloads reserve the entity at once and return it: it is pending
/// (<see cref="EcsWorld.IsPending"/> is <see langword="true"/>, <see cref="EcsWorld.IsAlive"/> is
/// <see langword="false"/>, and the world's direct members throw for it) until the buffer places it, so later commands
/// in this buffer can target it and it can be stored in components before it exists. <see cref="Clear"/> and
/// <see cref="Dispose"/> release the reservations of records not applied yet: each entity's slot gets an advanced
/// generation, so every copy of the entity is stale.
/// </para>
/// <para>
/// <b>Ownership and memory.</b> The buffer owns its stream, which comes from the world's allocator
/// (<see cref="WorldOptions.Allocator"/>), and must be disposed; a leak check on that allocator sees a buffer that
/// wasn't. Disposing the world doesn't dispose its buffers. The stream grows by doubling when a record doesn't fit and
/// keeps its capacity when the buffer is emptied, so steady recording allocates no managed memory and makes no
/// allocator call.
/// </para>
/// <para>
/// <b>Threading.</b> Every member, <see cref="Dispose"/> included, is for the world's owner thread and throws
/// <see cref="WrongThreadException"/> naming the member on any other thread. A buffer is not thread-safe.
/// </para>
/// </remarks>
public sealed unsafe class CommandBuffer : IDisposable
{
    private readonly EcsWorld _world;
    private readonly ThreadAffinity _owner;
    private readonly CommandStream _stream;
    private int _commandCount;
    private bool _disposed;

    /// <summary>Creates an empty buffer that records commands for <paramref name="world"/>.</summary>
    /// <param name="world">The world the commands are for. Not owned: the caller disposes it after the buffer.</param>
    /// <param name="initialCapacityBytes">
    /// The stream's initial size in bytes, rounded up to a multiple of 8: from 1 to 2,147,483,640 (the largest stream).
    /// A record is 16 bytes, plus 8 bytes per component, plus each component's value padded to 8 bytes in a spawn or a
    /// set. A tag's value and a removal store no value bytes.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="world"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="initialCapacityBytes"/> is outside its range. Checked after the thread and disposal checks.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The world's allocator can't provide the stream.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the world's owner thread.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="world"/> is disposed.</exception>
    /// <remarks>Allocates the buffer object (setup work) and the stream from the world's allocator.</remarks>
    public CommandBuffer(EcsWorld world, int initialCapacityBytes = 4096)
    {
        ArgumentNullException.ThrowIfNull(world);
        world.Owner.ThrowIfNotCurrentThread("CommandBuffer.CommandBuffer");
        ObjectDisposedException.ThrowIf(world.IsDisposed, world);
        ArgumentOutOfRangeException.ThrowIfLessThan(initialCapacityBytes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(initialCapacityBytes, CommandStream.MaxBytes);
        _world = world;
        _owner = world.Owner;
        _stream = new CommandStream(world.Allocator, initialCapacityBytes);
    }

    /// <summary>The world the buffer records commands for.</summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates nothing.</remarks>
    public EcsWorld World
    {
        get
        {
            ThrowIfUnusable("CommandBuffer.World");
            return _world;
        }
    }

    /// <summary>The number of commands recorded and not yet applied or discarded.</summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates nothing.</remarks>
    public int CommandCount
    {
        get
        {
            ThrowIfUnusable("CommandBuffer.CommandCount");
            return _commandCount;
        }
    }

    /// <summary>
    /// The bytes the recorded commands take in the stream: 16 per record, plus 8 per component, plus each component's
    /// value padded to 8 bytes in a spawn or a set (a tag's value and a removal store none).
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates nothing.</remarks>
    public int ByteCount
    {
        get
        {
            ThrowIfUnusable("CommandBuffer.ByteCount");
            return _stream.Length;
        }
    }

    /// <summary>The buffer's stream, for tests that read the records.</summary>
    internal CommandStream Stream => _stream;

    /// <summary>Records the spawn of an entity with no components, and reserves the entity.</summary>
    /// <returns>The reserved entity, pending until the buffer places it.</returns>
    /// <exception cref="InvalidOperationException">
    /// Every slot allowed by <see cref="WorldOptions.MaxEntities"/> is live, pending or retired; or the stream is full
    /// (2,147,483,640 bytes). The message names the cause. Nothing is recorded or reserved.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide a grown stream or entity table. Nothing is recorded or reserved.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// The reserved slot is taken as by <see cref="EcsWorld.Spawn()"/>: the longest-free slot first, with an advanced
    /// generation. Allocates no managed memory; makes an allocator call only when the stream or the entity table grows.
    /// </remarks>
    public Entity Spawn()
    {
        ThrowIfUnusable("CommandBuffer.Spawn");
        BeginSpawn(0, 0, out Entity entity);
        EndRecord(0);
        return entity;
    }

    /// <summary>Records the spawn of an entity with one component, and reserves the entity.</summary>
    /// <typeparam name="T1">The component type. Registered with the world if it isn't yet.</typeparam>
    /// <param name="c1">The component's value, copied into the record now. Ignored for a tag, which has no data.</param>
    /// <returns>The reserved entity, pending until the buffer places it.</returns>
    /// <exception cref="ArgumentException">
    /// <typeparamref name="T1"/> is new to the world and breaks a registration rule (see
    /// <see cref="ComponentRegistry.Register{T}"/>). Nothing is recorded or reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T1"/> is new and can't be registered (a stable-id conflict, or the registry is full); or
    /// no entity slot is left, or the stream is full, as for <see cref="Spawn()"/>. Nothing is recorded or reserved; a
    /// type registered before the failure stays registered.
    /// </exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn()"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// The archetype of the component set isn't looked up or created until the record is applied. Allocates no managed
    /// memory once the type is registered; allocator calls are as for <see cref="Spawn()"/>.
    /// </remarks>
    public Entity Spawn<T1>(in T1 c1)
        where T1 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Spawn");
        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        int payload = EntryBytes<T1>();
        byte* entry = BeginSpawn(1, payload, out Entity entity);
        _ = WriteEntry(entry, id1, in c1);
        EndRecord(payload);
        return entity;
    }

    /// <summary>Records the spawn of an entity with two components, and reserves the entity.</summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type, not <typeparamref name="T1"/>. Registered if it isn't yet.</typeparam>
    /// <param name="c1">The first component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the record now. Ignored for a tag.</param>
    /// <returns>The reserved entity, pending until the buffer places it.</returns>
    /// <exception cref="ArgumentException">
    /// The same type is given twice, which is checked before anything else but the thread and disposal checks; or a
    /// type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>. Nothing is recorded or
    /// reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn()"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates as <see cref="Spawn{T1}(in T1)"/> does.</remarks>
    public Entity Spawn<T1, T2>(in T1 c1, in T2 c2)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Spawn");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.Spawn", nameof(c2));
        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        int payload = EntryBytes<T1>() + EntryBytes<T2>();
        byte* entry = BeginSpawn(2, payload, out Entity entity);
        entry = WriteEntry(entry, id1, in c1);
        _ = WriteEntry(entry, id2, in c2);
        EndRecord(payload);
        return entity;
    }

    /// <summary>Records the spawn of an entity with three components, and reserves the entity.</summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet. The three types are distinct.</typeparam>
    /// <param name="c1">The first component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c3">The third component's value, copied into the record now. Ignored for a tag.</param>
    /// <returns>The reserved entity, pending until the buffer places it.</returns>
    /// <exception cref="ArgumentException">
    /// A type is given more than once, which is checked before anything else but the thread and disposal checks; or a
    /// type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>. Nothing is recorded or
    /// reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn()"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates as <see cref="Spawn{T1}(in T1)"/> does.</remarks>
    public Entity Spawn<T1, T2, T3>(in T1 c1, in T2 c2, in T3 c3)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Spawn");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.Spawn", nameof(c2));
        EcsWorld.ThrowIfSameType<T1, T3>("CommandBuffer.Spawn", nameof(c3));
        EcsWorld.ThrowIfSameType<T2, T3>("CommandBuffer.Spawn", nameof(c3));
        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        ComponentId id3 = components.Register<T3>();
        int payload = EntryBytes<T1>() + EntryBytes<T2>() + EntryBytes<T3>();
        byte* entry = BeginSpawn(3, payload, out Entity entity);
        entry = WriteEntry(entry, id1, in c1);
        entry = WriteEntry(entry, id2, in c2);
        _ = WriteEntry(entry, id3, in c3);
        EndRecord(payload);
        return entity;
    }

    /// <summary>Records the spawn of an entity with four components, and reserves the entity.</summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T4">The fourth component type. Registered if it isn't yet. The four types are distinct.</typeparam>
    /// <param name="c1">The first component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c3">The third component's value, copied into the record now. Ignored for a tag.</param>
    /// <param name="c4">The fourth component's value, copied into the record now. Ignored for a tag.</param>
    /// <returns>The reserved entity, pending until the buffer places it.</returns>
    /// <exception cref="ArgumentException">
    /// A type is given more than once, which is checked before anything else but the thread and disposal checks; or a
    /// type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>. Nothing is recorded or
    /// reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn()"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates as <see cref="Spawn{T1}(in T1)"/> does. For more components, record sets after the spawn.</remarks>
    public Entity Spawn<T1, T2, T3, T4>(in T1 c1, in T2 c2, in T3 c3, in T4 c4)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
        where T4 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Spawn");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.Spawn", nameof(c2));
        EcsWorld.ThrowIfSameType<T1, T3>("CommandBuffer.Spawn", nameof(c3));
        EcsWorld.ThrowIfSameType<T2, T3>("CommandBuffer.Spawn", nameof(c3));
        EcsWorld.ThrowIfSameType<T1, T4>("CommandBuffer.Spawn", nameof(c4));
        EcsWorld.ThrowIfSameType<T2, T4>("CommandBuffer.Spawn", nameof(c4));
        EcsWorld.ThrowIfSameType<T3, T4>("CommandBuffer.Spawn", nameof(c4));
        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        ComponentId id3 = components.Register<T3>();
        ComponentId id4 = components.Register<T4>();
        int payload = EntryBytes<T1>() + EntryBytes<T2>() + EntryBytes<T3>() + EntryBytes<T4>();
        byte* entry = BeginSpawn(4, payload, out Entity entity);
        entry = WriteEntry(entry, id1, in c1);
        entry = WriteEntry(entry, id2, in c2);
        entry = WriteEntry(entry, id3, in c3);
        _ = WriteEntry(entry, id4, in c4);
        EndRecord(payload);
        return entity;
    }

    /// <summary>Records the despawn of <paramref name="entity"/>.</summary>
    /// <param name="entity">
    /// Any entity but <see cref="Entity.Null"/>: one that is alive, or reserved by this or another buffer. It is checked
    /// when the record is applied, not now.
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>. Nothing is recorded.</exception>
    /// <exception cref="InvalidOperationException">The stream is full. Nothing is recorded.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a grown stream. Nothing is recorded.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates no managed memory; makes an allocator call only when the stream grows.</remarks>
    public void Despawn(Entity entity)
    {
        ThrowIfUnusable("CommandBuffer.Despawn");
        ThrowIfNull(entity);
        _ = BeginRecord(CommandOp.Despawn, 0, 0, entity);
        EndRecord(0);
    }

    /// <summary>
    /// Records setting <paramref name="entity"/>'s <typeparamref name="T"/> component to <paramref name="value"/>: it
    /// is added if the entity lacks it when the record is applied, and replaced if it has it.
    /// </summary>
    /// <typeparam name="T">The component type, data or tag. Registered with the world if it isn't yet.</typeparam>
    /// <param name="entity">Any entity but <see cref="Entity.Null"/>, checked when the record is applied, as for <see cref="Despawn"/>.</param>
    /// <param name="value">The component's value, copied into the record now. Ignored for a tag, which has no data.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="entity"/> is <see cref="Entity.Null"/>; or <typeparamref name="T"/> is new to the world and breaks
    /// a registration rule (see <see cref="ComponentRegistry.Register{T}"/>). Nothing is recorded.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T"/> is new and can't be registered (a stable-id conflict, or the registry is full); or the
    /// stream is full. Nothing is recorded.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a grown stream. Nothing is recorded.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// Allocates no managed memory once <typeparamref name="T"/> is registered; makes an allocator call only when the
    /// stream grows.
    /// </remarks>
    public void Set<T>(Entity entity, in T value)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Set");
        ThrowIfNull(entity);
        ComponentId id = _world.Components.Register<T>();
        int payload = EntryBytes<T>();
        byte* entry = BeginRecord(CommandOp.Set, 1, payload, entity);
        _ = WriteEntry(entry, id, in value);
        EndRecord(payload);
    }

    /// <summary>
    /// Records removing <paramref name="entity"/>'s <typeparamref name="T"/> component; when the record is applied, an
    /// entity without it is left as it is.
    /// </summary>
    /// <typeparam name="T">
    /// The component type, data or tag. Registered with the world if it isn't yet (unlike
    /// <see cref="EcsWorld.Remove{T}"/>), because the record names it by its id and the entity may gain it before the
    /// record is applied.
    /// </typeparam>
    /// <param name="entity">Any entity but <see cref="Entity.Null"/>, checked when the record is applied, as for <see cref="Despawn"/>.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="entity"/> is <see cref="Entity.Null"/>; or <typeparamref name="T"/> is new to the world and breaks
    /// a registration rule. Nothing is recorded.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Set{T}"/>.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a grown stream. Nothing is recorded.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Allocates as <see cref="Set{T}"/> does.</remarks>
    public void Remove<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.Remove");
        ThrowIfNull(entity);
        ComponentId id = _world.Components.Register<T>();
        byte* entry = BeginRecord(CommandOp.Remove, 1, CommandComponent.Size, entity);

        // Sound: BeginRecord reserved CommandComponent.Size payload bytes at this address, 8-byte aligned after the
        // record's fixed part.
        *(CommandComponent*)entry = new CommandComponent { Id = id.Index, ValueBytes = 0 };
        EndRecord(CommandComponent.Size);
    }

    /// <summary>
    /// Discards every recorded command, releasing the entities the buffer reserved: each one's slot gets an advanced
    /// generation, so every copy of it is stale. The stream keeps its capacity.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// Nothing recorded reaches the world: the targets of despawns, sets and removes are untouched. Allocates nothing
    /// and makes no allocator call.
    /// </remarks>
    public void Clear()
    {
        ThrowIfUnusable("CommandBuffer.Clear");
        Discard(0);
    }

    /// <summary>
    /// Discards the recorded commands and releases the buffer's reservations as <see cref="Clear"/> does, then frees
    /// the stream. Idempotent: later calls do nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <remarks>
    /// If the world is already disposed, its entities are gone with it and only the stream is freed: the allocator
    /// outlives the world, so the stream can still go back to it. Afterwards every member but this one throws
    /// <see cref="ObjectDisposedException"/>. Allocates nothing.
    /// </remarks>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("CommandBuffer.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (!_world.IsDisposed)
        {
            Discard(0);
        }

        _stream.Dispose();
    }

    // The payload bytes of one component entry: the entry, then the value (none for a tag) padded to 8 bytes.
    private static int EntryBytes<T>()
        where T : unmanaged, IComponent =>
        CommandComponent.Size + CommandRecord.Align(T.Info.IsTag ? 0 : sizeof(T));

    /// <summary>
    /// Writes a component entry and a copy of <paramref name="value"/> at <paramref name="entry"/>, zeroing the
    /// padding, and returns the address after it.
    /// </summary>
    private static byte* WriteEntry<T>(byte* entry, ComponentId id, in T value)
        where T : unmanaged, IComponent
    {
        int size = T.Info.IsTag ? 0 : sizeof(T);
        int padded = CommandRecord.Align(size);

        // Sound: the caller reserved EntryBytes<T>() bytes here, which is CommandComponent.Size + padded. The value is
        // written unaligned: the stream aligns it to 8 bytes only, and a component may need up to 64.
        *(CommandComponent*)entry = new CommandComponent { Id = id.Index, ValueBytes = size };
        byte* bytes = entry + CommandComponent.Size;
        if (size > 0)
        {
            Unsafe.WriteUnaligned(bytes, value);
        }

        new Span<byte>(bytes + size, padded - size).Clear();
        return bytes + padded;
    }

    private static void ThrowIfNull(Entity entity)
    {
        if (entity.IsNull)
        {
            throw new ArgumentException("Entity.Null doesn't refer to an entity, so no command can target it.", nameof(entity));
        }
    }

    /// <summary>
    /// Makes room for a spawn record, reserves its entity and writes the record's fixed part; returns the payload's
    /// address. Nothing is committed: when it throws, nothing is reserved either.
    /// </summary>
    private byte* BeginSpawn(int componentCount, int payloadBytes, out Entity entity)
    {
        // The room first, so the reservation is the last step that can fail and never needs undoing.
        _ = _stream.Reserve(CommandRecord.Size + payloadBytes);
        entity = _world.Entities.Reserve();
        return BeginRecord(CommandOp.Spawn, componentCount, payloadBytes, entity);
    }

    /// <summary>Makes room for a record and writes its fixed part; returns the payload's address. Nothing is committed.</summary>
    private byte* BeginRecord(CommandOp op, int componentCount, int payloadBytes, Entity target)
    {
        byte* record = _stream.Reserve(CommandRecord.Size + payloadBytes);

        // Sound: Reserve made room for the fixed part and the payload at this address, which is 8-byte aligned (every
        // record's length is a multiple of 8, in a 16-byte aligned block).
        *(CommandRecord*)record = new CommandRecord
        {
            Op = op,
            ComponentCount = (ushort)componentCount,
            PayloadBytes = payloadBytes,
            Target = target,
        };
        return record + CommandRecord.Size;
    }

    /// <summary>Commits the record whose payload is <paramref name="payloadBytes"/> long and counts it.</summary>
    private void EndRecord(int payloadBytes)
    {
        _stream.Commit(CommandRecord.Size + payloadBytes);
        _commandCount++;
    }

    /// <summary>
    /// Releases the reservations of the spawn records from <paramref name="offset"/> to the end, then empties the
    /// stream.
    /// </summary>
    private void Discard(int offset)
    {
        EntityTable entities = _world.Entities;
        while (offset < _stream.Length)
        {
            // Sound: offset is the start of a committed record: 0, or the previous record's start plus its length.
            var record = (CommandRecord*)_stream.At(offset);
            if (record->Op == CommandOp.Spawn)
            {
                entities.CancelPending(record->Target);
            }

            offset += CommandRecord.Size + record->PayloadBytes;
        }

        _stream.Reset();
        _commandCount = 0;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(_world.IsDisposed, _world);
    }
}
