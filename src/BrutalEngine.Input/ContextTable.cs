using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Input;

/// <summary>
/// The context names one <see cref="InputService"/> has had, in slots that never change: a name keeps its slot for the
/// table's life, and no name is ever removed. Not thread-safe: its service uses it on one thread.
/// </summary>
internal sealed class ContextTable
{
    /// <summary>The most names a table holds: a slot is 16 bits in an <see cref="InputContextId"/>.</summary>
    public const int MaxContexts = ushort.MaxValue + 1;

    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];

    /// <summary>Checks that the table has room for the map's contexts it doesn't have.</summary>
    /// <param name="map">The map.</param>
    /// <exception cref="InvalidOperationException">They would take it past <see cref="MaxContexts"/>.</exception>
    public void ThrowIfRefused(InputMap map)
    {
        if (_names.Count + map.Definition.Contexts.Count(context => !_slots.ContainsKey(context.Name)) > MaxContexts)
        {
            throw new InvalidOperationException(
                $"Input map '{map.Name}' would take the service past 65,536 different context names, the most a service holds.");
        }
    }

    /// <summary>Adds the map's contexts the table doesn't have. Allocates.</summary>
    /// <param name="map">The map, one that <see cref="ThrowIfRefused"/> let through.</param>
    /// <returns>The slots of the map's contexts, in its order.</returns>
    public int[] Add(InputMap map)
    {
        foreach (InputContextDefinition context in map.Definition.Contexts)
        {
            if (_slots.TryAdd(context.Name, _names.Count))
            {
                _names.Add(context.Name);
            }
        }

        return [.. map.Definition.Contexts.Select(context => _slots[context.Name])];
    }

    /// <summary>Finds a name, compared ordinally. Allocates nothing.</summary>
    /// <param name="name">The name.</param>
    /// <param name="slot">The name's slot, or 0 when the table doesn't have the name.</param>
    /// <returns><see langword="true"/> when the table has the name.</returns>
    public bool TryFind(string name, out int slot) => _slots.TryGetValue(name, out slot);

    /// <summary>The name in a slot. Allocates nothing.</summary>
    /// <param name="slot">A slot the table has given out.</param>
    /// <returns>The name.</returns>
    public string NameOf(int slot) => _names[slot];
}
