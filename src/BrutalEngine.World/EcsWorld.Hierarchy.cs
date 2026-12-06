using System;
using BrutalEngine.Core;
using BrutalEngine.World.Hierarchy;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World;

// The hierarchy: SetParent, ClearParent and GetChildren keep each child's Parent and its parent's children list in step
// (docs/design/world.md, section 8).
public sealed partial class EcsWorld
{
    // Ints per frame of the depth walk: a children list's start, its count, and the next entry to visit.
    private const int WalkFrameInts = 3;

    /// <summary>The world's children lists, which the world owns and frees in <see cref="Dispose"/>.</summary>
    internal ChildrenSlab ChildrenSlab => _childrenSlab;

    /// <summary>
    /// Makes <paramref name="parent"/> the parent of <paramref name="child"/>: the child gets a <see cref="Parent"/>
    /// naming it and joins the end of the parent's children list, leaving its previous parent's list if it had one.
    /// </summary>
    /// <param name="child">An alive entity of this world.</param>
    /// <param name="parent">An alive entity of this world, other than <paramref name="child"/> and its descendants.</param>
    /// <exception cref="ArgumentException">
    /// <paramref name="child"/> or <paramref name="parent"/> is <see cref="Entity.Null"/>; the parameter name says which.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="child"/> or <paramref name="parent"/> is stale: despawned, its slot retired, or its index outside
    /// this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="child"/> or <paramref name="parent"/> is pending; or <paramref name="parent"/> is
    /// <paramref name="child"/> or one of its descendants (a cycle); or <paramref name="child"/> or one of its
    /// descendants would end deeper than <see cref="WorldOptions.MaxHierarchyDepth"/>; the message says which. Or
    /// <see cref="Parent"/> or <see cref="Children"/> can't be registered (the registry is full), or a target archetype
    /// is new and its row is too wide for a chunk; or a chunk enumeration of the world is live, or the running system
    /// isn't exclusive, which are checked first.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide what the change needs: a grown children slab or walk stack, a chunk for an entity
    /// that moves, grown chunk arrays or an edge table. Nothing changes, but for the types registered, the archetypes
    /// created, the chunks pooled and the slab slots carved on the way, which stay for reuse.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// <b>Order of checks:</b> the owner thread and disposal, the live enumeration and the running system, then
    /// <paramref name="child"/>, then <paramref name="parent"/>, then the cycle and depth checks, all before anything
    /// changes. An entity's depth is its number of ancestors: a root is at depth 0, its children at depth 1. The cycle
    /// check walks up from <paramref name="parent"/>, so it takes at most <see cref="WorldOptions.MaxHierarchyDepth"/>
    /// steps; the depth check then walks the child's descendants.
    /// </para>
    /// <para>
    /// <b>The change.</b> When <paramref name="parent"/> is already the child's parent, nothing changes. Otherwise the
    /// child is appended to the parent's list, and removed from its previous parent's list with the order of the rest
    /// kept. A parent gains <see cref="Children"/> with its first child, and a previous parent loses it with its last
    /// child; the child gains <see cref="Parent"/> if it had none. Each of those is a move, stamped as
    /// <c>Add</c> and <c>Remove</c> stamp. A <see cref="Parent"/> or <see cref="Children"/> that stays has its
    /// <c>Changed</c> tick stamped where it is. Spans from <see cref="GetChildren"/> are invalidated, as by any
    /// structural change.
    /// </para>
    /// <para>
    /// Allocates no managed memory once both types are registered and the archetypes the moves land in exist. Makes an
    /// allocator call when it creates one of those archetypes, when a list outgrows the capacity classes the slab has
    /// free, when the walk stack grows, or as <c>Add</c> does for a move (a chunk, chunk arrays, an edge); a hierarchy
    /// that keeps its sizes makes none.
    /// </para>
    /// </remarks>
    public void SetParent(Entity child, Entity parent)
    {
        ThrowIfStructuralUnusable("EcsWorld.SetParent");
        EntityRecord childRecord = ValidateArgument(child, nameof(child));
        EntityRecord parentRecord = ValidateArgument(parent, nameof(parent));
        SetParentAt(child, childRecord, parent, parentRecord, "EcsWorld.SetParent");
    }

