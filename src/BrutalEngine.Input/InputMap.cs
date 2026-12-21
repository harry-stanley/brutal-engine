using System;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>An input map: a checked, immutable copy of an <see cref="InputMapDefinition"/>.</summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> copies the definition and checks it. A map holds only what passed the checks, and nothing
/// changes it afterwards.
/// </para>
/// <para>
/// Immutable and safe to use from any thread. <see cref="Create"/> allocates (the copied definition and the tables
/// its checks use), so it never runs in a frame; no other member allocates.
/// </para>
/// </remarks>
public sealed class InputMap
{
    private InputMap(InputMapDefinition definition, int actionCount)
    {
        Definition = definition;
        ActionCount = actionCount;
    }

    /// <summary>
    /// The definition the map was created from, as copied by <see cref="Create"/>: every list in it is an array the map
    /// owns, so changing the lists given to <see cref="Create"/> doesn't change it.
    /// </summary>
    public InputMapDefinition Definition { get; }

    /// <summary>The map's name, <see cref="InputMapDefinition.Name"/> of <see cref="Definition"/>.</summary>
    public string Name => Definition.Name;

    /// <summary>The number of actions in the map, across all its contexts.</summary>
    public int ActionCount { get; }

    /// <summary>Copies a definition and checks the map-level rules, creating a map from the copy.</summary>
    /// <remarks>
    /// <para>
    /// The definition records are immutable, but the lists they hold may not be, so the copy is a new definition whose
    /// every list (the contexts, each context's actions, each action's bindings and processors, each binding's parts,
    /// modifiers and processors) is an array the map owns; every other property is kept as given.
    /// </para>
    /// <para>
    /// The rules, checked in this order so the first failure is always the same one: the map's name; then context by
    /// context, its name, followed by its actions' names one by one. Names (the map's, each context's and each
    /// action's) match <c>[a-z0-9][a-z0-9._-]{0,63}</c>.
    /// </para>
    /// <para>
    /// A failure's message starts with the map and where the rule failed, then names the rule, for example
    /// <c>input map 'player': context 'gameplay' action 3: name 'Jump' doesn't match [a-z0-9][a-z0-9._-]{0,63}</c>.
    /// </para>
    /// </remarks>
    /// <param name="definition">The definition. Not changed, and not kept.</param>
    /// <returns>The map, or an <see cref="ErrorKind.InvalidData"/> error naming the first rule that failed.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="definition"/>, one of its names or lists, or a context, action or binding in a list is
    /// <see langword="null"/>. Checked before any rule.
    /// </exception>
    public static Result<InputMap> Create(InputMapDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        InputMapDefinition copy = InputMapCopy.Copy(definition, out int actionCount);
        if (InputMapRules.FirstError(copy) is { } error)
        {
            return error;
        }

        return new InputMap(copy, actionCount);
    }
}
