using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace BrutalEngine.Cook.Assets;

/// <summary>What the command lines of the asset verbs share (docs/design/asset-pipeline.md, section 4).</summary>
internal static class AssetsArguments
{
    /// <summary>The end of each verb's usage text.</summary>
    public const string ExitCodes = """
        Exit codes (the cook tool's, plus the assets verbs' from 7 up):
           0 success          3 <assets-dir>, a source file or an --importers assembly is missing
           4 the pack, a .meta file or the cache can't be written                  5 internal error, or an importer clash
           6 --locked found a .meta file to create, move or change (nothing was written)
           7 asset errors (diagnostics name each)    8 the cache is in use by another run    9 cancelled    64 usage error
        """;

    // The most characters of an argument that a message shows.
    private const int MaxQuoted = 200;

    /// <summary>Whether <c>--help</c> is among the arguments, but not as the value of another option.</summary>
    /// <param name="args">The arguments after the verb.</param>
    /// <param name="takesValue">Whether an argument is an option of the verb that takes a value.</param>
    /// <returns>True when an argument in an option's place is exactly <c>--help</c>.</returns>
    public static bool AsksForHelp(ReadOnlySpan<string> args, Func<string, bool> takesValue)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--help")
            {
                return true;
            }

            i += takesValue(args[i]) ? 1 : 0;
        }

        return false;
    }

    /// <summary>Takes the value of an option, or of a folder, that is given once.</summary>
    /// <param name="slot">Where it goes; null until then.</param>
    /// <param name="value">The value as it was given.</param>
    /// <param name="name">What it is, for the message.</param>
    /// <returns>What is wrong with it, or null.</returns>
    public static string? Set(ref string? slot, string value, string name)
    {
        if (slot is not null)
        {
            return $"{name} is given twice.";
        }

        slot = value;
        return value.Length == 0 ? $"{name} is empty." : null;
    }

    /// <summary>Takes the value of an option that may be given several times.</summary>
    /// <param name="values">Where it goes, behind the ones before it.</param>
    /// <param name="value">The value as it was given.</param>
    /// <param name="name">What it is, for the message.</param>
    /// <returns>What is wrong with it, or null.</returns>
    public static string? Add(List<string> values, string value, string name)
    {
        values.Add(value);
        return value.Length == 0 ? $"{name} is empty." : null;
    }

    /// <summary>Puts an argument in quotes for a message of one line.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns>Its first 200 characters, with control characters as <c>\uXXXX</c> and <c>...</c> behind a longer one.</returns>
    public static string Quote(string argument)
    {
        // Not cut between the two halves of a character.
        int length = Math.Min(argument.Length, MaxQuoted);
        length -= length < argument.Length && char.IsHighSurrogate(argument[length - 1]) ? 1 : 0;
        StringBuilder quoted = new("'");
        foreach (char c in argument.AsSpan(0, length))
        {
            _ = char.IsControl(c) ? quoted.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : quoted.Append(c);
        }

        return quoted.Append(length < argument.Length ? "...'" : "'").ToString();
    }
}