    /// <summary>
    /// <see cref="SetParent"/> after its argument checks: the cycle and depth checks, then the change. A command
    /// buffer's playback calls it after checking that both entities are alive.
    /// </summary>
    /// <param name="child">The child, alive.</param>
    /// <param name="childRecord">Its record, just read.</param>
    /// <param name="parent">The parent, alive.</param>
    /// <param name="parentRecord">Its record, just read.</param>
    /// <param name="apiName">The member, for the messages.</param>
    /// <exception cref="InvalidOperationException">A cycle or too deep, as for <see cref="SetParent"/>; nothing changes.</exception>
    /// <exception cref="OutOfMemoryException">As for <see cref="SetParent"/>; nothing changes.</exception>
    internal void SetParentAt(Entity child, EntityRecord childRecord, Entity parent, EntityRecord parentRecord, string apiName)
    {
        if (child == parent)
        {
            throw new InvalidOperationException($"{apiName}: {child} can't be its own parent.");
        }

        Entity previous = ParentOf(childRecord);
        if (previous == parent)
        {
            return;
        }

        int parentDepth = ParentDepth(child, parent, apiName);
        ThrowIfSubtreeTooDeep(child, parent, _maxHierarchyDepth - parentDepth - 1, apiName);

        // From here on, only allocations can fail, and each comes before the first visible change.
        ComponentId parentId = _components.Register<Parent>();
        ComponentId childrenId = _components.Register<Children>();
        Archetype parentArchetype = _archetypes[parentRecord.Archetype];
        Archetype childArchetype = _archetypes[childRecord.Archetype];
        bool hadChildren = TryGetChildren(parentRecord, out Children list);
        bool leaving = TryGetLocationWithChildren(previous, out EntityRecord previousRecord, out Children previousList);
        Archetype? parentTarget = hadChildren ? null : parentArchetype.WithAdded(childrenId);
        Archetype? childTarget = childArchetype.Signature.Contains(parentId.Index) ? null : childArchetype.WithAdded(parentId);
        Archetype? previousTarget = leaving && previousList.Count == 1
            ? _archetypes[previousRecord.Archetype].WithRemoved(childrenId)
            : null;

        int sizeClass = hadChildren ? list.SizeClass : 0;
        int start = -1;
        if (!hadChildren || list.Count == 1 << list.SizeClass)
        {
            sizeClass = hadChildren ? sizeClass + 1 : 0;
            start = _childrenSlab.Rent(sizeClass);
        }

        try
        {
            ReserveRows(parentTarget, childTarget, previousTarget);
        }
        catch
        {
            if (start >= 0)
            {
                _childrenSlab.Return(start, sizeClass);
            }

            throw;
        }

        if (start < 0)
        {
            start = list.Start;
        }
        else if (hadChildren)
        {
            _childrenSlab.Range(list.Start, list.Count).CopyTo(_childrenSlab.Range(start, list.Count));
            _childrenSlab.Return(list.Start, list.SizeClass);
        }

        int count = hadChildren ? list.Count + 1 : 1;
        _childrenSlab.Range(start, count)[^1] = child;
        WriteHierarchyComponent(parent, childrenId, new Children(start, count, sizeClass));
        WriteHierarchyComponent(child, parentId, new Parent(parent));
        if (leaving)
        {
            RemoveChild(previous, child, childrenId);
        }
    }

    /// <summary>
    /// Removes <paramref name="child"/> from the hierarchy's relationship with its parent: the child loses its
    /// <see cref="Parent"/> and leaves the parent's children list. Does nothing if the child has no parent.
    /// </summary>
    /// <param name="child">An alive entity of this world.</param>
    /// <exception cref="ArgumentException"><paramref name="child"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="child"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="child"/> is pending; or a chunk enumeration of the world is live, or the running system isn't
    /// exclusive, which are checked first.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide a chunk for an entity that moves, grown chunk arrays or an edge table. Nothing
    /// changes, but for the archetypes created and the chunks pooled on the way, which stay.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// <para>
    /// The checks run in the order <see cref="SetParent"/> documents, before anything changes. The child moves to the
    /// archetype without <see cref="Parent"/>, and its parent's list keeps the order of the rest; a parent left with
    /// no children loses <see cref="Children"/> (a move), otherwise its <see cref="Children"/> has its <c>Changed</c>
    /// tick stamped where it is. The child keeps its own children. Spans from <see cref="GetChildren"/> are
    /// invalidated, as by any structural change.
    /// </para>
    /// <para>
    /// Allocates no managed memory once the target archetypes exist. Makes an allocator call when it creates one of
    /// them, or as <c>Remove</c> does for a move (a chunk, chunk arrays, an edge).
    /// </para>
    /// </remarks>
    public void ClearParent(Entity child)
    {
        ThrowIfStructuralUnusable("EcsWorld.ClearParent");
        ClearParentAt(child, ValidateArgument(child, nameof(child)));
    }

