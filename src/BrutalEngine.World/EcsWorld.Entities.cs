using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World;

// The direct entity API: spawning, despawning and counting entities, and reading and writing their components
// (docs/design/world.md, section 2).
public sealed partial class EcsWorld
{
    // What ColumnOf returns for a tag the archetype has (tags have no column) and for a component it lacks.
    private const int TagColumn = -1;
    private const int MissingColumn = -2;

    /// <summary>The world's owner thread, which its command buffers check too.</summary>
    internal ThreadAffinity Owner => _owner;

    /// <summary>Whether <see cref="Dispose"/> has run, for command buffers, which outlive their world's disposal.</summary>
    internal bool IsDisposed => _disposed;

    /// <summary>The number of alive entities: spawned and placed in storage, and not despawned since.</summary>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// Pending entities (reserved by a command buffer and not yet placed) aren't counted. Allocates nothing. Not
    /// thread-safe: like every member, it is for the owner thread only.
    /// </remarks>
    public int EntityCount
    {
        get
        {
            ThrowIfUnusable("EcsWorld.EntityCount");
            return _entities.PlacedCount;
        }
    }

    /// <summary>
    /// Spawns an entity with no components: it is alive when this returns, stored in the empty archetype.
    /// </summary>
    /// <returns>
    /// The new entity. Freed slots are reused first in, first out with an advanced generation, so the entity may have
    /// the index of one despawned earlier, but never an earlier entity's generation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Every slot allowed by <see cref="WorldOptions.MaxEntities"/> is live, pending or retired; the message names the
    /// option. Or a chunk enumeration of the world is live (see <see cref="Query.GetEnumerator"/>). The world is
    /// unchanged.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide a grown entity table, a new chunk or grown chunk arrays. The entity is rolled back:
    /// <see cref="EntityCount"/>, every row and every other entity are unchanged, and the next spawn succeeds once
    /// memory is available. If the slot was already taken when the failure happened, its generation advances and it
    /// goes to the back of the reuse queue, as for a despawned entity.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// Allocates no managed memory. Makes an allocator call only when the entity table grows, or when the archetype
    /// needs a new chunk and the world's chunk pool is empty, or the chunk arrays are full; steady spawn and despawn
    /// churn makes none.
    /// </remarks>
    public Entity Spawn()
    {
        ThrowIfStructuralUnusable("EcsWorld.Spawn");
        return SpawnRow(_archetypes.Empty, out _, out _);
    }

    /// <summary>
    /// Despawns <paramref name="entity"/> and its descendants: removes their rows and makes them stale, so every copy
    /// of them fails the misuse checks from now on and <see cref="IsAlive"/> returns <see langword="false"/> for them.
    /// </summary>
    /// <param name="entity">An alive entity of this world.</param>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="entity"/> is stale: despawned already, its slot retired, or its index outside this world's
    /// table. <see cref="StaleHandleException.Handle"/> holds its index and generation.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="entity"/> is pending: reserved by a command buffer and not placed yet; or a chunk enumeration of
    /// the world is live, which is checked first.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide a grown walk stack for the descendants, or what the parent's move needs (a chunk,
    /// chunk arrays or an edge table). Nothing changes, but for the walk stack grown, an archetype created and the
    /// chunks pooled on the way, which stay for reuse.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// Every exception is thrown before anything changes. Each removed row is filled by its archetype's last row, so
    /// the moved entity's location changes (references into chunks are invalidated by any structural change), and the
    /// chunk that received it has the <c>Changed</c> tick of every column stamped with the world's current change tick.
    /// A chunk that empties goes back to the world's chunk pool. A freed slot is reused by a later spawn with an
    /// advanced generation, or retired once its generation reaches <see cref="uint.MaxValue"/>.
    /// </para>
    /// <para>
    /// <b>The hierarchy</b> (docs/design/world.md, section 8). The entity first leaves its parent's children list, which
    /// keeps the order of the rest, as <see cref="ClearParent"/> does: a parent left with no children loses
    /// <see cref="Hierarchy.Children"/> (a move), otherwise its <see cref="Hierarchy.Children"/> has its <c>Changed</c>
    /// tick stamped where it is. Then its descendants are despawned depth first, each after its own descendants and
    /// siblings in children order, and the entity last; the slots are freed in that order, and every children list
    /// goes back to the world's children slab. <see cref="ClearParent"/> the children first to keep them.
    /// </para>
    /// <para>
    /// Allocates no managed memory. Makes an allocator call only when the walk stack grows past the deepest subtree
    /// despawned or reparented so far, or for the parent's move, as <see cref="ClearParent"/> does; an entity with no
    /// parent or children makes none.
    /// </para>
    /// </remarks>
    public void Despawn(Entity entity)
    {
        ThrowIfStructuralUnusable("EcsWorld.Despawn");
        DespawnAt(entity, _entities.Validate(entity));
    }

