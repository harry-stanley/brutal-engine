using System;
using System.Collections.Generic;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>What <see cref="InputService.StartRebind"/> listens for: the slot to fill, and what the player can press.</summary>
/// <remarks>
/// An immutable record, safe to use from any thread while no thread changes its lists, which are compared by reference.
/// Setting a property checks nothing: <see cref="InputService.StartRebind"/> checks the request it is given.
/// </remarks>
public sealed record RebindRequest
{
    /// <summary>The slot that gets the control.</summary>
    /// <value>
    /// Required. A slot of an action of the current map, which holds a key, a mouse button or a wheel step there, or a binding
    /// of a <see cref="ActionKind.Button"/> action that the map doesn't have: one that is there already because the player
    /// added it or a later one, or a new one, whose <see cref="BindingSlot.Binding"/> is the action's number of bindings, those
    /// added included, and 15 at most.
    /// </value>
    public required BindingSlot Slot { get; init; }

    /// <summary>Which control a pressed key gives.</summary>
    /// <value>Default, <see cref="RebindKeyMode.Scancode"/>: the physical key.</value>
    public RebindKeyMode KeyMode { get; init; } = RebindKeyMode.Scancode;

    /// <summary>
    /// The controls that cancel the operation when the player presses one of them. A key is meant by its scancode and by its
    /// keycode alike, whatever <see cref="KeyMode"/> is.
    /// </summary>
    /// <value>
    /// Default, the <c>Escape</c> key alone. Only controls that read as a button (<see cref="InputControl.IsButtonLike"/>). An
    /// empty list: nothing the player presses cancels.
    /// </value>
    public IReadOnlyList<InputControl> CancelControls { get; init; } = [InputControl.ForKey(Scancode.Escape)];

    /// <summary>
    /// The controls that the operation ignores, for example those that the game keeps for itself. They match a key as in
    /// <see cref="CancelControls"/>, and a control in both lists cancels. The modifiers of the slot's own binding are ignored
    /// without being here.
    /// </summary>
    /// <value>Default, empty. Only controls that read as a button (<see cref="InputControl.IsButtonLike"/>).</value>
    public IReadOnlyList<InputControl> ExcludedControls { get; init; } = [];

    /// <summary>Copies the request with its lists, and checks the copy. Allocates. Safe to call from any thread.</summary>
    /// <param name="map">The current map.</param>
    /// <param name="bindings">The map's definition with the bindings in use.</param>
    /// <param name="actionName">The name of the slot's action.</param>
    /// <param name="paramName">The caller's parameter name, reported by the exception.</param>
    /// <returns>The copy, whose lists nothing can write to.</returns>
    /// <exception cref="ArgumentNullException">A list is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentException">
    /// The map lacks the action, or the slot, the key mode or a control in a list isn't valid. The message names the first of
    /// them, in this order.
    /// </exception>
    internal RebindRequest CheckedCopy(InputMap map, InputMapDefinition bindings, string actionName, string paramName)
    {
        RebindRequest copy = this with
        {
            CancelControls = [.. CancelControls ?? throw new ArgumentNullException(paramName, "RebindRequest.CancelControls must not be null.")],
            ExcludedControls = [.. ExcludedControls ?? throw new ArgumentNullException(paramName, "RebindRequest.ExcludedControls must not be null.")],
        };
        FormattableString? problem = copy.SlotProblem(map, bindings, actionName)
            ?? copy.KeyModeProblem()
            ?? ControlsProblem(nameof(CancelControls), copy.CancelControls)
            ?? ControlsProblem(nameof(ExcludedControls), copy.ExcludedControls);
        return problem is null
            ? copy
            : throw new ArgumentException($"RebindRequest.{FormattableString.Invariant(problem)}.", paramName);
    }

    private static FormattableString? ControlsProblem(string list, IReadOnlyList<InputControl> controls)
    {
        for (int i = 0; i < controls.Count; i++)
        {
            if (!controls[i].IsButtonLike)
            {
                return $"{list}[{i}] is '{controls[i]}', expected a key, a mouse button or a wheel step";
            }
        }

        return null;
    }

    private FormattableString? KeyModeProblem()
    {
        if (KeyMode is RebindKeyMode.Scancode or RebindKeyMode.Keycode)
        {
            return null;
        }

        return $"KeyMode is {KeyMode}, expected Scancode or Keycode";
    }

    private FormattableString? SlotProblem(InputMap map, InputMapDefinition bindings, string name)
    {
        if (ActionTable.Find(bindings, name) is not { } action)
        {
            return $"Slot names action '{name}', which input map '{map.Name}' lacks";
        }

        // Before the part, so that nobody corrects that first for a binding that can't be.
        IReadOnlyList<InputBinding> own = ActionTable.Find(map.Definition, name)!.Bindings;
        int count = action.Bindings.Count;
        if (Slot.Binding >= own.Count && Slot.Binding <= count && action.Kind != ActionKind.Button)
        {
            return $"Slot names a binding of action '{name}' of kind {action.Kind} that the map doesn't have, and only a Button action can get one this way";
        }

        int last = action.Kind == ActionKind.Button ? Math.Min(count, InputActionRules.MaxBindings - 1) : own.Count - 1;
        if (BindingOverrides.SlotProblem(action, Slot, last) is { } problem)
        {
            return problem;
        }

        // The map's control decides, not the player's, or a slot that the player has left without one couldn't get one.
        InputControl control = Slot.Binding < own.Count ? BindingOverrides.ControlOf(own[Slot.Binding], Slot.Part) : default;
        if (control == default || control.IsButtonLike)
        {
            return null;
        }

        return $"Slot holds '{control}' in the map, and only a key, a mouse button or a wheel step can be replaced this way";
    }
}
