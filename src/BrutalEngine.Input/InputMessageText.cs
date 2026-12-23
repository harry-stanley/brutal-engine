using System;
using System.Buffers;
using System.Globalization;
using System.Text;

namespace BrutalEngine.Input;

/// <summary>
/// Quotes text that a game or a file supplies for input error messages, so that every message quotes it the same way.
/// Stateless and thread-safe.
/// </summary>
internal static class InputMessageText
{
    /// <summary>The most characters of a text that <see cref="Quote"/> keeps, unless it is given another limit.</summary>
    public const int MaxQuotedChars = 256;

    /// <summary>
    /// The text as an error message quotes it: at most <paramref name="maxChars"/> characters, then <c>...</c> when the
    /// text is longer, with control characters and lone surrogates written as <c>\uXXXX</c>. So a message stays short,
    /// can't forge log lines and never carries invalid UTF-16. The cut can split a surrogate pair, whose high half is
    /// then lone and escaped.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="maxChars">The most characters to keep, above 0. An escaped one is written as 6.</param>
    /// <returns>The quoted form, without quotes around it. Allocates a new string.</returns>
    public static string Quote(string text, int maxChars = MaxQuotedChars)
    {
        ReadOnlySpan<char> shown = text.AsSpan(0, Math.Min(text.Length, maxChars));
        StringBuilder quoted = new(shown.Length + 8);
        while (!shown.IsEmpty)
        {
            // Every control character is one UTF-16 unit, and so is what fails to decode: a lone surrogate.
            bool escaped = Rune.DecodeFromUtf16(shown, out Rune rune, out int used) != OperationStatus.Done || Rune.IsControl(rune);
            _ = escaped
                ? quoted.Append(CultureInfo.InvariantCulture, $"\\u{(int)shown[0]:X4}")
                : quoted.Append(shown[..used]);
            shown = shown[used..];
        }

        return text.Length > maxChars ? quoted.Append("...").ToString() : quoted.ToString();
    }
}