    /// <summary>
    /// Despawns an alive entity and its descendants, the entity's record just read: <see cref="Despawn"/> after its
    /// checks, and a command buffer's record-by-record despawn after its liveness check.
    /// </summary>
    /// <param name="entity">The entity, alive.</param>
    /// <param name="record">Its record.</param>
    /// <exception cref="OutOfMemoryException">As for <see cref="Despawn"/>; nothing changes.</exception>
    internal void DespawnAt(Entity entity, EntityRecord record)
    {
        // The steps that can fail come first: the walk stack grows to the subtree's depth, and the parent's move is
        // reserved before the unlink makes it.
        bool hasChildren = TryGetChildren(record, out Children list);
        if (hasChildren)
        {
            _ = DescendantWalk.Measure(this, list);
        }

        UnlinkFromParent(entity, record);
        if (hasChildren)
        {
            DescendantWalk walk = new(this, list);
            while (walk.MoveNext(out Entity descendant))
            {
                RemoveRow(descendant);
            }
        }

        RemoveRow(entity);
    }

    // Removes an alive entity's row, returning its children list to the slab, and frees its slot. Its record is read
    // here: an earlier removal or move may have moved its row.
    private void RemoveRow(Entity entity)
    {
        EntityRecord record = _entities.GetRecord((int)entity.Index);
        ReturnChildren(record);
        Archetype archetype = _archetypes[record.Archetype];
        Entity moved = archetype.SwapRemove(record.Chunk, record.Row);
        if (!moved.IsNull)
        {
            // The archetype's last row filled the hole, so its entity now lives where the despawned one did, and data
            // arrived in that chunk: every column's Changed tick moves to the current tick.
            _entities.Move((int)moved.Index, record.Chunk, record.Row);
            archetype.Chunks.GetChanged(record.Chunk).Fill(_changeTick);
        }

        _entities.Free((int)entity.Index);
    }

    /// <summary>
    /// Spawns an entity with one component: it is alive when this returns, with <paramref name="c1"/> stored in the
    /// archetype of its component set.
    /// </summary>
    /// <typeparam name="T1">The component type. Registered with <see cref="Components"/> if it isn't yet.</typeparam>
    /// <param name="c1">The component's value, copied into the entity's row. Ignored for a tag, which has no data.</param>
    /// <returns>The new entity, issued as by <see cref="Spawn()"/>.</returns>
    /// <exception cref="ArgumentException">
    /// <typeparamref name="T1"/> is new to the world and breaks a registration rule (see
    /// <see cref="ComponentRegistry.Register{T}"/>). The world is unchanged.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T1"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/>, which only
    /// <see cref="SetParent"/> and <see cref="ClearParent"/> change (in the overloads with more components, any of the
    /// types is), checked before anything is registered; or <typeparamref name="T1"/> is new and can't be registered (a
    /// stable-id conflict, or the registry is full); or the archetype is new and its row is too wide for a chunk; or
    /// every slot allowed by <see cref="WorldOptions.MaxEntities"/> is live, pending or retired; or a chunk enumeration
    /// of the world is live, which is checked first, so nothing changes. The message names the cause. No entity is
    /// spawned; a type registered or an archetype created before the failure stays, as both are permanent.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide what the spawn needs. The entity is rolled back as for <see cref="Spawn()"/>.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// The new row stamps the <c>Changed</c> and <c>Added</c> ticks of every column in its chunk with the world's
    /// current change tick. Allocates no managed memory once the type is registered and the archetype exists (the
    /// first spawn of a component set creates its archetype, which is setup work); allocator calls are as for
    /// <see cref="Spawn()"/>.
    /// </remarks>
    public Entity Spawn<T1>(in T1 c1)
        where T1 : unmanaged, IComponent
    {
        ThrowIfStructuralUnusable("EcsWorld.Spawn");
        ThrowIfHierarchy<T1>("EcsWorld.Spawn");
        Span<ComponentId> ids = stackalloc ComponentId[1];
        ids[0] = _components.Register<T1>();
        Archetype archetype = _archetypes.GetOrCreate(ids);
        Entity entity = SpawnRow(archetype, out int chunk, out int row);
        Store(archetype, chunk, row, ids[0], in c1);
        return entity;
    }

