using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// Orders modules by their dependencies and finds the modules a degraded one takes down with it (docs/design/runtime.md
/// section 3). The module registry calls it once, at the <see cref="HostStep.Modules"/> step, before any module starts.
/// </summary>
/// <remarks>Stateless and thread-safe. Load-time only: each call allocates.</remarks>
internal static class ModuleOrder
{
    /// <summary>Returns the start order of the modules.</summary>
    /// <param name="registered">The modules' descriptions, in registration order.</param>
    /// <returns>
    /// The indices into <paramref name="registered"/> in start order: every module after all of its dependencies. Of the
    /// modules whose dependencies have all been placed, the one registered first comes next, so the order is deterministic.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// An entry is <see langword="null"/>, or two modules have the same name (ordinal); the message names it.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A module depends on a name that isn't registered, or on itself, or modules depend on each other in a cycle. The
    /// message names the module and the missing name, or the cycle's members in dependency order.
    /// </exception>
    public static int[] Sort(ReadOnlySpan<ModuleInfo> registered)
    {
        Dictionary<string, int> indices = IndexByName(registered);
        int[][] dependencies = ResolveDependencies(registered, indices);
        int[] order = new int[registered.Length];
        bool[] placed = new bool[registered.Length];
        for (int position = 0; position < order.Length; position++)
        {
            int next = FirstReady(dependencies, placed);
            if (next < 0)
            {
                throw new InvalidOperationException(DescribeCycle(registered, dependencies, placed));
            }

            placed[next] = true;
            order[position] = next;
        }

        return order;
    }

    /// <summary>Returns every module that depends on a failed one, directly or through other modules.</summary>
    /// <param name="registered">The modules' descriptions, in registration order.</param>
    /// <param name="order">The start order <see cref="Sort"/> returned for <paramref name="registered"/>.</param>
    /// <param name="failed">The index into <paramref name="registered"/> of the module whose start failed.</param>
    /// <returns>The indices of the dependants, in start order; empty when nothing depends on the failed module.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="failed"/> isn't an index into <paramref name="registered"/>.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="order"/> has a different length from <paramref name="registered"/>, an entry is <see langword="null"/>,
    /// or two modules have the same name.
    /// </exception>
    public static int[] Dependants(ReadOnlySpan<ModuleInfo> registered, ReadOnlySpan<int> order, int failed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(failed);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(failed, registered.Length);
        if (order.Length != registered.Length)
        {
            throw new ArgumentException("The start order must have one entry per registered module.", nameof(order));
        }

        Dictionary<string, int> indices = IndexByName(registered);
        bool[] affected = new bool[registered.Length];
        affected[failed] = true;
        List<int> dependants = [];

        // One pass in start order is enough: every module comes after all of its dependencies, so each dependency's mark
        // is final before the module is looked at.
        foreach (int module in order)
        {
            if (!affected[module] && DependsOnAny(registered[module].DependsOn, indices, affected))
            {
                affected[module] = true;
                dependants.Add(module);
            }
        }

        return [.. dependants];
    }

    private static Dictionary<string, int> IndexByName(ReadOnlySpan<ModuleInfo> registered)
    {
        Dictionary<string, int> indices = new(registered.Length, StringComparer.Ordinal);
        for (int i = 0; i < registered.Length; i++)
        {
            ModuleInfo info = registered[i] ?? throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"registered[{i}] is null."), nameof(registered));
            if (!indices.TryAdd(info.Name, i))
            {
                throw new ArgumentException($"Two modules are named '{info.Name}'; module names must be unique.", nameof(registered));
            }
        }

        return indices;
    }

    private static int[][] ResolveDependencies(ReadOnlySpan<ModuleInfo> registered, Dictionary<string, int> indices)
    {
        int[][] dependencies = new int[registered.Length][];
        for (int i = 0; i < registered.Length; i++)
        {
            IReadOnlyList<string> names = registered[i].DependsOn;
            dependencies[i] = new int[names.Count];
            for (int k = 0; k < names.Count; k++)
            {
                string? name = names[k];
                if (name is null || !indices.TryGetValue(name, out int dependency))
                {
                    string missing = name is null ? "null" : $"'{name}'";
                    throw new InvalidOperationException($"Module '{registered[i].Name}' depends on {missing}, which isn't registered.");
                }

                if (dependency == i)
                {
                    throw new InvalidOperationException($"Module '{registered[i].Name}' depends on itself.");
                }

                dependencies[i][k] = dependency;
            }
        }

        return dependencies;
    }

    // The module registered first among those not yet placed whose dependencies all are; -1 when there is none.
    private static int FirstReady(int[][] dependencies, bool[] placed)
    {
        for (int module = 0; module < placed.Length; module++)
        {
            if (!placed[module] && FirstUnplaced(dependencies[module], placed) < 0)
            {
                return module;
            }
        }

        return -1;
    }

    private static int FirstUnplaced(int[] dependencies, bool[] placed)
    {
        foreach (int dependency in dependencies)
        {
            if (!placed[dependency])
            {
                return dependency;
            }
        }

        return -1;
    }

    // Called when no unplaced module is ready, so each unplaced module has an unplaced dependency. Following those from
    // the first unplaced module must revisit a module within one step per module: the steps from its first visit are the
    // cycle. The walk is bounded by the module count, so a broken invariant fails instead of looping.
    private static string DescribeCycle(ReadOnlySpan<ModuleInfo> registered, int[][] dependencies, bool[] placed)
    {
        int[] visitedAt = new int[placed.Length];
        Array.Fill(visitedAt, -1);
        List<int> path = new(placed.Length);
        int current = Array.IndexOf(placed, false);
        for (int step = 0; step <= placed.Length && visitedAt[current] < 0; step++)
        {
            visitedAt[current] = path.Count;
            path.Add(current);
            current = FirstUnplaced(dependencies[current], placed);
        }

        StringBuilder text = new("Modules depend on each other in a cycle: ");
        for (int k = visitedAt[current]; k < path.Count; k++)
        {
            _ = text.Append(registered[path[k]].Name).Append(" -> ");
        }

        return text.Append(registered[current].Name).Append('.').ToString();
    }

    private static bool DependsOnAny(IReadOnlyList<string> names, Dictionary<string, int> indices, bool[] affected)
    {
        foreach (string? name in names)
        {
            if (name is not null && indices.TryGetValue(name, out int dependency) && affected[dependency])
            {
                return true;
            }
        }

        return false;
    }
}
