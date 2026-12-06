using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Commands;

/// <summary>
/// Records structural changes to a world (spawns, despawns, sets, removes and hierarchy changes) into an unmanaged
/// stream, and applies them in recording order when it is played back (docs/design/world.md, section 6).
/// </summary>
/// <remarks>
/// <para>
/// <b>Recording.</b> Each call appends one 8-byte aligned record to the buffer's stream, with every component value
/// copied when the call is made, so later changes to the caller's values don't reach the buffer. The world's storage
/// isn't touched: archetypes are resolved by <see cref="Playback"/>, never while recording. A component type is
/// registered with the world on its first use, as by the world's own members, because a record names it by its
/// <see cref="ComponentId"/>. The hierarchy components change only through <see cref="SetParent"/> and
/// <see cref="ClearParent"/>: a spawn, set or remove of either throws when it is recorded.
/// </para>
/// <para>
/// <b>Reservation.</b> <see cref="Spawn()"/> and its overloads reserve the entity at once and return it: it is pending
/// (<see cref="EcsWorld.IsPending"/> is <see langword="true"/>, <see cref="EcsWorld.IsAlive"/> is
/// <see langword="false"/>, and the world's direct members throw for it) until <see cref="Playback"/> places it, so
/// later commands in this buffer, or in a buffer played back after it, can target it, and it can be stored in
/// components before it exists. <see cref="Clear"/> and <see cref="Dispose"/> release the reservations of records not
/// played back: each entity's slot gets an advanced generation, so every copy of the entity is stale.
/// </para>
/// <para>
/// <b>Playback</b> applies the records in recording order, then empties the buffer for reuse. A record whose target is
/// dead by then is skipped and counted in <see cref="LastPlaybackSkippedCount"/>, because another system may have
/// despawned it legitimately; a set adds or replaces, and removing an absent component does nothing, for the same
/// reason. A target that another buffer reserved and hasn't played back is misuse: playback throws, the commands
/// before it stay applied, and the rest are discarded with their reservations released, so the world stays
/// consistent at command granularity.
/// </para>
/// <para>
/// <b>Ownership and memory.</b> The buffer owns its stream, which comes from the world's allocator
/// (<see cref="WorldOptions.Allocator"/>), and must be disposed; a leak check on that allocator sees a buffer that
/// wasn't. Disposing the world doesn't dispose its buffers. The stream grows by doubling when a record doesn't fit and
/// keeps its capacity when the buffer is emptied, so steady recording and playback allocate no managed memory and make
/// no allocator call for the stream.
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
    private readonly SpawnRun _spawnRun = new();
    private readonly DespawnRun _despawnRun;
    private int _commandCount;
    private int _lastPlaybackSkippedCount;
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
        _despawnRun = new DespawnRun(world.Allocator);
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

    /// <summary>The number of commands recorded and not yet applied or discarded. A batch spawn counts as one.</summary>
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
    /// value padded to 8 bytes in a spawn or a set (a tag's value and a removal store none). A batch spawn's record is
    /// laid out as <see cref="SpawnBatch{T1}"/> says.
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

    /// <summary>
    /// The number of commands the last <see cref="Playback"/> skipped because their target was dead: despawned, its
    /// slot retired, or never issued by the world. 0 before the first playback; <see cref="Clear"/> doesn't change it.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// A playback that throws leaves the count of the commands it skipped before the failing one. Allocates nothing.
    /// </remarks>
    public int LastPlaybackSkippedCount
    {
        get
        {
            ThrowIfUnusable("CommandBuffer.LastPlaybackSkippedCount");
            return _lastPlaybackSkippedCount;
        }
    }

    /// <summary>The buffer's stream, for tests that read the records.</summary>
    internal CommandStream Stream => _stream;

    /// <summary>The buffer's spawn-run playback, for tests that read its counters.</summary>
    internal SpawnRun SpawnRun => _spawnRun;

    /// <summary>The buffer's despawn-run playback, for tests that read its counters.</summary>
    internal DespawnRun DespawnRun => _despawnRun;

    /// <summary>
    /// Test seam: whether <see cref="Playback"/> batches runs of records (the default), or applies every record on its
    /// own, as the reference that batched playback must match.
    /// </summary>
    internal bool BatchingEnabled { get; set; } = true;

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
    /// <typeparamref name="T1"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/>, which only the
    /// hierarchy members change (in the overloads with more components, any of the types is), checked after the thread
    /// and disposal checks and before anything else; or <typeparamref name="T1"/> is new and can't be registered (a
    /// stable-id conflict, or the registry is full); or no entity slot is left, or the stream is full, as for
    /// <see cref="Spawn()"/>. Nothing is recorded or reserved; a type registered before the failure stays registered.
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
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.Spawn");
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
    /// The same type is given twice, which is checked before anything else but the thread, disposal and hierarchy
    /// checks; or a type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>. Nothing is
    /// recorded or reserved.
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
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.Spawn");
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
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T3>("CommandBuffer.Spawn");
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
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T3>("CommandBuffer.Spawn");
        EcsWorld.ThrowIfHierarchy<T4>("CommandBuffer.Spawn");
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

    /// <summary>
    /// Records the spawn of one entity per element of <paramref name="entities"/>, each with one component, and reserves
    /// them: entity <c>i</c> gets <c>c1[i]</c>. The reserved entities are written to <paramref name="entities"/>.
    /// </summary>
    /// <typeparam name="T1">The component type. Registered with the world if it isn't yet.</typeparam>
    /// <param name="c1">The values, one per entity, copied into the record now. Ignored for a tag, but its length counts.</param>
    /// <param name="entities">
    /// Receives the reserved entities, pending until the buffer places them; its length is the batch size. Untouched
    /// when the call throws.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="c1"/>'s length isn't <paramref name="entities"/>'s, which is checked before anything else but the
    /// thread, disposal and hierarchy checks; or <typeparamref name="T1"/> is new to the world and breaks a registration rule (see
    /// <see cref="ComponentRegistry.Register{T}"/>). Nothing is recorded or reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T1"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/> (in the overloads
    /// with more columns, any of the types is), checked after the thread and disposal checks and before anything else,
    /// even for an empty batch; or <typeparamref name="T1"/> is new and can't be registered (a stable-id conflict, or
    /// the registry is full); or fewer entity slots are left than the batch needs (see <see cref="WorldOptions.MaxEntities"/>); or the record
    /// doesn't fit in the stream (2,147,483,640 bytes). The message names the cause. Nothing is recorded; when slots
    /// run out part way, the entities reserved before that are released at once, with advanced generations.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide a grown stream or entity table. Nothing is recorded, and reservations made before
    /// the failure are released as for running out of slots.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// One record holds the whole batch: the entities, then each component's values contiguously, so playback copies
    /// each column a chunk at a time. The record is 16 bytes, plus 8, plus 8 per entity, plus per component 8 and the
    /// values padded to 8 bytes (none for a tag). It counts as one command in <see cref="CommandCount"/>. An empty batch
    /// records and registers nothing. <paramref name="entities"/> is written last, after every value span has been read,
    /// so a value span that overlaps it is recorded as given.
    /// </para>
    /// <para>
    /// The slots are taken in order as by <see cref="Spawn()"/>. Allocates no managed memory once the type is
    /// registered; makes an allocator call only when the stream or the entity table grows.
    /// </para>
    /// </remarks>
    public void SpawnBatch<T1>(ReadOnlySpan<T1> c1, Span<Entity> entities)
        where T1 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.SpawnBatch");
        ThrowIfLengthDiffers(c1.Length, entities, nameof(c1));
        if (entities.IsEmpty)
        {
            return;
        }

        ComponentId id1 = _world.Components.Register<T1>();
        long payload = BatchBytes(entities.Length) + ColumnBytes<T1>(entities.Length);
        byte* column = BeginBatch(1, payload, entities, out Entity* reserved);
        _ = WriteColumn(column, id1, c1);
        EndBatch((int)payload, reserved, entities);
    }

    /// <summary>
    /// Records the spawn of one entity per element of <paramref name="entities"/>, each with two components, and
    /// reserves them: entity <c>i</c> gets <c>c1[i]</c> and <c>c2[i]</c>.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type, not <typeparamref name="T1"/>. Registered if it isn't yet.</typeparam>
    /// <param name="c1">The first component's values, one per entity, copied now.</param>
    /// <param name="c2">The second component's values, one per entity, copied now.</param>
    /// <param name="entities">Receives the reserved entities, as for <see cref="SpawnBatch{T1}"/>.</param>
    /// <exception cref="ArgumentException">
    /// The same type is given twice, which is checked first after the thread, disposal and hierarchy checks; or a span's length
    /// isn't <paramref name="entities"/>'s, checked next, in parameter order; or a type is new and breaks a registration
    /// rule. Nothing is recorded or reserved.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Records and allocates as <see cref="SpawnBatch{T1}"/> does.</remarks>
    public void SpawnBatch<T1, T2>(ReadOnlySpan<T1> c1, ReadOnlySpan<T2> c2, Span<Entity> entities)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.SpawnBatch", nameof(c2));
        ThrowIfLengthDiffers(c1.Length, entities, nameof(c1));
        ThrowIfLengthDiffers(c2.Length, entities, nameof(c2));
        if (entities.IsEmpty)
        {
            return;
        }

        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        int n = entities.Length;
        long payload = BatchBytes(n) + ColumnBytes<T1>(n) + ColumnBytes<T2>(n);
        byte* column = BeginBatch(2, payload, entities, out Entity* reserved);
        column = WriteColumn(column, id1, c1);
        _ = WriteColumn(column, id2, c2);
        EndBatch((int)payload, reserved, entities);
    }

    /// <summary>
    /// Records the spawn of one entity per element of <paramref name="entities"/>, each with three components, and
    /// reserves them: entity <c>i</c> gets the <c>i</c>-th value of each span.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet. The three types are distinct.</typeparam>
    /// <param name="c1">The first component's values, one per entity, copied now.</param>
    /// <param name="c2">The second component's values, one per entity, copied now.</param>
    /// <param name="c3">The third component's values, one per entity, copied now.</param>
    /// <param name="entities">Receives the reserved entities, as for <see cref="SpawnBatch{T1}"/>.</param>
    /// <exception cref="ArgumentException">As for <see cref="SpawnBatch{T1, T2}"/>.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>Records and allocates as <see cref="SpawnBatch{T1}"/> does.</remarks>
    public void SpawnBatch<T1, T2, T3>(ReadOnlySpan<T1> c1, ReadOnlySpan<T2> c2, ReadOnlySpan<T3> c3, Span<Entity> entities)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T3>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.SpawnBatch", nameof(c2));
        EcsWorld.ThrowIfSameType<T1, T3>("CommandBuffer.SpawnBatch", nameof(c3));
        EcsWorld.ThrowIfSameType<T2, T3>("CommandBuffer.SpawnBatch", nameof(c3));
        ThrowIfLengthDiffers(c1.Length, entities, nameof(c1));
        ThrowIfLengthDiffers(c2.Length, entities, nameof(c2));
        ThrowIfLengthDiffers(c3.Length, entities, nameof(c3));
        if (entities.IsEmpty)
        {
            return;
        }

        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        ComponentId id3 = components.Register<T3>();
        int n = entities.Length;
        long payload = BatchBytes(n) + ColumnBytes<T1>(n) + ColumnBytes<T2>(n) + ColumnBytes<T3>(n);
        byte* column = BeginBatch(3, payload, entities, out Entity* reserved);
        column = WriteColumn(column, id1, c1);
        column = WriteColumn(column, id2, c2);
        _ = WriteColumn(column, id3, c3);
        EndBatch((int)payload, reserved, entities);
    }

    /// <summary>
    /// Records the spawn of one entity per element of <paramref name="entities"/>, each with four components, and
    /// reserves them: entity <c>i</c> gets the <c>i</c>-th value of each span.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with the world if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T4">The fourth component type. Registered if it isn't yet. The four types are distinct.</typeparam>
    /// <param name="c1">The first component's values, one per entity, copied now.</param>
    /// <param name="c2">The second component's values, one per entity, copied now.</param>
    /// <param name="c3">The third component's values, one per entity, copied now.</param>
    /// <param name="c4">The fourth component's values, one per entity, copied now.</param>
    /// <param name="entities">Receives the reserved entities, as for <see cref="SpawnBatch{T1}"/>.</param>
    /// <exception cref="ArgumentException">As for <see cref="SpawnBatch{T1, T2}"/>.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="SpawnBatch{T1}"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// Records and allocates as <see cref="SpawnBatch{T1}"/> does. For more components, record sets after the batch.
    /// </remarks>
    public void SpawnBatch<T1, T2, T3, T4>(
        ReadOnlySpan<T1> c1, ReadOnlySpan<T2> c2, ReadOnlySpan<T3> c3, ReadOnlySpan<T4> c4, Span<Entity> entities)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
        where T4 : unmanaged, IComponent
    {
        ThrowIfUnusable("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T1>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T2>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T3>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfHierarchy<T4>("CommandBuffer.SpawnBatch");
        EcsWorld.ThrowIfSameType<T1, T2>("CommandBuffer.SpawnBatch", nameof(c2));
        EcsWorld.ThrowIfSameType<T1, T3>("CommandBuffer.SpawnBatch", nameof(c3));
        EcsWorld.ThrowIfSameType<T2, T3>("CommandBuffer.SpawnBatch", nameof(c3));
        EcsWorld.ThrowIfSameType<T1, T4>("CommandBuffer.SpawnBatch", nameof(c4));
        EcsWorld.ThrowIfSameType<T2, T4>("CommandBuffer.SpawnBatch", nameof(c4));
        EcsWorld.ThrowIfSameType<T3, T4>("CommandBuffer.SpawnBatch", nameof(c4));
        ThrowIfLengthDiffers(c1.Length, entities, nameof(c1));
        ThrowIfLengthDiffers(c2.Length, entities, nameof(c2));
        ThrowIfLengthDiffers(c3.Length, entities, nameof(c3));
        ThrowIfLengthDiffers(c4.Length, entities, nameof(c4));
        if (entities.IsEmpty)
        {
            return;
        }

        ComponentRegistry components = _world.Components;
        ComponentId id1 = components.Register<T1>();
        ComponentId id2 = components.Register<T2>();
        ComponentId id3 = components.Register<T3>();
        ComponentId id4 = components.Register<T4>();
        int n = entities.Length;
        long payload = BatchBytes(n) + ColumnBytes<T1>(n) + ColumnBytes<T2>(n) + ColumnBytes<T3>(n) + ColumnBytes<T4>(n);
        byte* column = BeginBatch(4, payload, entities, out Entity* reserved);
        column = WriteColumn(column, id1, c1);
        column = WriteColumn(column, id2, c2);
        column = WriteColumn(column, id3, c3);
        _ = WriteColumn(column, id4, c4);
        EndBatch((int)payload, reserved, entities);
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
        ThrowIfNull(entity, nameof(entity));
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
    /// <typeparamref name="T"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/>, which only
    /// <see cref="SetParent"/> and <see cref="ClearParent"/> change, checked after the thread and disposal checks and
    /// before <paramref name="entity"/>; or <typeparamref name="T"/> is new and can't be registered (a stable-id
    /// conflict, or the registry is full); or the stream is full. Nothing is recorded.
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
        EcsWorld.ThrowIfHierarchy<T>("CommandBuffer.Set");
        ThrowIfNull(entity, nameof(entity));
        RecordSet(entity, in value);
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
        EcsWorld.ThrowIfHierarchy<T>("CommandBuffer.Remove");
        ThrowIfNull(entity, nameof(entity));
        RecordRemove<T>(entity);
    }

    /// <summary>
    /// Records making <paramref name="parent"/> the parent of <paramref name="child"/>, as <see cref="EcsWorld.SetParent"/>
    /// does when the record is applied.
    /// </summary>
    /// <param name="child">Any entity but <see cref="Entity.Null"/>, checked when the record is applied, as for <see cref="Despawn"/>.</param>
    /// <param name="parent">Any entity but <see cref="Entity.Null"/>, checked when the record is applied, as <paramref name="child"/> is.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="child"/> or <paramref name="parent"/> is <see cref="Entity.Null"/>, checked in that order; the
    /// parameter name says which. Nothing is recorded.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <see cref="Hierarchy.Parent"/> is new and can't be registered (the registry is full); or the stream is full.
    /// Nothing is recorded.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a grown stream. Nothing is recorded.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// The record is 32 bytes: it is a set of <see cref="Hierarchy.Parent"/>, which registers that type now, and which
    /// only this member records. When it is applied, a dead child or parent skips it (counted in
    /// <see cref="LastPlaybackSkippedCount"/>) and a pending one throws, as for any target; otherwise it changes the
    /// hierarchy as <see cref="EcsWorld.SetParent"/> does. A cycle (<paramref name="parent"/> is
    /// <paramref name="child"/> or one of its descendants by then) or a result deeper than
    /// <see cref="WorldOptions.MaxHierarchyDepth"/> makes <see cref="Playback"/> throw
    /// <see cref="InvalidOperationException"/>, keeping the commands before it, as for a pending target.
    /// </para>
    /// <para>Allocates as <see cref="Set{T}"/> does.</para>
    /// </remarks>
    public void SetParent(Entity child, Entity parent)
    {
        ThrowIfUnusable("CommandBuffer.SetParent");
        ThrowIfNull(child, nameof(child));
        ThrowIfNull(parent, nameof(parent));
        RecordSet(child, new Parent(parent));
    }

    /// <summary>
    /// Records removing <paramref name="child"/> from its parent's children list, as <see cref="EcsWorld.ClearParent"/>
    /// does when the record is applied; a child without a parent by then is left as it is.
    /// </summary>
    /// <param name="child">Any entity but <see cref="Entity.Null"/>, checked when the record is applied, as for <see cref="Despawn"/>.</param>
    /// <exception cref="ArgumentException"><paramref name="child"/> is <see cref="Entity.Null"/>. Nothing is recorded.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="SetParent"/>.</exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide a grown stream. Nothing is recorded.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// The record is 24 bytes: it is a removal of <see cref="Hierarchy.Parent"/>, which registers that type now, and
    /// which only this member records. Despawning the child's parent later despawns the child too, unless this record
    /// has been applied first. Allocates as <see cref="Set{T}"/> does.
    /// </remarks>
    public void ClearParent(Entity child)
    {
        ThrowIfUnusable("CommandBuffer.ClearParent");
        ThrowIfNull(child, nameof(child));
        RecordRemove<Parent>(child);
    }

    /// <summary>
    /// Applies the recorded commands to <see cref="World"/> in recording order, then empties the buffer; the stream
    /// keeps its capacity.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A chunk enumeration of the world is live (see <see cref="Query.GetEnumerator"/>), which is checked first, so
    /// nothing changes and the buffer keeps its commands. Or a command's target, or a parent it names, is still pending
    /// because another buffer reserved it and hasn't been played back (play buffers back in the order their
    /// reservations are used); or a recorded <see cref="SetParent"/> would make a cycle or a hierarchy deeper than
    /// <see cref="WorldOptions.MaxHierarchyDepth"/>; or the world refused a change (an archetype row too wide for a
    /// chunk). The message names the cause. The commands before
    /// the failing one stay applied, and it and the rest are discarded with their reservations released, as by
    /// <see cref="Clear"/>; the buffer is empty afterwards.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The world's allocator can't provide a chunk, chunk arrays or an edge table that a command needs, or the scratch
    /// or walk stack a despawn in a run needs. The commands before it stay applied, the despawns of the run before it
    /// included, and it and the rest are discarded, as for a pending target.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The buffer or its world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// The world's <see cref="EcsWorld.ChangeTick"/> advances by one first, every time, so the commands are stamped
    /// with a tick no system or query has run at: change filters see what playback did, as for direct changes made
    /// after them. Spawns are placed in the archetypes of their components, created here if they don't exist yet, and
    /// stamp as <see cref="EcsWorld.Spawn{T1}(in T1)"/> does; a batch spawn places its entities in order, as that many
    /// spawns would. Despawns (descendants included), sets, removes and hierarchy changes act and stamp as the world's
    /// own members do, with each target's liveness checked once.
    /// </para>
    /// <para>
    /// A run of consecutive spawn and batch records with the same components, in any order, is placed as one batch:
    /// its archetype is looked up once, each chunk it fills is stamped once, and a batch's values are copied a column
    /// and a chunk at a time. The result is the one applying each record on its own gives. When a chunk fails for lack
    /// of memory part way through a run, the entities placed before it stay placed.
    /// </para>
    /// <para>
    /// A run of consecutive despawns is resolved once into scratch from the world's allocator, which keeps its capacity
    /// across playbacks: dead and duplicate targets are dropped (and counted as skipped), each target's descendants join
    /// the run after it leaves its parent's list, and the rows are removed sorted by archetype, then chunk and row
    /// descending, so a removal never moves a row that is about to go. A target that is its parent's only child, whose
    /// parent therefore moves, or whose descendants outgrow the scratch, first removes the rows gathered before it.
    /// This changes only the rows the surviving entities end up in, the same way every time for a given buffer and
    /// world; the slots are freed in the order record-by-record playback frees them (each target's descendants, children
    /// before parents, then the target). A pending target in a run throws after the despawns before it.
    /// </para>
    /// <para>
    /// Allocates no managed memory once the archetypes the commands need exist (creating one is setup work); makes an
    /// allocator call only when the world's storage grows, as its direct members do, or when a run of despawns, with
    /// their descendants, is longer than any before it, or a subtree deeper. The first run of despawns in a process also allocates the runtime's sort helper, once.
    /// </para>
    /// </remarks>
    public void Playback()
    {
        ThrowIfUnusable("CommandBuffer.Playback");
        _world.BeginPlayback("CommandBuffer.Playback");
        _lastPlaybackSkippedCount = 0;
        int offset = 0;
        try
        {
            while (offset < _stream.Length)
            {
                // Sound: offset is the start of a committed record: 0, or the end of the previous record or run.
                var record = (CommandRecord*)_stream.At(offset);
                if (BatchingEnabled && record->Op is (CommandOp.Spawn or CommandOp.SpawnBatch))
                {
                    offset = _spawnRun.Apply(_world, _stream, offset);
                    continue;
                }

                if (BatchingEnabled && record->Op == CommandOp.Despawn)
                {
                    offset = _despawnRun.Apply(_world, _stream, offset, ref _lastPlaybackSkippedCount);
                    continue;
                }

                if (!Commands.Playback.Apply(_world, record))
                {
                    _lastPlaybackSkippedCount++;
                }

                offset += CommandRecord.Size + record->PayloadBytes;
            }
        }
        catch
        {
            // The failing record and the rest are discarded; the ones before it stay applied. A run that failed part
            // way starts at offset: its placed entities aren't pending, so discarding from there releases only the rest.
            Discard(offset);
            throw;
        }

        _stream.Reset();
        _commandCount = 0;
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
    /// the stream and the playback scratch. Idempotent: later calls do nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <remarks>
    /// If the world is already disposed, its entities are gone with it and only the stream and the scratch are freed:
    /// the allocator outlives the world, so they can still go back to it. Afterwards every member but this one throws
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
        _despawnRun.Dispose();
    }

    // The payload bytes of one component entry: the entry, then the value (none for a tag) padded to 8 bytes.
    private static int EntryBytes<T>()
        where T : unmanaged, IComponent =>
        CommandComponent.Size + CommandRecord.Align(T.Info.IsTag ? 0 : sizeof(T));

    // The payload bytes of a batch's count and entities.
    private static long BatchBytes(int count) => CommandRecord.BatchHeaderSize + ((long)count * sizeof(Entity));

    // The payload bytes of a batch's column: the entry, then count values (none for a tag) padded to 8 bytes.
    private static long ColumnBytes<T>(int count)
        where T : unmanaged, IComponent =>
        CommandComponent.Size + CommandRecord.Align((long)count * (T.Info.IsTag ? 0 : sizeof(T)));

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

    /// <summary>
    /// Writes a batch column's entry and a copy of <paramref name="values"/> at <paramref name="entry"/>, zeroing the
    /// padding, and returns the address after it.
    /// </summary>
    private static byte* WriteColumn<T>(byte* entry, ComponentId id, ReadOnlySpan<T> values)
        where T : unmanaged, IComponent
    {
        int size = T.Info.IsTag ? 0 : sizeof(T);
        int bytes = values.Length * size;
        int padded = CommandRecord.Align(bytes);

        // Sound: the caller reserved ColumnBytes<T>(values.Length) bytes here, which is CommandComponent.Size + padded,
        // and checked that the whole record fits in an int, so bytes doesn't overflow.
        *(CommandComponent*)entry = new CommandComponent { Id = id.Index, ValueBytes = size };
        byte* column = entry + CommandComponent.Size;
        if (size > 0)
        {
            MemoryMarshal.AsBytes(values).CopyTo(new Span<byte>(column, bytes));
        }

        new Span<byte>(column + bytes, padded - bytes).Clear();
        return column + padded;
    }

    private static void ThrowIfLengthDiffers(int length, ReadOnlySpan<Entity> entities, string paramName)
    {
        if (length != entities.Length)
        {
            throw new ArgumentException(
                $"CommandBuffer.SpawnBatch was given {length} values in {paramName} for {entities.Length} entities; every span must have one value per entity.",
                paramName);
        }
    }

    private static void ThrowIfNull(Entity entity, string paramName)
    {
        if (entity.IsNull)
        {
            throw new ArgumentException("Entity.Null doesn't refer to an entity, so no command can target it.", paramName);
        }
    }

    // Records a set of one component, registering its type.
    private void RecordSet<T>(Entity entity, in T value)
        where T : unmanaged, IComponent
    {
        ComponentId id = _world.Components.Register<T>();
        int payload = EntryBytes<T>();
        byte* entry = BeginRecord(CommandOp.Set, 1, payload, entity);
        _ = WriteEntry(entry, id, in value);
        EndRecord(payload);
    }

    // Records a removal of one component, registering its type.
    private void RecordRemove<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ComponentId id = _world.Components.Register<T>();
        byte* entry = BeginRecord(CommandOp.Remove, 1, CommandComponent.Size, entity);

        // Sound: BeginRecord reserved CommandComponent.Size payload bytes at this address, 8-byte aligned after the
        // record's fixed part.
        *(CommandComponent*)entry = new CommandComponent { Id = id.Index, ValueBytes = 0 };
        EndRecord(CommandComponent.Size);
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

    /// <summary>
    /// Makes room for a batch record, reserves its entities, and writes its fixed part, count and entities; returns the
    /// address of the first column, and the record's entities in <paramref name="reserved"/>. Nothing is committed: when
    /// it throws, the entities it reserved are released. <paramref name="entities"/> isn't written here.
    /// </summary>
    private byte* BeginBatch(int componentCount, long payloadBytes, ReadOnlySpan<Entity> entities, out Entity* reserved)
    {
        if (payloadBytes > CommandStream.MaxBytes - CommandRecord.Size)
        {
            throw new InvalidOperationException(
                $"The command buffer is full: a batch of {entities.Length} entities needs {payloadBytes + CommandRecord.Size} bytes, more than a buffer holds, {CommandStream.MaxBytes} bytes. Record it in smaller batches.");
        }

        byte* payload = BeginRecord(CommandOp.SpawnBatch, componentCount, (int)payloadBytes, Entity.Null);

        // Sound: BeginRecord reserved payloadBytes here, which starts with the count, its padding and the entities.
        *(int*)payload = entities.Length;
        *(int*)(payload + sizeof(int)) = 0;
        reserved = (Entity*)(payload + CommandRecord.BatchHeaderSize);
        EntityTable table = _world.Entities;
        int taken = 0;
        try
        {
            for (; taken < entities.Length; taken++)
            {
                reserved[taken] = table.Reserve();
            }
        }
        catch
        {
            // Nothing is committed, so the slots taken so far would never be released: release them now.
            for (int i = 0; i < taken; i++)
            {
                table.CancelPending(reserved[i]);
            }

            throw;
        }

        return payload + BatchBytes(entities.Length);
    }

    /// <summary>
    /// Commits a batch record whose payload is <paramref name="payloadBytes"/> long and counts it, then copies its
    /// entities to <paramref name="entities"/>: last, after every value span has been read, so a value span that
    /// overlaps <paramref name="entities"/> is recorded as the caller gave it.
    /// </summary>
    private void EndBatch(int payloadBytes, Entity* reserved, Span<Entity> entities)
    {
        EndRecord(payloadBytes);

        // Sound: reserved points at the committed record's entities, entities.Length of them, in the stream's block.
        new ReadOnlySpan<Entity>(reserved, entities.Length).CopyTo(entities);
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
                Release(entities, record->Target);
            }
            else if (record->Op == CommandOp.SpawnBatch)
            {
                // Sound: a batch payload starts with its entity count, its padding, and then that many entities.
                byte* payload = (byte*)(record + 1);
                foreach (Entity entity in new ReadOnlySpan<Entity>(payload + CommandRecord.BatchHeaderSize, *(int*)payload))
                {
                    Release(entities, entity);
                }
            }

            offset += CommandRecord.Size + record->PayloadBytes;
        }

        _stream.Reset();
        _commandCount = 0;
    }

    // Releases a reservation not played back. A spawn whose placement failed for lack of memory, and the entities a
    // batch placed before it failed, aren't pending any more.
    private static void Release(EntityTable entities, Entity entity)
    {
        if (entities.IsPending(entity))
        {
            entities.CancelPending(entity);
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(_world.IsDisposed, _world);
    }
}
