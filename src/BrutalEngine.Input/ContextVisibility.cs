using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Input;

/// <summary>Which contexts of a map see which of its controls, for the stack they are in.</summary>
/// <remarks>
/// <para>
/// Going down the stack, a context sees a control unless one above it hides it. A context hides the controls that its
/// actions bind, but for those of actions with <see cref="InputActionDefinition.PassThrough"/> and for modifiers. One with
/// <see cref="InputContextDefinition.TextEntry"/> hides every key too, by scancode and by keycode, and one with
/// <see cref="InputContextDefinition.BlocksLowerContexts"/> hides everything. What a context hides doesn't depend on what it
/// sees or on what is pressed. A context outside the stack sees nothing.
/// </para>
/// <para>
/// A set of contexts is a number with a bit for each: 1 shifted by the context's place in the map, which has 64 at most. A
/// control is its index in the list given to the constructor. Not thread-safe. Only the constructor allocates.
/// </para>
/// </remarks>
internal sealed class ContextVisibility
{
    // By control: the contexts that hide it from the ones below them, those that see it, and those among these that didn't
    // before the last change.
    private readonly ulong[] _hiddenBy;
    private readonly ulong[] _seenBy;
    private readonly ulong[] _shownTo;

    /// <summary>Creates the sets for an empty stack: no context sees a control.</summary>
    /// <param name="map">The map's definition with the bindings in use.</param>
    /// <param name="controls">The controls that its bindings use, packed by <see cref="ActionEvaluator.Pack(InputControl)"/>.</param>
    public ContextVisibility(InputMapDefinition map, ReadOnlySpan<ulong> controls)
    {
        _hiddenBy = new ulong[controls.Length];
        _seenBy = new ulong[controls.Length];
        _shownTo = new ulong[controls.Length];
        foreach ((int place, InputContextDefinition context) in map.Contexts.Index())
        {
            HashSet<ulong> bound = [.. context.Actions.Where(action => !action.PassThrough)
                .SelectMany(action => action.Bindings).SelectMany(ActionEvaluator.PartsOf).Select(part => ActionEvaluator.Pack(part.Control))];
            for (int control = 0; control < controls.Length; control++)
            {
                bool isKey = ActionEvaluator.KindOf(controls[control]) is ControlKind.Key or ControlKind.Keycode;
                if (context.BlocksLowerContexts || (context.TextEntry && isKey) || bound.Contains(controls[control]))
                {
                    _hiddenBy[control] |= 1UL << place;
                }
            }
        }
    }

    /// <summary>
    /// Takes over which contexts saw a control, so that the next <see cref="Update"/> compares with it. Without this, no context
    /// did.
    /// </summary>
    /// <param name="control">The control.</param>
    /// <param name="old">The sets of the same contexts with other bindings.</param>
    /// <param name="oldControl">The same control in there.</param>
    public void ContinueFrom(int control, ContextVisibility old, int oldControl) => _seenBy[control] = old._seenBy[oldControl];

    /// <summary>Works out who sees what in a stack.</summary>
    /// <param name="stack">The places of its contexts in the map, the bottom first.</param>
    public void Update(ReadOnlySpan<int> stack)
    {
        for (int control = 0; control < _seenBy.Length; control++)
        {
            // From the top down, until one of those that see the control hides it.
            ulong seenBy = 0;
            for (int depth = stack.Length - 1; depth >= 0 && (seenBy & _hiddenBy[control]) == 0; depth--)
            {
                seenBy |= 1UL << stack[depth];
            }

            _shownTo[control] = seenBy & ~_seenBy[control];
            _seenBy[control] = seenBy;
        }
    }

    /// <summary>The contexts that see a control.</summary>
    /// <param name="control">The control.</param>
    /// <returns>The set. Empty when no context in the stack sees it.</returns>
    public ulong SeenBy(int control) => _seenBy[control];

    /// <summary>The contexts that see a control since the last <see cref="Update"/>, and didn't before it.</summary>
    /// <param name="control">The control.</param>
    /// <returns>The set.</returns>
    public ulong ShownTo(int control) => _shownTo[control];
}