    /// <summary>
    /// <see cref="ClearParent"/> after its argument check. A command buffer's playback calls it after checking that the
    /// child is alive.
    /// </summary>
    /// <param name="child">The child, alive.</param>
    /// <param name="childRecord">Its record, just read.</param>
    /// <exception cref="OutOfMemoryException">As for <see cref="ClearParent"/>; nothing changes.</exception>
    internal void ClearParentAt(Entity child, EntityRecord childRecord)
    {
        Entity previous = ParentOf(childRecord);
        if (previous.IsNull)
        {
            return;
        }

        // Both are registered: the child has a Parent, which only SetParent gives, after registering both.
        _ = _components.TryGetId<Parent>(out ComponentId parentId);
        _ = _components.TryGetId<Children>(out ComponentId childrenId);
        bool leaving = TryGetLocationWithChildren(previous, out EntityRecord previousRecord, out Children previousList);
        Archetype childTarget = _archetypes[childRecord.Archetype].WithRemoved(parentId);
        Archetype? previousTarget = leaving && previousList.Count == 1
            ? _archetypes[previousRecord.Archetype].WithRemoved(childrenId)
            : null;
        ReserveRows(childTarget, previousTarget, null);
        if (leaving)
        {
            RemoveChild(previous, child, childrenId);
        }

        _ = RemoveById(child, _entities.GetRecord((int)child.Index), parentId);
    }

    /// <summary>Returns <paramref name="parent"/>'s children, in the order they were parented to it.</summary>
    /// <param name="parent">An alive entity of this world.</param>
    /// <returns>
    /// The children, empty if the entity has none. The span reads the world's children slab: it is invalidated by any
    /// structural change, so read it before the next one.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is <see cref="Entity.Null"/>.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="parent"/> is stale: despawned, its slot retired, or its index outside this world's table.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="parent"/> is pending; or the running system didn't declare read access to
    /// <see cref="Children"/>, which is checked before the entity, and the message names the system.
    /// </exception>
    /// <exception cref="WrongThreadException">Called on a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    /// <remarks>
    /// A read of <see cref="Children"/>: inside a running system it needs read access to it, declared with
    /// <c>Reads&lt;Children&gt;()</c> or a query term that reads it. Stamps nothing. Allocates nothing.
    /// </remarks>
    public ReadOnlySpan<Entity> GetChildren(Entity parent)
    {
        ThrowIfUnusable("EcsWorld.GetChildren");
        _accessGuard.ThrowIfCannotRead<Children>(_components, "EcsWorld.GetChildren");
        EntityRecord record = ValidateArgument(parent, nameof(parent));
        return TryGetChildren(record, out Children list) ? _childrenSlab.Range(list.Start, list.Count) : default;
    }

    /// <summary>
    /// Whether <paramref name="component"/> is the world's <see cref="Parent"/> or <see cref="Children"/>: the query
    /// builder's check of write terms at <c>Build</c>.
    /// </summary>
    /// <param name="component">A component id index of this world.</param>
    /// <returns><see langword="true"/> for either hierarchy component.</returns>
    internal bool IsHierarchyComponent(int component) =>
        IsParentComponent(component)
        || (_components.TryGetId<Children>(out ComponentId children) && children.Index == component);

    /// <summary>
    /// Whether <paramref name="component"/> is the world's <see cref="Parent"/>: how playback tells a buffered
    /// <c>SetParent</c> or <c>ClearParent</c> from a set or a remove.
    /// </summary>
    /// <param name="component">A component id index of this world.</param>
    /// <returns><see langword="true"/> for <see cref="Parent"/>.</returns>
    internal bool IsParentComponent(int component) =>
        _components.TryGetId<Parent>(out ComponentId parent) && parent.Index == component;

