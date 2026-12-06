using System;
using System.Collections.Generic;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.World.Internal;

/// <summary>
/// The run order of a schedule's systems and sync points, and which of them have an ordering path between them
/// (docs/design/world.md, section 7, "Ordering").
/// </summary>
/// <remarks>
/// <see cref="Create"/> sorts topologically by the <see cref="SystemOptions.After"/> and
/// <see cref="SystemOptions.Before"/> constraints, and breaks ties by insertion order: each position takes the earliest
/// added entry whose predecessors are all placed. So the same entries always give the same order. Setup work: it
/// allocates and is quadratic in the number of entries. Immutable afterwards; safe to read from any thread.
/// </remarks>
internal sealed class SystemOrdering
{
    // _reaches[a][b]: there is a path of one or more constraints from entry a to entry b, so a runs before b.
    private readonly bool[][] _reaches;

    private SystemOrdering(int[] order, bool[][] reaches)
    {
        Order = order;
        _reaches = reaches;
    }

    /// <summary>Gets the entries' indexes, in insertion order, arranged in run order.</summary>
    public IReadOnlyList<int> Order { get; }

    /// <summary>Returns whether constraints order entry <paramref name="from"/> before entry <paramref name="to"/>.</summary>
    /// <param name="from">An entry's index in insertion order.</param>
    /// <param name="to">Another entry's index in insertion order.</param>
    /// <returns><see langword="true"/> if a path of one or more constraints leads from one to the other.</returns>
    public bool HasPath(int from, int to) => _reaches[from][to];

    /// <summary>Orders entries.</summary>
    /// <param name="entries">The entries in insertion order, with distinct, non-null names and lists.</param>
    /// <param name="pinTransformSystem">
    /// Whether the entries hold the pinned <see cref="TransformSystem"/> and its sync point
    /// (<see cref="Schedule.InstallTransformSystem"/>): every other entry then runs before the sync point, and may not
    /// be ordered after either of them.
    /// </param>
    /// <returns>The ordering.</returns>
    /// <exception cref="ArgumentException">A constraint names no entry.</exception>
    /// <exception cref="InvalidOperationException">
    /// The constraints form a cycle (the message lists it), or an entry is ordered after a pinned one.
    /// </exception>
    public static SystemOrdering Create(IReadOnlyList<SystemOptions> entries, bool pinTransformSystem = false)
    {
        int count = entries.Count;
        Dictionary<string, int> indexes = new(count, StringComparer.Ordinal);
        var successors = new List<int>[count];
        var predecessors = new List<int>[count];
        for (int i = 0; i < count; i++)
        {
            indexes.Add(entries[i].Name, i);
            successors[i] = [];
            predecessors[i] = [];
        }

        int syncPoint = pinTransformSystem ? indexes[Schedule.TransformSyncPointName] : -1;
        int pinnedSystem = pinTransformSystem ? indexes[TransformSystem.SystemName] : -1;
        for (int i = 0; i < count; i++)
        {
            bool pinned = i == syncPoint || i == pinnedSystem;
            foreach (string name in entries[i].After)
            {
                int after = Find(indexes, entries[i].Name, nameof(SystemOptions.After), name);
                if (!pinned && (after == syncPoint || after == pinnedSystem))
                {
                    throw new InvalidOperationException(
                        $"'{entries[i].Name}' is ordered After '{name}', but TransformSystem runs last in PostUpdate; read world transforms in a later schedule.");
                }

                Link(after, i, successors, predecessors);
            }

            // The implicit constraint: before the sync point, so before TransformSystem behind it.
            if (syncPoint >= 0 && !pinned)
            {
                Link(i, syncPoint, successors, predecessors);
            }

            foreach (string name in entries[i].Before)
            {
                Link(i, Find(indexes, entries[i].Name, nameof(SystemOptions.Before), name), successors, predecessors);
            }
        }

        int[] order = Sort(entries, successors, predecessors);
        return new SystemOrdering(order, Reachability(order, successors));
    }

    private static int[] Sort(IReadOnlyList<SystemOptions> entries, List<int>[] successors, List<int>[] predecessors)
    {
        int count = entries.Count;
        int[] unplaced = new int[count];
        for (int i = 0; i < count; i++)
        {
            unplaced[i] = predecessors[i].Count;
        }

        int[] order = new int[count];
        bool[] placed = new bool[count];
        for (int position = 0; position < count; position++)
        {
            int next = -1;
            for (int i = 0; i < count && next < 0; i++)
            {
                next = !placed[i] && unplaced[i] == 0 ? i : -1;
            }

            if (next < 0)
            {
                throw Cycle(entries, placed, predecessors);
            }

            placed[next] = true;
            order[position] = next;
            foreach (int successor in successors[next])
            {
                unplaced[successor]--;
            }
        }

        return order;
    }

    // Visits entries last to first in run order, so each successor's row is complete before its predecessors read it.
    private static bool[][] Reachability(int[] order, List<int>[] successors)
    {
        bool[][] reaches = new bool[order.Length][];
        for (int position = order.Length - 1; position >= 0; position--)
        {
            bool[] row = new bool[order.Length];
            foreach (int successor in successors[order[position]])
            {
                row[successor] = true;
                for (int i = 0; i < row.Length; i++)
                {
                    row[i] |= reaches[successor][i];
                }
            }

            reaches[order[position]] = row;
        }

        return reaches;
    }

    // Every unplaced entry has an unplaced predecessor, so walking back from one reaches an entry already on the walk:
    // the walk from there is the cycle, backwards.
    private static InvalidOperationException Cycle(IReadOnlyList<SystemOptions> entries, bool[] placed, List<int>[] predecessors)
    {
        List<int> walk = [];
        int current = Array.IndexOf(placed, false);
        while (!walk.Contains(current))
        {
            walk.Add(current);
            current = predecessors[current].Find(p => !placed[p]);
        }

        List<string> names = [entries[current].Name];
        for (int i = walk.Count - 1; walk[i] != current; i--)
        {
            names.Add(entries[walk[i]].Name);
        }

        names.Add(entries[current].Name);
        return new InvalidOperationException(
            $"The schedule's order constraints form a cycle: {string.Join(" -> ", names)}. Remove one of its After or Before constraints.");
    }

    private static int Find(Dictionary<string, int> indexes, string owner, string list, string name) =>
        indexes.TryGetValue(name, out int index)
            ? index
            : throw new ArgumentException($"'{owner}' is ordered {list} '{name}', which isn't a system or sync point in the schedule.");

    private static void Link(int from, int to, List<int>[] successors, List<int>[] predecessors)
    {
        successors[from].Add(to);
        predecessors[to].Add(from);
    }
}
