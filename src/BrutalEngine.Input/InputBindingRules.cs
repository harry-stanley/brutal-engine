using System;
using System.Collections.Generic;
using RuleError = (System.FormattableString? Place, System.FormattableString Rule);

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks on the structure of an action's bindings, after the rules of
/// <see cref="InputActionRules"/>. In order: a control of its own exactly on a simple binding, a composite's set of
/// parts, button-like <see cref="CompositeKind.Axis1D"/> and <see cref="CompositeKind.Axis2D"/> parts, and delta or
/// level <see cref="CompositeKind.Vector2"/> parts. Every binding passes a rule before the next rule runs. Allocates; not
/// used in a frame. Stateless and thread-safe.
/// </summary>
internal static class InputBindingRules
{
    /// <summary>Checks the bindings of a copied action.</summary>
    /// <param name="action">The action, with no null in it, whose kind takes its bindings.</param>
    /// <returns>The first failure, as <see cref="InputActionRules.FirstError"/> returns it, or <see langword="null"/>.</returns>
    public static RuleError? FirstError(InputActionDefinition action) =>
        FirstBinding(action, OwnControlError)
        ?? FirstBinding(action, PartSetError)
        ?? FirstBinding(action, AxisPartsError)
        ?? FirstBinding(action, Vector2PartsError);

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
            return null;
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

            if (control.IsDelta != first.IsDelta)
            {
                return (
                    $" part {p}",
                    $"{control.Kind} control beside part 0's {first.Kind} control, expected all delta or all level controls");
            }
        }

        return null;
    }

    private static FormattableString? ButtonLikeError(InputControl control, FormattableString use)
    {
        if (control.IsButtonLike)
        {
            return null;
        }

        return $"{control.Kind} control, expected a button-like control for {use}";
    }
}
