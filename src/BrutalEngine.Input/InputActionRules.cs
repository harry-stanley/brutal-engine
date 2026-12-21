using System;
using System.Collections.Generic;

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks on one action, after its name. In order: the number of bindings,
/// each binding's modifiers, the action's processors and then each binding's, the press threshold and the key repeat.
/// Every binding passes a rule before the next rule runs. Allocates only the error. Stateless and thread-safe.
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
    /// The first failure, as the rule's message and the index of the binding that broke it (<see langword="null"/>
    /// when it's the action itself), or <see langword="null"/>.
    /// </returns>
    public static (int? Binding, FormattableString Rule)? FirstError(InputActionDefinition action)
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
                return (b, $"{modifiers} modifiers, expected at most {MaxModifiers}");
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
                return (b, TooManyProcessors(bindings[b].Processors.Count));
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

        return null;
    }

    private static FormattableString TooManyProcessors(int count) =>
        $"{count} processors, expected at most {MaxProcessors}";
}
