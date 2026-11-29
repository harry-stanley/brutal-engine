using System;
using BrutalEngine.Core;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Records structural changes to a world into an unmanaged stream, to be applied later in recording order
/// (docs/design/world.md, section 6). It records entity spawns and despawns.
/// </summary>
/// <remarks>
/// <para>
/// <b>Recording.</b> Each call appends one 8-byte aligned record to the buffer's stream. The world's storage isn't
/// touched: archetypes are resolved when the buffer is applied, never while recording.
/// </para>
/// <para>
/// <b>Reservation.</b> <see cref="Spawn()"/> reserves the entity at once and returns it: it is pending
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
    /// A spawn or despawn record is 16 bytes.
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
    /// The bytes the recorded commands take in the stream: 16 per record.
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
    /// Discards every recorded command, releasing the entities the buffer reserved: each one's slot gets an advanced
    /// generation, so every copy of it is stale. The stream keeps its capacity.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// Nothing recorded reaches the world: the targets of despawns are untouched. Allocates nothing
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
