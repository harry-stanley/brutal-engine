using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// The rules <see cref="InputMap.Create"/> checks, in a fixed order: the map's name, then context by context its
/// name, followed by its actions' names one by one. Allocates (any error message); not used in a frame. Stateless and
/// thread-safe.
/// </summary>
internal static class InputMapRules
{
    private const int MaxNameLength = 64;
    private const string NameGrammar = "[a-z0-9][a-z0-9._-]{0,63}";

    /// <summary>Checks a copied definition.</summary>
    /// <param name="map">The definition, with no null in it.</param>
    /// <returns>The first failure, an <see cref="ErrorKind.InvalidData"/> error, or <see langword="null"/>.</returns>
    public static EngineError? FirstError(InputMapDefinition map)
    {
        string mapName = map.Name;
        if (!IsName(mapName))
        {
            return Fail(mapName, $"name '{mapName}' doesn't match {NameGrammar}");
        }

        IReadOnlyList<InputContextDefinition> contexts = map.Contexts;
        for (int c = 0; c < contexts.Count; c++)
        {
            string contextName = contexts[c].Name;
            if (!IsName(contextName))
            {
                return Fail(mapName, $"context '{contextName}': name '{contextName}' doesn't match {NameGrammar}");
            }

            IReadOnlyList<InputActionDefinition> actions = contexts[c].Actions;
            for (int a = 0; a < actions.Count; a++)
            {
                string actionName = actions[a].Name;
                if (!IsName(actionName))
                {
                    return Fail(
                        mapName, $"context '{contextName}' action {a}: name '{actionName}' doesn't match {NameGrammar}");
                }
            }
        }

        return null;
    }

    // [a-z0-9][a-z0-9._-]{0,63}, checked by hand: no Regex, so nothing is compiled or cached.
    private static bool IsName(string name)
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