    /// <summary>
    /// Whether an alive entity has a <see cref="Parent"/> or <see cref="Children"/>, so its despawn unlinks it or walks
    /// its descendants.
    /// </summary>
    /// <param name="record">The entity's record.</param>
    /// <returns><see langword="true"/> if its archetype holds either hierarchy component.</returns>
    internal bool InHierarchy(EntityRecord record)
    {
        Archetype archetype = _archetypes[record.Archetype];
        return (_components.TryGetId<Parent>(out ComponentId parent) && archetype.Signature.Contains(parent.Index))
            || (_components.TryGetId<Children>(out ComponentId children) && archetype.Signature.Contains(children.Index));
    }

    /// <summary>
    /// Takes an alive entity that is about to be despawned out of its parent's children list, keeping the order of the
    /// rest. A parent left with no children loses <see cref="Children"/> (a move); otherwise its <see cref="Children"/>
    /// has its <c>Changed</c> tick stamped where it is. Does nothing for an entity without a parent.
    /// </summary>
    /// <param name="entity">The entity, alive.</param>
    /// <param name="record">Its record, just read.</param>
    /// <exception cref="OutOfMemoryException">
    /// The parent's move can't be reserved (a chunk, chunk arrays or an edge table). Nothing changes, but for an
    /// archetype created and the chunks pooled on the way, which stay.
    /// </exception>
    internal void UnlinkFromParent(Entity entity, EntityRecord record)
    {
        Entity parent = ParentOf(record);
        if (!TryGetLocationWithChildren(parent, out EntityRecord parentRecord, out Children list))
        {
            return;
        }

        _ = _components.TryGetId<Children>(out ComponentId childrenId);
        if (list.Count == 1)
        {
            ReserveRows(_archetypes[parentRecord.Archetype].WithRemoved(childrenId), null, null);
        }

        RemoveChild(parent, entity, childrenId);
    }

    /// <summary>Whether <see cref="UnlinkFromParent"/> would move the entity's parent: the entity is its only child.</summary>
    /// <param name="record">The entity's record.</param>
    /// <returns><see langword="true"/> if the parent would lose <see cref="Children"/>.</returns>
    internal bool UnlinkMovesParent(EntityRecord record) =>
        TryGetLocationWithChildren(ParentOf(record), out _, out Children list) && list.Count == 1;

    /// <summary>Returns an entity's children list to the slab, if it has one: part of removing the entity's row.</summary>
    /// <param name="record">The record of an alive entity whose row is about to be removed.</param>
    internal void ReturnChildren(EntityRecord record)
    {
        if (TryGetChildren(record, out Children list))
        {
            _childrenSlab.Return(list.Start, list.SizeClass);
        }
    }

    /// <summary>
    /// Throws for <see cref="Parent"/> and <see cref="Children"/>, which only the hierarchy members change: the check of
    /// every direct add, set, remove, write and typed spawn, and of <see cref="SystemBuilder.Writes{T}"/>. Value types,
    /// so the comparison is a constant the JIT folds away.
    /// </summary>
    /// <typeparam name="T">The component type.</typeparam>
    /// <param name="apiName">
    /// The member, for the message, which points a <c>CommandBuffer.</c> member's caller at the buffer's
    /// <c>SetParent</c> and <c>ClearParent</c>, and any other caller at the world's.
    /// </param>
    /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is a hierarchy component.</exception>
    internal static void ThrowIfHierarchy<T>(string apiName)
        where T : unmanaged, IComponent
    {
        if (typeof(T) == typeof(Parent) || typeof(T) == typeof(Children))
        {
            throw new InvalidOperationException(
                $"{apiName}<{T.Info.FullName}>: the hierarchy components are engine-managed; change them with {Advised(apiName)}.SetParent and {Advised(apiName)}.ClearParent.");
        }
    }

    // The type whose SetParent and ClearParent a refused caller should use instead: the command buffer's for its own members.
    private static string Advised(string apiName) =>
        apiName.StartsWith("CommandBuffer.", StringComparison.Ordinal) ? "CommandBuffer" : "EcsWorld";

