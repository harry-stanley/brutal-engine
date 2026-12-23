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
    /// <summary>The most names a table holds: a slot is 16 bits in an <see cref="ActionId"/>.</summary>
    public const int MaxActions = ushort.MaxValue + 1;

    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);
    private readonly List<(string Name, ActionKind Kind)> _actions = [];

    /// <summary>The number of names, whose slots are 0 up to it.</summary>
    public int Count => _actions.Count;

    /// <summary>The actions of a map, in its order: its contexts, then each one's actions. Allocates.</summary>
    /// <param name="map">The map's definition.</param>
    /// <returns>The actions, read from the map as they are enumerated.</returns>
    public static IEnumerable<InputActionDefinition> ActionsOf(InputMapDefinition map) =>
        map.Contexts.SelectMany(context => context.Actions);

    /// <summary>Finds an action of a map by its name, compared ordinally. Allocates.</summary>
    /// <param name="map">The map's definition.</param>
    /// <param name="name">The name.</param>
    /// <returns>The action, or <see langword="null"/> when the map lacks it.</returns>
    public static InputActionDefinition? Find(InputMapDefinition map, string name) =>
        ActionsOf(map).FirstOrDefault(action => action.Name == name);

    /// <summary>
    /// Adds the map's actions the table doesn't have, in the order of <see cref="ActionsOf"/>. The whole map is
    /// checked first, so a refused map leaves the table as it was. Allocates.
    /// </summary>
    /// <param name="map">The map.</param>
    /// <exception cref="InvalidOperationException">
    /// The table has one of the map's names with another kind, or the map's new names would take it past
    /// <see cref="MaxActions"/>.
    /// </exception>
    public void Add(InputMap map)
    {
        ThrowIfRefused(map);
        foreach (InputActionDefinition action in ActionsOf(map.Definition))
        {
            if (_slots.TryAdd(action.Name, _actions.Count))
            {
                _actions.Add((action.Name, action.Kind));
            }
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

    // A valid map has each action name once, across all its contexts (InputMapRules), so counting the names the table
    // doesn't have counts the slots the map needs.
    private void ThrowIfRefused(InputMap map)
    {
        int count = _actions.Count;
        foreach (InputActionDefinition action in ActionsOf(map.Definition))
        {
            if (!TryFind(action.Name, out _, out ActionKind kind))
            {
                count++;
                if (count > MaxActions)
                {
                    throw new InvalidOperationException(
                        $"Input map '{map.Name}': action '{action.Name}' would be the service's 65,537th different action name, and a service holds at most 65,536.");
                }
            }
            else if (kind != action.Kind)
            {
                throw new InvalidOperationException(
                    $"Input map '{map.Name}': action '{action.Name}' is of kind {action.Kind}, but an earlier map of the service has it as {kind}, the kind its ids keep.");
            }
        }
    }
}
