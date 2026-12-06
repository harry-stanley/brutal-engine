using System;
using BrutalEngine.World.Storage;

namespace BrutalEngine.World.Hierarchy;

/// <summary>
/// A depth-first walk of an entity's descendants that yields each one after its own descendants, siblings in children
/// order: the order a recursive despawn removes them in (docs/design/world.md, section 8, "Recursive despawn").
/// </summary>
/// <remarks>
/// <para>
/// Each frame on the world's walk stack (<see cref="ChildrenSlab.EnsureWalk"/>) holds a children list's start, its
/// count and its next entry. A list's owner is the entry the frame below took last, so a frame needs no room for it.
/// <see cref="Measure"/> grows the stack to the subtree's depth and changes nothing else, so the walk that follows
/// makes no allocator call and can't fail part way. An entry that is dead (despawned without leaving the list) is
/// skipped.
/// </para>
/// <para>
/// The caller may despawn each yielded entity, returning its children list to the slab, before the next step: the walk
/// reads only the lists of entities it hasn't yielded yet, and their records. Rows may move meanwhile; children lists
/// and the walk stack mustn't change (no <see cref="ChildrenSlab.Rent"/>, no other walk). Owner thread only. Allocates
/// no managed memory.
/// </para>
/// </remarks>
internal ref struct DescendantWalk
{
    // Ints per frame: a children list's start, its count, and the next entry to visit.
    private const int FrameInts = 3;

    private readonly EcsWorld _world;
    private readonly ChildrenSlab _slab;
    private readonly Span<int> _stack;
    private int _top;

    /// <summary>Starts a walk of the descendants under <paramref name="list"/>, which <see cref="Measure"/> has measured.</summary>
    /// <param name="world">The world.</param>
    /// <param name="list">The children of the walk's root, an alive entity; the root itself isn't yielded.</param>
    public DescendantWalk(EcsWorld world, Children list)
    {
        _world = world;
        _slab = world.ChildrenSlab;
        _stack = _slab.EnsureWalk(FrameInts);
        SetFrame(_stack, 0, list);
    }

    /// <summary>
    /// Counts the descendants under <paramref name="list"/> and grows the walk stack to their depth. Changes nothing
    /// else.
    /// </summary>
    /// <param name="world">The world.</param>
    /// <param name="list">The children of an alive entity.</param>
    /// <returns>
    /// The number of entries visited under <paramref name="list"/>, dead ones included: at least the number of
    /// descendants the walk yields, and at least <paramref name="list"/>'s count.
    /// </returns>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the grown stack. Nothing changes.</exception>
    public static int Measure(EcsWorld world, Children list)
    {
        ChildrenSlab slab = world.ChildrenSlab;
        Span<int> stack = slab.EnsureWalk(FrameInts);
        SetFrame(stack, 0, list);
        int count = 0;
        for (int top = 0; top >= 0;)
        {
            int frame = top * FrameInts;
            if (stack[frame + 2] == stack[frame + 1])
            {
                top--;
                continue;
            }

            Entity next = slab.Range(stack[frame], stack[frame + 1])[stack[frame + 2]++];
            count++;
            if (world.TryGetLocationWithChildren(next, out _, out Children below))
            {
                top++;
                stack = slab.EnsureWalk((top + 1) * FrameInts);
                SetFrame(stack, top, below);
            }
        }

        return count;
    }

    /// <summary>Moves to the next descendant: one whose own descendants were all yielded before it.</summary>
    /// <param name="entity">The descendant, alive; <see cref="Entity.Null"/> once the walk has ended.</param>
    /// <returns><see langword="false"/> once every descendant has been yielded.</returns>
    public bool MoveNext(out Entity entity)
    {
        while (_top >= 0)
        {
            int frame = _top * FrameInts;
            if (_stack[frame + 2] == _stack[frame + 1])
            {
                // The list is done, so its owner comes next: the entry the frame below took last. Frame 0's owner is
                // the root, which the caller removes itself.
                if (--_top < 0)
                {
                    break;
                }

                int below = _top * FrameInts;
                entity = _slab.Range(_stack[below], _stack[below + 1])[_stack[below + 2] - 1];
                return true;
            }

            entity = _slab.Range(_stack[frame], _stack[frame + 1])[_stack[frame + 2]++];
            if (!_world.Entities.TryGetLocation(entity, out EntityRecord record))
            {
                // A dead entry, despawned without leaving the list: there is nothing to remove.
                continue;
            }

            if (!_world.TryGetChildren(record, out Children list))
            {
                return true;
            }

            _top++;
            SetFrame(_stack, _top, list);
        }

        entity = Entity.Null;
        return false;
    }

    private static void SetFrame(Span<int> stack, int top, Children list)
    {
        int frame = top * FrameInts;
        stack[frame] = list.Start;
        stack[frame + 1] = list.Count;
        stack[frame + 2] = 0;
    }
}
