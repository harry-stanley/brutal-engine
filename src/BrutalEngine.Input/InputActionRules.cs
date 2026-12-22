using System;
using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks on one action, after its name. In order: the number of bindings,
/// each binding's modifiers, the action's processors and then each binding's, the press threshold, the key repeat, the
/// action's kind, whether that kind takes each binding, and the rules of <see cref="InputBindingRules"/>. Every binding
/// passes a rule before the next rule runs. Allocates (see <see cref="InputBindingRules"/>); not used in a frame.
/// Stateless and thread-safe.
/// </summary>
internal static class InputActionRules
{
    /// <summary>The most bindings an action has.</summary>
    public const int MaxBindings = 16;

    /// <summary>The most modifiers a binding has.</summary>
    public const int MaxModifiers = 4;

    /// <summary>The most processors in one list, an action's or a binding's.</summary>
    public const int MaxProcessors = 8;

    /// <summary>Checks a copied action.</summary>
    /// <param name="action">The action, with no null in it.</param>
    /// <returns>
    /// The first failure, as the rule's message and the place that broke it (<c> binding 2 part 1</c>, with its leading
    /// space; <see langword="null"/> when it's the action itself), or <see langword="null"/>.
    /// </returns>
    public static (FormattableString? Place, FormattableString Rule)? FirstError(InputActionDefinition action)
    {
        IReadOnlyList<InputBinding> bindings = action.Bindings;
        if (bindings.Count > MaxBindings)
        {
            return (null, $"{bindings.Count} bindings, expected at most {MaxBindings}");
        }

        for (int b = 0; b < bindings.Count; b++)
        {
            int modifiers = bindings[b].Modifiers.Count;
            if (modifiers > MaxModifiers)
            {
                return ($" binding {b}", $"{modifiers} modifiers, expected at most {MaxModifiers}");
            }
        }

        if (action.Processors.Count > MaxProcessors)
        {
            return (null, TooManyProcessors(action.Processors.Count));
        }

        for (int b = 0; b < bindings.Count; b++)
        {
            if (bindings[b].Processors.Count > MaxProcessors)
            {
                return ($" binding {b}", TooManyProcessors(bindings[b].Processors.Count));
            }
        }

        // Written so that NaN fails: every comparison with NaN is false.
        float threshold = action.PressThreshold;
        if (!(threshold > 0f && threshold <= 1f))
        {
            return (null, $"PressThreshold {threshold}, expected above 0 and at most 1");
        }

        if (action.KeyRepeat && action.Kind != ActionKind.Button)
        {
            return (null, $"KeyRepeat set on kind {action.Kind}, expected only on {ActionKind.Button}");
        }

        if (action.Kind is not (ActionKind.Button or ActionKind.Axis1D or ActionKind.Axis2D))
        {
            return (null, $"undefined action kind {(byte)action.Kind}");
        }

        for (int b = 0; b < bindings.Count; b++)
        {
            if (KindError(action.Kind, bindings[b]) is { } rule)
            {
                return ($" binding {b}", rule);
            }
        }

        return InputBindingRules.FirstError(action);
    }

    private static FormattableString TooManyProcessors(int count) =>
        $"{count} processors, expected at most {MaxProcessors}";

    // Whether a defined action kind takes a binding. Only the composites a kind is known to take pass, so an undefined one
    // fails. Whether the control itself is valid is InputBindingRules' check.
    private static FormattableString? KindError(ActionKind kind, InputBinding binding)
    {
        CompositeKind composite = binding.Composite;
        switch (kind)
        {
            case ActionKind.Button when composite != CompositeKind.None:
                return $"{composite} composite, expected a simple binding for a Button action";

            // Of the kinds there are, the button-like ones are what a button takes: a press threshold means nothing
            // for an amount moved (a delta) or a place in the window (MousePosition).
            case ActionKind.Button when !binding.Control.IsButtonLike:
                return $"{binding.Control.Kind} control, expected a button-like control for a Button action";

            case ActionKind.Axis1D when composite is not (CompositeKind.None or CompositeKind.Axis1D):
                return $"{composite} composite, expected a simple binding or an Axis1D composite for an Axis1D action";

            case ActionKind.Axis2D when composite == CompositeKind.None:
                return $"simple binding, expected an Axis2D or Vector2 composite for an Axis2D action";

            case ActionKind.Axis2D when composite is not (CompositeKind.Axis2D or CompositeKind.Vector2):
                return $"{composite} composite, expected an Axis2D or Vector2 composite for an Axis2D action";

            default:
                return null;
        }
    }
}