    // Validate, with the argument's own name in the exception for Entity.Null.
    private EntityRecord ValidateArgument(Entity entity, string paramName)
    {
        if (entity.IsNull)
        {
            throw new ArgumentException("Entity.Null doesn't refer to an entity.", paramName);
        }

        return _entities.Validate(entity);
    }

    // The parent a Parent component names, or Entity.Null when the entity has none.
    private Entity ParentOf(EntityRecord record)
    {
        Archetype archetype = _archetypes[record.Archetype];
        return _components.TryGetId<Parent>(out ComponentId id) && archetype.Signature.Contains(id.Index)
            ? ValueAt<Parent>(archetype, record.Chunk, record.Row, ColumnOf(archetype, id)).Value
            : Entity.Null;
    }

    /// <summary>Reads an alive entity's children list, when its archetype holds <see cref="Children"/>.</summary>
    /// <param name="record">The entity's record.</param>
    /// <param name="list">The list, or <c>default</c> when the entity has no children.</param>
    /// <returns><see langword="true"/> if the entity has children.</returns>
    internal bool TryGetChildren(EntityRecord record, out Children list)
    {
        Archetype archetype = _archetypes[record.Archetype];
        if (_components.TryGetId<Children>(out ComponentId id) && archetype.Signature.Contains(id.Index))
        {
            list = ValueAt<Children>(archetype, record.Chunk, record.Row, ColumnOf(archetype, id));
            return true;
        }

        list = default;
        return false;
    }

    /// <summary>
    /// Whether <paramref name="entity"/> is alive and has children; a dead parent or child is a leaf to the walks.
    /// </summary>
    /// <param name="entity">Any entity value.</param>
    /// <param name="record">The entity's record if it is alive, otherwise <c>default</c>.</param>
    /// <param name="list">Its children list, or <c>default</c>.</param>
    /// <returns><see langword="true"/> if the entity is alive and has children.</returns>
    internal bool TryGetLocationWithChildren(Entity entity, out EntityRecord record, out Children list)
    {
        if (_entities.TryGetLocation(entity, out record))
        {
            return TryGetChildren(record, out list);
        }

        list = default;
        return false;
    }

    // Walks up from parent and returns its depth (its number of alive ancestors), after checking that child isn't one
    // of them and that the child would be no deeper than MaxHierarchyDepth. Ancestors are within MaxHierarchyDepth
    // steps, and the walk stops one step past the limit at the latest.
    private int ParentDepth(Entity child, Entity parent, string apiName)
    {
        Entity node = parent;
        for (int depth = 0; ; depth++)
        {
            _ = _entities.TryGetLocation(node, out EntityRecord record);
            Entity up = ParentOf(record);
            if (up.IsNull || !_entities.IsAlive(up))
            {
                return depth;
            }

            if (up == child)
            {
                throw new InvalidOperationException(
                    $"{apiName}: {parent} is a descendant of {child}, so parenting {child} to it would make a cycle.");
            }

            // up exists, so parent is at depth + 1 at least, and the child would be at depth + 2.
            if (depth + 2 > _maxHierarchyDepth)
            {
                throw TooDeep(child, parent, apiName);
            }

            node = up;
        }
    }

    // Walks child's descendants depth first and throws when one lies more than levels below it.
    private void ThrowIfSubtreeTooDeep(Entity child, Entity parent, int levels, string apiName)
    {
        if (!TryGetLocationWithChildren(child, out _, out Children list))
        {
            return;
        }

        if (levels < 1)
        {
            throw TooDeep(child, parent, apiName);
        }

        // Frame k holds a list at level k + 1 below the child.
        Span<int> stack = _childrenSlab.EnsureWalk(WalkFrameInts);
        int top = 0;
        stack[0] = list.Start;
        stack[1] = list.Count;
        stack[2] = 0;
        while (top >= 0)
        {
            int frame = top * WalkFrameInts;
            if (stack[frame + 2] == stack[frame + 1])
            {
                top--;
                continue;
            }

            Entity next = _childrenSlab.Range(stack[frame], stack[frame + 1])[stack[frame + 2]++];
            if (!TryGetLocationWithChildren(next, out _, out Children below))
            {
                continue;
            }

            // below's entries are at level top + 2.
            if (top + 2 > levels)
            {
                throw TooDeep(child, parent, apiName);
            }

            top++;
            stack = _childrenSlab.EnsureWalk((top + 1) * WalkFrameInts);
            frame = top * WalkFrameInts;
            stack[frame] = below.Start;
            stack[frame + 1] = below.Count;
            stack[frame + 2] = 0;
        }
    }

