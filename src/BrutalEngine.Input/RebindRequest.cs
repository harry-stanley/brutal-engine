using System;
using System.Collections.Generic;
using System.Linq;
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
    /// Required. A slot of an action of the current map, which holds a key, a mouse button or a wheel step there, or a new
    /// binding of a <see cref="ActionKind.Button"/> action: <see cref="BindingSlot.Binding"/> is the action's number of
    /// bindings then, 15 at most.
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
    /// <see cref="CancelControls"/>, and a control in both lists cancels.
    /// </summary>
    /// <value>Default, empty. Only controls that read as a button (<see cref="InputControl.IsButtonLike"/>).</value>
    public IReadOnlyList<InputControl> ExcludedControls { get; init; } = [];

    /// <summary>Copies the request with its lists, and checks the copy. Allocates. Safe to call from any thread.</summary>
    /// <param name="map">The current map.</param>
    /// <param name="actionName">The name of the slot's action.</param>
    /// <param name="paramName">The caller's parameter name, reported by the exception.</param>
    /// <returns>The copy, whose lists nothing can write to.</returns>
    /// <exception cref="ArgumentNullException">A list is <see langword="null"/>. The message names it.</exception>
    /// <exception cref="ArgumentException">
    /// The map lacks the action, or the slot, the key mode or a control in a list isn't valid. The message names the first of
    /// them, in this order.
    /// </exception>
    internal RebindRequest CheckedCopy(InputMap map, string actionName, string paramName)
    {
        RebindRequest copy = this with
        {
            CancelControls = [.. CancelControls ?? throw new ArgumentNullException(paramName, "RebindRequest.CancelControls must not be null.")],
            ExcludedControls = [.. ExcludedControls ?? throw new ArgumentNullException(paramName, "RebindRequest.ExcludedControls must not be null.")],
        };
        FormattableString? problem = copy.SlotProblem(map, actionName)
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

    private FormattableString? SlotProblem(InputMap map, string name)
    {
        InputActionDefinition? action = ActionTable.ActionsOf(map).FirstOrDefault(candidate => candidate.Name == name);
        if (action is null)
        {
            return $"Slot names action '{name}', which input map '{map.Name}' lacks";
        }

        // Before the part, so that nobody corrects that first for a binding that can't be.
        int count = action.Bindings.Count;
        if (Slot.Binding == count && action.Kind != ActionKind.Button)
        {
            return $"Slot names a new binding of action '{name}' of kind {action.Kind}, and only a Button action can get one this way";
        }

        int last = action.Kind == ActionKind.Button ? Math.Min(count, InputActionRules.MaxBindings - 1) : count - 1;
        if (last < 0)
        {
            return $"Slot names binding {Slot.Binding}, and action '{name}' of kind {action.Kind} has none";
        }

        if (Slot.Binding < 0 || Slot.Binding > last)
        {
            return $"Slot names binding {Slot.Binding}, expected 0 to {last} for action '{name}'";
        }

        // A simple binding is one slot, without a part. A new binding is simple.
        InputBinding? binding = Slot.Binding < count ? action.Bindings[Slot.Binding] : null;
        CompositeControl[] slots = binding is null || binding.Composite == CompositeKind.None
            ? [new(CompositePart.None, binding?.Control ?? default)]
            : [.. binding.Parts];
        int index = Array.FindIndex(slots, slot => slot.Part == Slot.Part);
        if (index < 0)
        {
            string parts = string.Join(" or ", slots.Select(slot => slot.Part));
            return $"Slot names part {Slot.Part}, expected {parts} for binding {Slot.Binding} of action '{name}'";
        }

        if (binding is null || slots[index].Control.IsButtonLike)
        {
            return null;
        }

        return $"Slot holds '{slots[index].Control}' in the map, and only a key, a mouse button or a wheel step can be replaced this way";
    }
}
