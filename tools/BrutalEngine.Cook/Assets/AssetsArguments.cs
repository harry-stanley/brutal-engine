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
           0 success          3 <assets-dir>, a source file, an --importers assembly or a --reference-pack file is missing
           4 the pack, its manifest, a .meta file or the cache can't be written    5 internal error, or an importer clash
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
    /// <returns>
    /// Its first 200 characters, with <c>...</c> behind a longer one. A character that could break the line or reorder its text
    /// (a control character, U+2028, U+2029, U+202A to U+202E, U+2066 to U+2069) is shown as <c>\uXXXX</c>, and so is half of
    /// a surrogate pair.
    /// </returns>
    public static string Quote(string argument)
    {
        ReadOnlySpan<char> shown = Start(argument, MaxQuoted);
        return Append(new StringBuilder("'"), shown).Append(shown.Length < argument.Length ? "...'" : "'").ToString();
    }

    /// <summary>Gives the start of a text, not cut between the two halves of a character.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxLength">The most characters to give, at least 1.</param>
    /// <returns>The whole text when it isn't longer.</returns>
    public static ReadOnlySpan<char> Start(string text, int maxLength)
    {
        int length = Math.Min(text.Length, maxLength);
        return text.AsSpan(0, length - (length < text.Length && char.IsHighSurrogate(text[length - 1]) ? 1 : 0));
    }

    /// <summary>
    /// Appends a text that comes from others, with every character that could break the line or reorder it, and every half
    /// of a surrogate pair, as <c>\uXXXX</c>.
    /// </summary>
    /// <param name="line">Where the text goes.</param>
    /// <param name="text">The text.</param>
    /// <returns><paramref name="line"/>.</returns>
    public static StringBuilder Append(StringBuilder line, ReadOnlySpan<char> text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (i + 1 < text.Length && char.IsSurrogatePair(c, text[i + 1]))
            {
                _ = line.Append(c).Append(text[++i]);
            }
            else
            {
                _ = IsUnsafe(c) || char.IsSurrogate(c) ? line.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}") : line.Append(c);
            }
        }

        return line;
    }

    /// <summary>Whether a character could break a line or reorder its text, as <see cref="Quote"/> lists them.</summary>
    private static bool IsUnsafe(char c) =>
        char.IsControl(c) || c is '\u2028' or '\u2029' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');
}
