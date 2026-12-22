using System;
using System.Collections.Generic;
using RuleError = (System.FormattableString? Place, System.FormattableString Rule);

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks on the structure of an action's bindings, after the rules of
/// <see cref="InputActionRules"/>. In order: a control of its own exactly on a simple binding, a composite's set of
/// parts and none on a simple binding, button-like <see cref="CompositeKind.Axis1D"/> and
/// <see cref="CompositeKind.Axis2D"/> parts, delta or level <see cref="CompositeKind.Vector2"/> parts, valid controls,
/// button-like modifiers, processor kinds and processor arguments. Every binding passes a rule before the next rule
/// runs; the two processor rules check the action's list before the bindings'. Allocates; not used in a frame.
/// Stateless and thread-safe.
/// </summary>
internal static class InputBindingRules
{
    /// <summary>Checks the bindings and the processors of a copied action.</summary>
    /// <param name="action">The action, with no null in it, whose kind takes its bindings.</param>
    /// <returns>The first failure, as <see cref="InputActionRules.FirstError"/> returns it, or <see langword="null"/>.</returns>
    public static RuleError? FirstError(InputActionDefinition action) =>
        FirstBinding(action, OwnControlError)
        ?? FirstBinding(action, PartSetError)
        ?? FirstBinding(action, AxisPartsError)
        ?? FirstBinding(action, Vector2PartsError)
        ?? FirstBinding(action, ControlsError)
        ?? FirstBinding(action, ModifiersError)
        ?? FirstProcessor(action, ProcessorKindError)
        ?? FirstProcessor(action, ProcessorArgumentsError);

    private static RuleError? FirstBinding(InputActionDefinition action, Func<InputBinding, RuleError?> check)
    {
        for (int b = 0; b < action.Bindings.Count; b++)
        {
            if (check(action.Bindings[b]) is { } error)
            {
                return error with { Place = $" binding {b}{error.Place}" };
            }
        }

        return null;
    }

    private static RuleError? FirstProcessor(InputActionDefinition action, Func<InputProcessor, FormattableString?> check) =>
        FirstItem("processor", action.Processors, check)
        ?? FirstBinding(action, binding => FirstItem("processor", binding.Processors, check));

