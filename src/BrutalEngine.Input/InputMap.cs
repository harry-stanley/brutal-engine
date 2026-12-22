using System;
using System.Collections.Generic;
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
    /// The definition the map was created from, as copied by <see cref="Create"/>: every list in it is a read-only copy
    /// the map owns, so changing the lists given to <see cref="Create"/> doesn't change it, and writing to a list
    /// through a cast to <see cref="IList{T}"/> throws <see cref="NotSupportedException"/>.
    /// </summary>
    public InputMapDefinition Definition { get; }

    /// <summary>The map's name, <see cref="InputMapDefinition.Name"/> of <see cref="Definition"/>.</summary>
    public string Name => Definition.Name;

    /// <summary>The number of actions in the map, across all its contexts: 0 to 4,096.</summary>
    public int ActionCount { get; }

    /// <summary>
    /// Copies a definition and checks the rules of the map, its actions and their bindings, creating a map from the copy.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The definition records are immutable, but the lists they hold may not be, so the copy is a new definition whose
    /// every list (the contexts, each context's actions, each action's bindings and processors, each binding's parts,
    /// modifiers and processors) is a read-only copy the map owns; every other property is kept as given.
    /// </para>
    /// <para>
    /// The rules, checked in this order so the first failure is always the same one: the map's name; 1 to 64
    /// contexts; at most 4,096 actions across all contexts; then context by context, its name and that no earlier
    /// context has it, followed by its actions one by one, each action's name, that no earlier action in the map, in
    /// any context, has it, and the action's own rules below. Names (the map's, each context's and each action's) match
    /// <c>[a-z0-9][a-z0-9._-]{0,63}</c>. A context and an action, or the map and either, may share a name.
    /// </para>
    /// <para>
    /// An action's own rules, each checked over the whole action before the next: at most 16 bindings; at most 4
    /// modifiers in each binding; at most 8 processors in the action's list, then in each binding's;
    /// <see cref="InputActionDefinition.PressThreshold"/> above 0 and at most 1, whatever the action's kind;
    /// <see cref="InputActionDefinition.KeyRepeat"/> on a <see cref="ActionKind.Button"/> only; a defined
    /// <see cref="ActionKind"/>; and bindings that kind takes. A <see cref="ActionKind.Button"/> takes simple bindings of
    /// button-like controls (<see cref="InputControl.IsButtonLike"/>), an <see cref="ActionKind.Axis1D"/> simple bindings and
    /// <see cref="CompositeKind.Axis1D"/> composites, and an <see cref="ActionKind.Axis2D"/>
    /// <see cref="CompositeKind.Axis2D"/> and <see cref="CompositeKind.Vector2"/> composites.
    /// </para>
    /// <para>
    /// Then the structure of its bindings, each rule again checked over every binding before the next.
    /// <see cref="InputBinding.Control"/> is <c>default</c> exactly when <see cref="InputBinding.Composite"/> isn't
    /// <see cref="CompositeKind.None"/>. A composite has each part of its kind exactly once, in any order, and no
    /// other; a simple binding has no parts. The parts of an <see cref="CompositeKind.Axis1D"/> or
    /// <see cref="CompositeKind.Axis2D"/> are button-like. Those of a <see cref="CompositeKind.Vector2"/> aren't, and
    /// are all delta controls (<see cref="InputControl.IsDelta"/>) or all level controls
    /// (<see cref="ControlKind.MousePosition"/>). Every control (a simple binding's own, then the parts', then the
    /// modifiers) has a defined kind other than <see cref="ControlKind.None"/> and a code in the kind's range, as the
    /// <see cref="InputControl"/> factories make it. Modifiers are button-like.
    /// </para>
    /// <para>
    /// Last, the processors, the action's and then each binding's: first that every kind is defined and not
    /// <see cref="ProcessorKind.None"/>, then that the arguments are ones an <see cref="InputProcessor"/> factory makes: a
    /// dead zone's <c>0 &lt;= lower &lt; upper &lt;= 1</c>, a scale's finite, an invert's 0 or 1 and a normalize's both 0.
    /// </para>
    /// <para>
    /// A failure's message starts with the map and where the rule failed (down to the index of a binding, and of a part,
    /// modifier or processor), then names the rule, for example
    /// <c>input map 'player': context 'gameplay' action 3: name 'Jump' doesn't match [a-z0-9][a-z0-9._-]{0,63}</c>,
    /// <c>input map 'player': context 'gameplay' action 3 binding 0: 5 modifiers, expected at most 4</c> or
    /// <c>input map 'player': context 'gameplay' action 3 binding 2 part 1: Up part, expected each of X, Y once</c>. A
    /// refused name is quoted up to its 256th character, then <c>...</c>, with control characters and lone surrogates
    /// written as <c>\uXXXX</c>.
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
        if (InputMapRules.FirstError(copy, actionCount) is { } error)
        {
            return error;
        }

        return new InputMap(copy, actionCount);
    }
}
