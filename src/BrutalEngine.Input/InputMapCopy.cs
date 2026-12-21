using System;
using System.Collections.Generic;
using System.Globalization;

namespace BrutalEngine.Input;

/// <summary>
/// Copies an input map definition into arrays the map owns, throwing on a null on the way. Allocates; not used in a
/// frame. Stateless and thread-safe.
/// </summary>
internal static class InputMapCopy
{
    private const string Root = "definition";

    /// <summary>Copies every list of a definition, keeping every other property through <see langword="with"/>.</summary>
    /// <param name="definition">The definition to copy.</param>
    /// <param name="actionCount">The number of actions across all contexts.</param>
    /// <returns>A new definition over arrays nothing else references.</returns>
    /// <exception cref="ArgumentNullException">
    /// A name, a list, or a context, action or binding in a list is <see langword="null"/>; the message names it.
    /// </exception>
    public static InputMapDefinition Copy(InputMapDefinition definition, out int actionCount)
    {
        _ = definition.Name ?? throw Null($"definition.Name");
        InputContextDefinition[] contexts = [.. definition.Contexts ?? throw Null($"definition.Contexts")];
        actionCount = 0;
        for (int c = 0; c < contexts.Length; c++)
        {
            InputContextDefinition context = contexts[c] ?? throw Null($"definition.Contexts[{c}]");
            _ = context.Name ?? throw Null($"definition.Contexts[{c}].Name");
            InputActionDefinition[] actions = [.. context.Actions ?? throw Null($"definition.Contexts[{c}].Actions")];
            for (int a = 0; a < actions.Length; a++)
            {
                actions[a] = CopyAction(actions[a], c, a);
            }

            actionCount += actions.Length;
            contexts[c] = context with { Actions = actions };
        }

        return definition with { Contexts = contexts };
    }

    private static InputActionDefinition CopyAction(InputActionDefinition? action, int c, int a)
    {
        _ = action ?? throw Null($"definition.Contexts[{c}].Actions[{a}]");
        _ = action.Name ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Name");
        InputBinding[] bindings = [.. action.Bindings ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Bindings")];
        for (int b = 0; b < bindings.Length; b++)
        {
            InputBinding binding = bindings[b] ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Bindings[{b}]");
            bindings[b] = binding with
            {
                Parts = [.. binding.Parts ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Bindings[{b}].Parts")],
                Modifiers = [.. binding.Modifiers ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Bindings[{b}].Modifiers")],
                Processors = [.. binding.Processors ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Bindings[{b}].Processors")],
            };
        }

        IReadOnlyList<InputProcessor> processors =
            action.Processors ?? throw Null($"definition.Contexts[{c}].Actions[{a}].Processors");
        return action with { Bindings = bindings, Processors = [.. processors] };
    }

    // Every null is reported against InputMap.Create's parameter, with the path to it in the message.
    private static ArgumentNullException Null(FormattableString path) => Null(Root, path);

    private static ArgumentNullException Null(string paramName, FormattableString path) =>
        new(paramName, string.Create(CultureInfo.InvariantCulture, $"{path.ToString(CultureInfo.InvariantCulture)} is null."));
}
