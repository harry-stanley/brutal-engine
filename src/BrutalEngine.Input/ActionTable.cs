using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Input;

/// <summary>
/// The action names one <see cref="InputService"/> has had, each with its kind, in slots that never change: a name keeps
/// its slot and its kind for the table's life, and no name is ever removed. Not thread-safe: its service uses it on one
/// thread.
/// </summary>
internal sealed class ActionTable
{
    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);
    private readonly List<(string Name, ActionKind Kind)> _actions = [];

    /// <summary>
    /// Adds the map's actions the table doesn't have, in the map's order: its contexts, then each one's actions.
    /// Allocates.
    /// </summary>
    /// <param name="map">The map.</param>
    public void Add(InputMap map)
    {
        foreach (InputActionDefinition action in Actions(map))
        {
            _slots.Add(action.Name, _actions.Count);
            _actions.Add((action.Name, action.Kind));
        }
    }

    /// <summary>Finds a name, compared ordinally. Allocates nothing.</summary>
    /// <param name="name">The name.</param>
    /// <param name="slot">The name's slot, or 0 when the table doesn't have the name.</param>
    /// <param name="kind">The action's kind, or <see cref="ActionKind.Button"/> when the table doesn't have the name.</param>
    /// <returns><see langword="true"/> when the table has the name.</returns>
    public bool TryFind(string name, out ushort slot, out ActionKind kind)
    {
        bool found = _slots.TryGetValue(name, out int index);
        slot = (ushort)index;
        kind = found ? _actions[index].Kind : default;
        return found;
    }

    /// <summary>The name in a slot. Allocates nothing.</summary>
    /// <param name="slot">A slot the table has given out.</param>
    /// <returns>The name.</returns>
    public string NameOf(int slot) => _actions[slot].Name;

    private static IEnumerable<InputActionDefinition> Actions(InputMap map) =>
        map.Definition.Contexts.SelectMany(context => context.Actions);
}