    /// <summary>
    /// Spawns an entity with two components: it is alive when this returns, with the values stored in the archetype of
    /// its component set. The order of the type arguments doesn't matter.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with <see cref="Components"/> if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type, not <typeparamref name="T1"/>. Registered if it isn't yet.</typeparam>
    /// <param name="c1">The first component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <returns>The new entity, issued as by <see cref="Spawn()"/>.</returns>
    /// <exception cref="ArgumentException">
    /// The same type is given twice, which is checked before anything else but the iteration guard, so
    /// nothing changes; or a type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>Stamps and allocates as <see cref="Spawn{T1}(in T1)"/> does.</remarks>
    public Entity Spawn<T1, T2>(in T1 c1, in T2 c2)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
    {
        ThrowIfStructuralUnusable("EcsWorld.Spawn");
        ThrowIfHierarchy<T1>("EcsWorld.Spawn");
        ThrowIfHierarchy<T2>("EcsWorld.Spawn");
        ThrowIfSameType<T1, T2>("EcsWorld.Spawn", nameof(c2));
        Span<ComponentId> ids = stackalloc ComponentId[2];
        ids[0] = _components.Register<T1>();
        ids[1] = _components.Register<T2>();
        Archetype archetype = _archetypes.GetOrCreate(ids);
        Entity entity = SpawnRow(archetype, out int chunk, out int row);
        Store(archetype, chunk, row, ids[0], in c1);
        Store(archetype, chunk, row, ids[1], in c2);
        return entity;
    }

    /// <summary>
    /// Spawns an entity with three components: it is alive when this returns, with the values stored in the archetype
    /// of its component set. The order of the type arguments doesn't matter.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with <see cref="Components"/> if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet. The three types are distinct.</typeparam>
    /// <param name="c1">The first component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c3">The third component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <returns>The new entity, issued as by <see cref="Spawn()"/>.</returns>
    /// <exception cref="ArgumentException">
    /// A type is given more than once, which is checked before anything else but the iteration guard, so
    /// nothing changes; or a type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>Stamps and allocates as <see cref="Spawn{T1}(in T1)"/> does.</remarks>
    public Entity Spawn<T1, T2, T3>(in T1 c1, in T2 c2, in T3 c3)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
    {
        ThrowIfStructuralUnusable("EcsWorld.Spawn");
        ThrowIfHierarchy<T1>("EcsWorld.Spawn");
        ThrowIfHierarchy<T2>("EcsWorld.Spawn");
        ThrowIfHierarchy<T3>("EcsWorld.Spawn");
        ThrowIfSameType<T1, T2>("EcsWorld.Spawn", nameof(c2));
        ThrowIfSameType<T1, T3>("EcsWorld.Spawn", nameof(c3));
        ThrowIfSameType<T2, T3>("EcsWorld.Spawn", nameof(c3));
        Span<ComponentId> ids = stackalloc ComponentId[3];
        ids[0] = _components.Register<T1>();
        ids[1] = _components.Register<T2>();
        ids[2] = _components.Register<T3>();
        Archetype archetype = _archetypes.GetOrCreate(ids);
        Entity entity = SpawnRow(archetype, out int chunk, out int row);
        Store(archetype, chunk, row, ids[0], in c1);
        Store(archetype, chunk, row, ids[1], in c2);
        Store(archetype, chunk, row, ids[2], in c3);
        return entity;
    }