    private InvalidOperationException TooDeep(Entity child, Entity parent, string apiName) => new(
        $"{apiName}: parenting {child} to {parent} would put {child} or one of its descendants deeper than WorldOptions.MaxHierarchyDepth ({_maxHierarchyDepth}).");

    // Removes child from an alive owner's list, keeping the order of the rest; the owner loses Children with its last
    // child. Its move can't fail: ReserveRows ran for it.
    private void RemoveChild(Entity owner, Entity child, ComponentId childrenId)
    {
        EntityRecord record = _entities.GetRecord((int)owner.Index);
        _ = TryGetChildren(record, out Children list);
        if (list.Count == 1)
        {
            _childrenSlab.Return(list.Start, list.SizeClass);
            _ = RemoveById(owner, record, childrenId);
            return;
        }

        Span<Entity> entries = _childrenSlab.Range(list.Start, list.Count);
        int at = entries.IndexOf(child);
        entries[(at + 1)..].CopyTo(entries[at..]);
        WriteHierarchyComponent(owner, childrenId, new Children(list.Start, list.Count - 1, list.SizeClass));
    }

    // Replaces an engine component in place, stamping its Changed tick, or adds it by a move as Add does.
    private void WriteHierarchyComponent<T>(Entity entity, ComponentId id, in T value)
        where T : unmanaged, IComponent
    {
        EntityRecord record = _entities.GetRecord((int)entity.Index);
        Archetype source = _archetypes[record.Archetype];
        if (source.Signature.Contains(id.Index))
        {
            ValueAt<T>(source, record.Chunk, record.Row, StampReplaced(source, record.Chunk, id)) = value;
            return;
        }

        (Archetype target, int chunk, int row, int column) = MoveAdding(entity, record, source, id);
        ValueAt<T>(target, chunk, row, column) = value;
    }

    // Makes sure the moves into the given archetypes (one row each; null for none) can append their rows without an
    // allocator call, so the moves that follow can't fail: adds the chunks those rows would need, which grows the chunk
    // arrays and fills the pool, then removes them again, returning their blocks to the pool. When it throws, the
    // chunks added so far are removed and nothing else has changed. The callers never pass a third equal to first or
    // second (a previous parent's target lacks the Children the parent's target has, and a child with a previous parent
    // has Parent and no target), so the Same terms for third are 0; they keep the reservation right for any arguments.
    private void ReserveRows(Archetype? first, Archetype? second, Archetype? third)
    {
        int addedFirst = 0;
        int addedSecond = 0;
        int addedThird = 0;
        try
        {
            AddChunks(first, 1 + Same(second, first) + Same(third, first), ref addedFirst);
            if (second != first)
            {
                AddChunks(second, 1 + Same(third, second), ref addedSecond);
            }

            if (third != first && third != second)
            {
                AddChunks(third, 1, ref addedThird);
            }
        }
        finally
        {
            RemoveChunks(first, addedFirst);
            RemoveChunks(second, addedSecond);
            RemoveChunks(third, addedThird);
        }
    }

    private static int Same(Archetype? candidate, Archetype? target) => candidate is not null && candidate == target ? 1 : 0;

    private void AddChunks(Archetype? target, int rows, ref int added)
    {
        if (target is null)
        {
            return;
        }

        int last = target.Chunks.ChunkCount - 1;
        int room = last < 0 ? 0 : target.Layout.Capacity - target.Chunks.GetCount(last);
        for (; room < rows; room += target.Layout.Capacity)
        {
            _ = target.Chunks.AddChunk(_changeTick);
            added++;
        }
    }

    private static void RemoveChunks(Archetype? target, int count)
    {
        for (int i = 0; i < count; i++)
        {
            target!.Chunks.RemoveLastChunk();
        }
    }
}
