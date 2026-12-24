using System;
using System.Collections.Generic;
using System.Linq;

namespace BrutalEngine.Input;

/// <summary>
/// The rules for a player's changes to a map's bindings, and the bindings that come out of them. A change gives one slot
/// another control, or none; the rest of the binding stays the map's. Every change can be judged alone, because a slot takes
/// what the map's own binding would take there: so whatever is changed or goes back, the binding is one that a map can have,
/// but for the slots without a control. Allocates; not used in a frame. Stateless and thread-safe.
/// </summary>
internal static class BindingOverrides
{
    /// <summary>Puts changes on top of a map's bindings.</summary>
    /// <param name="map">The map's definition.</param>
    /// <param name="overrides">
    /// The changes, each slot once, all of slots that <see cref="SlotProblem"/> lets through. One past the last binding adds a
    /// binding there, and those between the two have no control.
    /// </param>
    /// <returns>The definition with the changes. Not a map's: a control can be <c>default</c>.</returns>
    public static InputMapDefinition PutOn(InputMapDefinition map, BindingOverride[] overrides)
    {
        ILookup<string, BindingOverride> changes = overrides.ToLookup(change => change.Action, StringComparer.Ordinal);
        return map with
        {
            Contexts =
            [
                .. map.Contexts.Select(context => context with
                {
                    Actions = [.. context.Actions.Select(action => PutOn(action, changes[action.Name]))],
                }),
            ],
        };
    }

    /// <summary>
    /// Splits changes by whether they fit a map. A change past the last binding of an action fits when a simple binding does: it
    /// adds one there, after any that are missing in between.
    /// </summary>
    /// <param name="map">The map's definition.</param>
    /// <param name="overrides">The changes, each with an index that an action's binding can have.</param>
    /// <returns>Those that fit, which <see cref="PutOn(InputMapDefinition, BindingOverride[])"/> takes, and the others. Both keep their order.</returns>
    public static (BindingOverride[] Fitting, BindingOverride[] Others) Split(InputMapDefinition map, BindingOverride[] overrides)
    {
        var actions = ActionTable.ActionsOf(map).ToDictionary(action => action.Name, StringComparer.Ordinal);
        ILookup<bool, BindingOverride> changes = overrides.ToLookup(change =>
            actions.TryGetValue(change.Action, out InputActionDefinition? action)
            && SlotProblem(action, new(default, change.Binding, change.Part), LastIndex(action)) is null
            && ControlProblem(action, change) is null);
        return ([.. changes[true]], [.. changes[false]]);

        static int LastIndex(InputActionDefinition action) =>
            action.Kind == ActionKind.Axis2D ? action.Bindings.Count - 1 : InputActionRules.MaxBindings - 1;
    }

    /// <summary>Says why an action has no such slot.</summary>
    /// <param name="action">The action, with the bindings in use.</param>
    /// <param name="slot">The slot. Its action isn't read.</param>
    /// <param name="last">The index of the last binding the slot can name, which can be a new one. Negative for none.</param>
    /// <returns>The problem, or <see langword="null"/> when the action has the slot.</returns>
    public static FormattableString? SlotProblem(InputActionDefinition action, BindingSlot slot, int last)
    {
        if (last < 0)
        {
            return $"Slot names binding {slot.Binding}, and action '{action.Name}' of kind {action.Kind} has none";
        }

        if (slot.Binding < 0 || slot.Binding > last)
        {
            return $"Slot names binding {slot.Binding}, expected 0 to {last} for action '{action.Name}'";
        }

        // A simple binding is one slot, without a part. A new binding is simple.
        InputBinding binding = slot.Binding < action.Bindings.Count ? action.Bindings[slot.Binding] : new();
        CompositePart[] parts = binding.Composite == CompositeKind.None ? [CompositePart.None] : [.. binding.Parts.Select(part => part.Part)];
        if (parts.Contains(slot.Part))
        {
            return null;
        }

        return $"Slot names part {slot.Part}, expected {string.Join(" or ", parts)} for binding {slot.Binding} of action '{action.Name}'";
    }

    /// <summary>Says why a slot can't take a control.</summary>
    /// <param name="action">The action as the map has it.</param>
    /// <param name="change">The slot, one that the action has with the bindings in use, and the control.</param>
    /// <returns>The problem, or <see langword="null"/> when it can. A slot can always be without a control.</returns>
    public static FormattableString? ControlProblem(InputActionDefinition action, BindingOverride change)
    {
        InputBinding binding = change.Binding < action.Bindings.Count ? action.Bindings[change.Binding] : new();
        FormattableString? rule =
            change.Control == default ? null
            : binding.Modifiers.Contains(change.Control) ? $"it is one of the binding's own modifiers"
            : InputActionRules.FirstError(action with { Bindings = [PutOn(binding, change)] })?.Rule;
        if (rule is null)
        {
            return null;
        }

        return $"Binding {change.Binding} of action '{action.Name}' can't have '{change.Control}': {FormattableString.Invariant(rule)}";
    }

    /// <summary>The control in a slot of a binding.</summary>
    /// <param name="binding">The binding.</param>
    /// <param name="part">A part that it has, or <see cref="CompositePart.None"/> when it is simple.</param>
    /// <returns>The control.</returns>
    public static InputControl ControlOf(InputBinding binding, CompositePart part) =>
        part == CompositePart.None ? binding.Control : binding.Parts.First(candidate => candidate.Part == part).Control;

    private static InputActionDefinition PutOn(InputActionDefinition action, IEnumerable<BindingOverride> changes)
    {
        List<InputBinding> bindings = [.. action.Bindings];
        foreach (BindingOverride change in changes)
        {
            while (bindings.Count <= change.Binding)
            {
                bindings.Add(new());
            }

            bindings[change.Binding] = PutOn(bindings[change.Binding], change);
        }

        return action with { Bindings = bindings };
    }

    private static InputBinding PutOn(InputBinding binding, BindingOverride change) =>
        change.Part == CompositePart.None
            ? binding with { Control = change.Control }
            : binding with { Parts = [.. binding.Parts.Select(part => part.Part == change.Part ? part with { Control = change.Control } : part)] };
}