    /// <summary>
    /// Spawns an entity with four components: it is alive when this returns, with the values stored in the archetype
    /// of its component set. The order of the type arguments doesn't matter. For more components, add them after
    /// spawning.
    /// </summary>
    /// <typeparam name="T1">The first component type. Registered with <see cref="Components"/> if it isn't yet.</typeparam>
    /// <typeparam name="T2">The second component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T3">The third component type. Registered if it isn't yet.</typeparam>
    /// <typeparam name="T4">The fourth component type. Registered if it isn't yet. The four types are distinct.</typeparam>
    /// <param name="c1">The first component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c2">The second component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c3">The third component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <param name="c4">The fourth component's value, copied into the entity's row. Ignored for a tag.</param>
    /// <returns>The new entity, issued as by <see cref="Spawn()"/>.</returns>
    /// <exception cref="ArgumentException">
    /// A type is given more than once, which is checked before anything else but the iteration guard, so
    /// nothing changes; or a type is new and breaks a registration rule, as for <see cref="Spawn{T1}(in T1)"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="Spawn{T1}(in T1)"/>.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread. Nothing changes.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>Stamps and allocates as <see cref="Spawn{T1}(in T1)"/> does.</remarks>
    public Entity Spawn<T1, T2, T3, T4>(in T1 c1, in T2 c2, in T3 c3, in T4 c4)
        where T1 : unmanaged, IComponent
        where T2 : unmanaged, IComponent
        where T3 : unmanaged, IComponent
        where T4 : unmanaged, IComponent
    {
        ThrowIfStructuralUnusable("EcsWorld.Spawn");
        ThrowIfHierarchy<T1>("EcsWorld.Spawn");
        ThrowIfHierarchy<T2>("EcsWorld.Spawn");
        ThrowIfHierarchy<T3>("EcsWorld.Spawn");
        ThrowIfHierarchy<T4>("EcsWorld.Spawn");
        ThrowIfSameType<T1, T2>("EcsWorld.Spawn", nameof(c2));
        ThrowIfSameType<T1, T3>("EcsWorld.Spawn", nameof(c3));
        ThrowIfSameType<T2, T3>("EcsWorld.Spawn", nameof(c3));
        ThrowIfSameType<T1, T4>("EcsWorld.Spawn", nameof(c4));
        ThrowIfSameType<T2, T4>("EcsWorld.Spawn", nameof(c4));
        ThrowIfSameType<T3, T4>("EcsWorld.Spawn", nameof(c4));
        Span<ComponentId> ids = stackalloc ComponentId[4];
        ids[0] = _components.Register<T1>();
        ids[1] = _components.Register<T2>();
        ids[2] = _components.Register<T3>();
        ids[3] = _components.Register<T4>();
        Archetype archetype = _archetypes.GetOrCreate(ids);
        Entity entity = SpawnRow(archetype, out int chunk, out int row);
        Store(archetype, chunk, row, ids[0], in c1);
        Store(archetype, chunk, row, ids[1], in c2);
        Store(archetype, chunk, row, ids[2], in c3);
        Store(archetype, chunk, row, ids[3], in c4);
        return entity;
    }