    private static RuleError? FirstItem<T>(string name, IReadOnlyList<T> items, Func<T, FormattableString?> check)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (check(items[i]) is { } rule)
            {
                return ($" {name} {i}", rule);
            }
        }

        return null;
    }

    private static RuleError? OwnControlError(InputBinding binding)
    {
        bool unbound = binding.Control == default;
        if (binding.Composite == CompositeKind.None)
        {
            return unbound ? (null, $"no control, expected one in a simple binding") : null;
        }

        return unbound
            ? null
            : (null, $"{binding.Composite} composite with a control of its own, expected controls in its parts only");
    }

    private static RuleError? PartSetError(InputBinding binding)
    {
        if (binding.Composite == CompositeKind.None)
        {
            return binding.Parts.Count == 0 ? null : (null, $"{binding.Parts.Count} parts, expected none in a simple binding");
        }

        CompositePart[] expected = PartsOf(binding.Composite);
        List<CompositePart> missing = [.. expected];
        FormattableString rule = $"expected each of {string.Join(", ", expected)} once";
        for (int p = 0; p < binding.Parts.Count; p++)
        {
            // Not removed: a part of another kind, or one an earlier part already is.
            CompositePart part = binding.Parts[p].Part;
            if (!missing.Remove(part))
            {
                return ($" part {p}", $"{part} part, {rule}");
            }
        }

        return missing.Count > 0 ? (null, $"no {missing[0]} part, {rule}") : null;
    }

    private static CompositePart[] PartsOf(CompositeKind kind) => kind switch
    {
        CompositeKind.Axis1D => [CompositePart.Negative, CompositePart.Positive],
        CompositeKind.Axis2D => [CompositePart.Up, CompositePart.Down, CompositePart.Left, CompositePart.Right],
        _ => [CompositePart.X, CompositePart.Y], // Vector2: no action kind takes an undefined composite
    };

    private static RuleError? AxisPartsError(InputBinding binding)
    {
        if (binding.Composite is not (CompositeKind.Axis1D or CompositeKind.Axis2D))
        {
            return null;
        }

        return FirstItem("part", binding.Parts, part => ButtonLikeError(part.Control, $"an {binding.Composite} part"));
    }

    private static RuleError? Vector2PartsError(InputBinding binding)
    {
        if (binding.Composite != CompositeKind.Vector2)
        {
            return null;
        }

        InputControl first = binding.Parts[0].Control;
        for (int p = 0; p < binding.Parts.Count; p++)
        {
            InputControl control = binding.Parts[p].Control;
            if (control.IsButtonLike)
            {
                return ($" part {p}", $"{control.Kind} control, expected a delta or level control for a Vector2 part");
            }

            // A part of no kind or an undefined one is left to ControlsError, which names it and not the valid one beside it.
            if (control.IsDelta != first.IsDelta && IsDeltaOrLevel(control) && IsDeltaOrLevel(first))
            {
                return (
                    $" part {p}",
                    $"{control.Kind} control beside part 0's {first.Kind} control, expected all delta or all level controls");
            }
        }

        return null;
    }

    private static bool IsDeltaOrLevel(InputControl control) => control.IsDelta || control.Kind == ControlKind.MousePosition;

    // The binding's own control, then its parts', then its modifiers. A composite has no control of its own.
    private static RuleError? ControlsError(InputBinding binding)
    {
        if (binding.Composite == CompositeKind.None && ControlError(binding.Control) is { } rule)
        {
            return (null, rule);
        }

        return FirstItem("part", binding.Parts, static part => ControlError(part.Control))
            ?? FirstItem("modifier", binding.Modifiers, ControlError);
    }

    private static RuleError? ModifiersError(InputBinding binding) =>
        FirstItem("modifier", binding.Modifiers, static control => ButtonLikeError(control, $"a modifier"));

    private static FormattableString? ControlError(InputControl control)
    {
        if (control.IsValid)
        {
            return null;
        }

        return $"control of kind {control.Kind} and code {control.Code}, expected a defined kind other than None and a code in its range";
    }

    private static FormattableString? ButtonLikeError(InputControl control, FormattableString use)
    {
        if (control.IsButtonLike)
        {
            return null;
        }

        return $"{control.Kind} control, expected a button-like control for {use}";
    }

    private static FormattableString? ProcessorKindError(InputProcessor processor)
    {
        if (processor.Kind is ProcessorKind.Deadzone or ProcessorKind.Scale or ProcessorKind.Invert or ProcessorKind.Normalize)
        {
            return null;
        }

        return $"processor of kind {processor.Kind}, expected a defined kind other than None";
    }

    private static FormattableString? ProcessorArgumentsError(InputProcessor processor)
    {
        float x = processor.X;
        float y = processor.Y;
        switch (processor.Kind)
        {
            // Written so that NaN fails: every comparison with NaN is false.
            case ProcessorKind.Deadzone when !(x >= 0f && x < y && y <= 1f):
                return $"Deadzone arguments {x} and {y}, expected 0 <= lower < upper <= 1";

            case ProcessorKind.Scale when !(float.IsFinite(x) && float.IsFinite(y)):
                return $"Scale arguments {x} and {y}, expected finite values";

            case ProcessorKind.Invert when x is not (0f or 1f) || y is not (0f or 1f):
                return $"Invert arguments {x} and {y}, expected 0 or 1 for each";

            case ProcessorKind.Normalize when x is not 0f || y is not 0f:
                return $"Normalize arguments {x} and {y}, expected 0 for both";

            default:
                return null;
        }
    }
}
