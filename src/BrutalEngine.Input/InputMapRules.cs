using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks, in a fixed order: the map's name, the number of contexts, the
/// number of actions, then context by context its name and its uniqueness, and action by action its name, its
/// uniqueness and the rules of <see cref="InputActionRules"/>. Allocates (the uniqueness tables and any error message);
/// not used in a frame. Stateless and thread-safe.
/// </summary>
internal static class InputMapRules
{
    /// <summary>The most contexts a map has.</summary>
    public const int MaxContexts = 64;

    /// <summary>The most actions a map has, across all its contexts.</summary>
    public const int MaxActions = 4096;

    /// <summary>The rule <see cref="IsName"/> checks, as an error message states it.</summary>
    internal const string NameGrammar = "[a-z0-9][a-z0-9._-]{0,63}";

    private const int MaxNameLength = 64;

    /// <summary>Checks a copied definition.</summary>
    /// <param name="map">The definition, with no null in it.</param>
    /// <param name="actionCount">The number of actions across all its contexts.</param>
    /// <returns>The first failure, an <see cref="ErrorKind.InvalidData"/> error, or <see langword="null"/>.</returns>
    public static EngineError? FirstError(InputMapDefinition map, int actionCount)
    {
        string mapName = map.Name;
        if (!IsName(mapName))
        {
            string quoted = InputMessageText.Quote(mapName);
            return Fail(quoted, $"name '{quoted}' doesn't match {NameGrammar}");
        }

        IReadOnlyList<InputContextDefinition> contexts = map.Contexts;
        if (contexts.Count is < 1 or > MaxContexts)
        {
            return Fail(mapName, $"{contexts.Count} contexts, expected 1 to {MaxContexts}");
        }

        if (actionCount > MaxActions)
        {
            return Fail(mapName, $"{actionCount} actions, expected at most {MaxActions}");
        }

        Dictionary<string, int> contextNames = new(contexts.Count, StringComparer.Ordinal);
        Dictionary<string, (int Context, int Action)> actionNames = new(actionCount, StringComparer.Ordinal);
        for (int c = 0; c < contexts.Count; c++)
        {
            string contextName = contexts[c].Name;
            if (!IsName(contextName))
            {
                string quoted = InputMessageText.Quote(contextName);
                return Fail(mapName, $"context '{quoted}': name '{quoted}' doesn't match {NameGrammar}");
            }

            if (!contextNames.TryAdd(contextName, c))
            {
                return Fail(
                    mapName,
                    $"context {c} '{contextName}': name '{contextName}' is already used by context {contextNames[contextName]}");
            }

            IReadOnlyList<InputActionDefinition> actions = contexts[c].Actions;
            for (int a = 0; a < actions.Count; a++)
            {
                string actionName = actions[a].Name;
                if (!IsName(actionName))
                {
                    return Fail(
                        mapName,
                        $"context '{contextName}' action {a}: name '{InputMessageText.Quote(actionName)}' doesn't match {NameGrammar}");
                }

                if (!actionNames.TryAdd(actionName, (c, a)))
                {
                    (int otherContext, int otherAction) = actionNames[actionName];
                    return Fail(
                        mapName,
                        $"context '{contextName}' action {a}: name '{actionName}' is already used by context '{contexts[otherContext].Name}' action {otherAction}");
                }

                if (InputActionRules.FirstError(actions[a]) is { } error)
                {
                    return Fail(mapName, $"context '{contextName}' action {a}{error.Place}: {error.Rule}");
                }
            }
        }

        return null;
    }

    /// <summary>Whether a text is the name of a map, a context or an action: <see cref="NameGrammar"/>. Doesn't allocate.</summary>
    /// <param name="name">The text.</param>
    /// <returns><see langword="true"/> when it is one.</returns>
    internal static bool IsName(ReadOnlySpan<char> name) // checked by hand: no Regex, so nothing is compiled or cached
    {
        if (name.Length is 0 or > MaxNameLength || !IsLetterOrDigit(name[0]))
        {
            return false;
        }

        for (int i = 1; i < name.Length; i++)
        {
            char c = name[i];
            if (!IsLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLetterOrDigit(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');

    private static EngineError Fail(string mapName, FormattableString detail) =>
        new(
            ErrorKind.InvalidData,
            string.Create(CultureInfo.InvariantCulture, $"input map '{mapName}': {detail.ToString(CultureInfo.InvariantCulture)}"));
}