    /// <summary>Returns whether <paramref name="entity"/> has a <typeparamref name="T"/> component, data or tag.</summary>
    /// <typeparam name="T">The component type. Not registered by this call.</typeparam>
    /// <param name="entity">An alive entity of this world.</param>
    /// <returns>
    /// <see langword="true"/> if the entity's archetype holds <typeparamref name="T"/>; <see langword="false"/> if it
    /// doesn't, including when <typeparamref name="T"/> isn't registered with this world.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="entity"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException"><paramref name="entity"/> is pending: reserved and not placed yet.</exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>Allocates nothing and stamps nothing: one mask test after the entity check.</remarks>
    public bool Has<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("EcsWorld.Has");
        _accessGuard.ThrowIfCannotRead<T>(_components, "EcsWorld.Has");
        EntityRecord record = _entities.Validate(entity);
        return _components.TryGetId<T>(out ComponentId id) && _archetypes[record.Archetype].Signature.Contains(id.Index);
    }

    /// <summary>Returns a read-only reference to <paramref name="entity"/>'s <typeparamref name="T"/> value, in its chunk.</summary>
    /// <typeparam name="T">A data component type (not a tag) that the entity has.</typeparam>
    /// <param name="entity">An alive entity of this world.</param>
    /// <returns>
    /// A reference to the value in the entity's row. It is valid until the next structural change to the world (a
    /// spawn, a despawn, or adding or removing a component), which may move rows; reading through it after that is
    /// undefined.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="entity"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="entity"/> is pending; or it doesn't have <typeparamref name="T"/> (including when the type isn't
    /// registered with this world); or <typeparamref name="T"/> is a tag, which has no data. The message names the
    /// entity and the component.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// Doesn't stamp the component's <c>Changed</c> tick: change filters never see a read. Allocates nothing, except
    /// the exception when it throws.
    /// </remarks>
    public ref readonly T Get<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("EcsWorld.Get");
        _accessGuard.ThrowIfCannotRead<T>(_components, "EcsWorld.Get");
        EntityRecord record = _entities.Validate(entity);
        Archetype archetype = _archetypes[record.Archetype];
        int column = ColumnFor<T>(entity, archetype, "EcsWorld.Get");
        if (column == MissingColumn)
        {
            throw MissingComponent<T>(entity);
        }

        return ref ValueAt<T>(archetype, record.Chunk, record.Row, column);
    }

    /// <summary>
    /// Returns a writable reference to <paramref name="entity"/>'s <typeparamref name="T"/> value, in its chunk, and
    /// stamps <typeparamref name="T"/>'s <c>Changed</c> tick in that chunk.
    /// </summary>
    /// <typeparam name="T">A data component type (not a tag) that the entity has.</typeparam>
    /// <param name="entity">An alive entity of this world.</param>
    /// <returns>
    /// A reference to the value in the entity's row. It is valid until the next structural change to the world (a
    /// spawn, a despawn, or adding or removing a component), which may move rows; using it after that is undefined.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="entity"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <typeparamref name="T"/> is <see cref="Hierarchy.Parent"/> or <see cref="Hierarchy.Children"/>, which only
    /// <see cref="SetParent"/> and <see cref="ClearParent"/> change, checked before the entity; or
    /// <paramref name="entity"/> is pending; or it doesn't have <typeparamref name="T"/> (including when the type isn't
    /// registered with this world); or <typeparamref name="T"/> is a tag, which has no data. The message names the
    /// entity and the component. Nothing is stamped.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// The stamp is the world's current change tick, set on the call, whether or not the value is then changed, and it
    /// covers the whole chunk: change filters see the chunk, and consumers re-check its rows. Use
    /// <see cref="Get{T}"/> to read without stamping. Allocates nothing, except the exception when it throws.
    /// </remarks>
    public ref T Write<T>(Entity entity)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("EcsWorld.Write");
        _accessGuard.ThrowIfCannotWrite<T>(_components, "EcsWorld.Write");
        ThrowIfHierarchy<T>("EcsWorld.Write");
        EntityRecord record = _entities.Validate(entity);
        Archetype archetype = _archetypes[record.Archetype];
        int column = ColumnFor<T>(entity, archetype, "EcsWorld.Write");
        if (column == MissingColumn)
        {
            throw MissingComponent<T>(entity);
        }

        archetype.Chunks.GetChanged(record.Chunk)[column] = _changeTick;
        return ref ValueAt<T>(archetype, record.Chunk, record.Row, column);
    }

    /// <summary>Copies <paramref name="entity"/>'s <typeparamref name="T"/> value, if it has one.</summary>
    /// <typeparam name="T">A data component type (not a tag).</typeparam>
    /// <param name="entity">An alive entity of this world.</param>
    /// <param name="value">The value if the entity has <typeparamref name="T"/>; otherwise <c>default</c>.</param>
    /// <returns>
    /// <see langword="true"/> if the entity has <typeparamref name="T"/>; <see langword="false"/> if it doesn't,
    /// including when the type isn't registered with this world.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="entity"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="entity"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="entity"/> is pending; or <typeparamref name="T"/> is a tag, which has no data (use
    /// <see cref="Has{T}"/>). The message names the entity and the component.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>Doesn't stamp, and allocates nothing, except the exception when it throws.</remarks>
    public bool TryGet<T>(Entity entity, out T value)
        where T : unmanaged, IComponent
    {
        ThrowIfUnusable("EcsWorld.TryGet");
        _accessGuard.ThrowIfCannotRead<T>(_components, "EcsWorld.TryGet");
        EntityRecord record = _entities.Validate(entity);
        Archetype archetype = _archetypes[record.Archetype];
        int column = ColumnFor<T>(entity, archetype, "EcsWorld.TryGet");
        if (column == MissingColumn)
        {
            value = default;
            return false;
        }

        value = ValueAt<T>(archetype, record.Chunk, record.Row, column);
        return true;
    }

    /// <summary>
    /// Takes an entity slot, appends its row to <paramref name="archetype"/>, places it, and stamps the chunk's
    /// <c>Changed</c> and <c>Added</c> ticks. The row's column values are uninitialised: the caller writes them before
    /// returning to its own caller.
    /// </summary>
    /// <param name="archetype">The archetype the entity is stored in.</param>
    /// <param name="chunk">The new row's chunk.</param>
    /// <param name="row">The new row within the chunk.</param>
    /// <returns>The new, alive entity.</returns>
    /// <exception cref="InvalidOperationException">No entity slot is left. Nothing changes.</exception>
    /// <exception cref="OutOfMemoryException">
    /// Growing the entity table failed: that happens before a slot is taken, so nothing changed. Or the row's new chunk
    /// (its block or the grown chunk arrays) failed: the entity is rolled back with
    /// <see cref="EntityTable.CancelPending"/>, which advances the slot's generation and queues it for reuse.
    /// </exception>
    private Entity SpawnRow(Archetype archetype, out int chunk, out int row)
    {
        // Leaves the table unchanged when it throws.
        Entity entity = _entities.Allocate();
        PlaceRow(entity, archetype, out chunk, out row);
        return entity;
    }

    /// <summary>
    /// Places a pending entity reserved by a command buffer: in the archetype of <paramref name="ids"/>, which is
    /// looked up or created now, with each value copied from <paramref name="values"/>.
    /// </summary>
    /// <param name="entity">The pending entity.</param>
    /// <param name="ids">The components, distinct and registered here.</param>
    /// <param name="values">The address of each component's value bytes, unaligned; ignored for a tag.</param>
    /// <exception cref="InvalidOperationException">
    /// The archetype is new and its row is too wide for a chunk. The entity stays pending.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The row's new chunk failed: the entity is released as <see cref="SpawnRow"/> releases a slot, so it is stale.
    /// </exception>
    internal unsafe void PlacePending(Entity entity, ReadOnlySpan<ComponentId> ids, ReadOnlySpan<nint> values)
    {
        Archetype archetype = _archetypes.GetOrCreate(ids);
        PlaceRow(entity, archetype, out int chunk, out int row);
        for (int i = 0; i < ids.Length; i++)
        {
            int column = ColumnOf(archetype, ids[i]);
            if (column >= 0)
            {
                CopyValue(archetype, chunk, row, column, (byte*)values[i]);
            }
        }
    }

    /// <summary>
    /// Appends a pending entity's row to <paramref name="archetype"/>, places it, and stamps the chunk's
    /// <c>Changed</c> and <c>Added</c> ticks: the step every spawn shares, direct or played back. The row's column
    /// values are uninitialised: the caller writes them before returning to its own caller.
    /// </summary>
    /// <exception cref="OutOfMemoryException">
    /// The row's new chunk (its block or the grown chunk arrays) failed: the entity is rolled back with
    /// <see cref="EntityTable.CancelPending"/>, which advances the slot's generation and queues it for reuse.
    /// </exception>
    private void PlaceRow(Entity entity, Archetype archetype, out int chunk, out int row)
    {
        try
        {
            // Leaves the archetype unchanged when it throws.
            (chunk, row) = archetype.AppendRow(entity, _changeTick);
        }
        catch
        {
            // The rollback the entity table prescribes for a step after Allocate that fails: the slot is released, not
            // left pending for good.
            _entities.CancelPending(entity);
            throw;
        }

        _entities.Place((int)entity.Index, archetype.Index, chunk, row);

        // Data arrived in the chunk: every column's Changed and Added ticks move to the current tick.
        archetype.Chunks.GetChanged(chunk).Fill(_changeTick);
        archetype.Chunks.GetAdded(chunk).Fill(_changeTick);
    }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> if <typeparamref name="TFirst"/> and <typeparamref name="TSecond"/> are
    /// the same type: the check of every spawn with several components, the world's and a command buffer's. Value
    /// types, so the comparison is a constant the JIT folds away.
    /// </summary>
    /// <param name="apiName">The spawn member, for the message.</param>
    /// <param name="paramName">The parameter of the repeated type.</param>
    internal static void ThrowIfSameType<TFirst, TSecond>(string apiName, string paramName)
        where TFirst : unmanaged, IComponent
        where TSecond : unmanaged, IComponent
    {
        if (typeof(TFirst) == typeof(TSecond))
        {
            throw new ArgumentException(
                $"{apiName} was given component {TFirst.Info.FullName} more than once; each component type can appear once per spawn.",
                paramName);
        }
    }

    /// <summary>Copies a spawned component's value into its column of the row; a tag has no column and stores nothing.</summary>
    private static void Store<T>(Archetype archetype, int chunk, int row, ComponentId id, in T value)
        where T : unmanaged
    {
        int column = ColumnOf(archetype, id);
        if (column >= 0)
        {
            ValueAt<T>(archetype, chunk, row, column) = value;
        }
    }

    /// <summary>
    /// The column of the component with <paramref name="id"/> in <paramref name="archetype"/>'s chunks:
    /// <see cref="TagColumn"/> for a tag it has, <see cref="MissingColumn"/> if it lacks the component.
    /// </summary>
    private static int ColumnOf(Archetype archetype, ComponentId id)
    {
        int typeIndex = archetype.Signature.Ids.BinarySearch(id.Index);
        return typeIndex < 0 ? MissingColumn : archetype.Layout.ColumnOf(typeIndex);
    }

    /// <summary>
    /// A reference to the value in <paramref name="column"/> of a row. The column must hold <typeparamref name="T"/>
    /// and the row must be live.
    /// </summary>
    private static unsafe ref T ValueAt<T>(Archetype archetype, int chunk, int row, int column)
        where T : unmanaged
    {
        // Sound: the callers pass the column of T in this archetype's layout, whose values are sizeof(T) bytes each
        // (the registry takes the size from T itself), so AddressOf's conditions hold. The column offset is aligned to
        // at least T's alignment and the block to 64 bytes, so the reference is aligned.
        return ref Unsafe.AsRef<T>(AddressOf(archetype, chunk, row, column, sizeof(T)));
    }

    /// <summary>
    /// Copies a component's value bytes into <paramref name="column"/> of a row: the untyped write of a played-back
    /// command, as many bytes as the column's values have.
    /// </summary>
    private static unsafe void CopyValue(Archetype archetype, int chunk, int row, int column, byte* value)
    {
        int size = archetype.Layout.Columns[column].Size;

        // Sound: the destination is the row's value in the column (AddressOf), size bytes long. The source is a command
        // record's copy of a value of the same type, size bytes long and possibly unaligned, in a separate block.
        Unsafe.CopyBlockUnaligned(AddressOf(archetype, chunk, row, column, size), value, (uint)size);
    }

    /// <summary>
    /// The address of the value in <paramref name="column"/> of a row, whose values are <paramref name="size"/> bytes
    /// each. The row must be live: the entity's record, or the row just appended.
    /// </summary>
    private static unsafe byte* AddressOf(Archetype archetype, int chunk, int row, int column, int size)
    {
        // Sound: the column holds Layout.Capacity values of size bytes from its offset, and row < Capacity, so the value
        // lies inside the chunk's block.
        return archetype.Chunks.GetData(chunk) + archetype.Layout.ColumnOffsets[column] + ((nint)row * size);
    }

    /// <summary>
    /// The column of <typeparamref name="T"/> in <paramref name="archetype"/>, or <see cref="MissingColumn"/> when the
    /// archetype lacks it or the type isn't registered here; throws if <typeparamref name="T"/> is a tag.
    /// </summary>
    private int ColumnFor<T>(Entity entity, Archetype archetype, string apiName)
        where T : unmanaged, IComponent
    {
        if (!_components.TryGetId<T>(out ComponentId id))
        {
            // Not registered here, so the entity can't have it. A tag is still misuse: data access to it never works.
            return T.Info.IsTag ? throw TagAccess<T>(entity, apiName) : MissingColumn;
        }

        int column = ColumnOf(archetype, id);
        if (column == TagColumn || (column == MissingColumn && _components.GetComponentType(id).Info.IsTag))
        {
            throw TagAccess<T>(entity, apiName);
        }

        return column;
    }

    private static InvalidOperationException MissingComponent<T>(Entity entity)
        where T : unmanaged, IComponent =>
        new($"{entity} doesn't have component {T.Info.FullName}.");

    private static InvalidOperationException TagAccess<T>(Entity entity, string apiName)
        where T : unmanaged, IComponent =>
        new($"Component {T.Info.FullName} is a tag, which has no data, so {apiName} can't access it on {entity}; use EcsWorld.Has to test for it.");
}
