using System;
using System.Globalization;
using System.Text;

namespace BrutalEngine.Platform.Vfs;

/// <summary>
/// Quotes caller text for virtual file system error messages, so that every message quotes it the same way. Pure and
/// stateless, so safe on any thread.
/// </summary>
internal static class VfsMessageText
{
    /// <summary>The most characters of the text that <see cref="Quote"/> keeps.</summary>
    public const int MaxQuotedChars = 256;

    /// <summary>
    /// The text as an error message quotes it: at most <see cref="MaxQuotedChars"/> characters, then <c>...</c> when
    /// the text is longer, with control characters and lone surrogates written as <c>\uXXXX</c>, so that a message stays
    /// short, can't forge log lines and never carries invalid UTF-16. A surrogate pair split by the cut leaves its high
    /// half lone, so that half is escaped.
    /// </summary>
    /// <param name="text">The caller's text.</param>
    /// <returns>The quoted form, without the quotes. Allocates a new string.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static string Quote(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        ReadOnlySpan<char> shown = text.AsSpan(0, Math.Min(text.Length, MaxQuotedChars));
        StringBuilder quoted = new(shown.Length + 8);
        for (int i = 0; i < shown.Length; i++)
        {
            char c = shown[i];
            bool pairStart = char.IsHighSurrogate(c) && i + 1 < shown.Length && char.IsLowSurrogate(shown[i + 1]);
            bool pairEnd = char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(shown[i - 1]);
            if (char.IsControl(c) || (char.IsSurrogate(c) && !pairStart && !pairEnd))
            {
                quoted.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            }
            else
            {
                quoted.Append(c);
            }
        }

        if (shown.Length < text.Length)
        {
            quoted.Append("...");
        }

        return quoted.ToString();
    }
}
