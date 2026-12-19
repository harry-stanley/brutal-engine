using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace BrutalEngine.Cook.Archive;

/// <summary>
/// The time every entry gets: <c>--mtime</c>, else <c>SOURCE_DATE_EPOCH</c>, else 1980-01-01T00:00:00Z. Both sources
/// must be whole Unix seconds in the range a zip entry can hold, whatever the format, so one command line means the
/// same time in both formats.
/// </summary>
internal static class ArchiveTime
{
    /// <summary>1980-01-01T00:00:00Z, the earliest time a zip entry can hold, and the default.</summary>
    public const long Earliest = 315532800;

    /// <summary>2107-12-31T23:59:59Z, the latest time a zip entry can hold.</summary>
    public const long Latest = 4354819199;

    /// <summary>The environment variable read when <c>--mtime</c> isn't given.</summary>
    public const string SourceDateEpoch = "SOURCE_DATE_EPOCH";

    private const string Range = "whole Unix seconds from 315532800 (1980-01-01) to 4354819199 (2107-12-31)";

    /// <summary>Parses a time given as decimal digits only (no sign, space or exponent).</summary>
    /// <param name="text">The text.</param>
    /// <param name="seconds">The time in Unix seconds when this returns true.</param>
    /// <returns>True when <paramref name="text"/> is digits only and in range.</returns>
    public static bool TryParse(string text, out long seconds) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds is >= Earliest and <= Latest;

    /// <summary>The error for a time that <see cref="TryParse"/> rejects.</summary>
    /// <param name="source">What gave the time: <c>--mtime</c> or <c>SOURCE_DATE_EPOCH</c>.</param>
    /// <param name="text">The rejected text.</param>
    /// <returns>One sentence naming the source, the text and the accepted range.</returns>
    public static string Invalid(string source, string text) => $"{source} '{text}' must be {Range}.";

    /// <summary>Picks the time: <paramref name="option"/>, else <c>SOURCE_DATE_EPOCH</c>, else <see cref="Earliest"/>.</summary>
    /// <param name="option">The <c>--mtime</c> value, already parsed, or null.</param>
    /// <param name="environment">Reads an environment variable; called only when <paramref name="option"/> is null.</param>
    /// <param name="seconds">The time in Unix seconds when this returns true.</param>
    /// <param name="error">On failure, one sentence naming the problem; otherwise null.</param>
    /// <returns>
    /// False when <c>SOURCE_DATE_EPOCH</c> is read and isn't valid; an empty value counts as unset.
    /// </returns>
    public static bool TryResolve(long? option, Func<string, string?> environment, out long seconds, [NotNullWhen(false)] out string? error)
    {
        error = null;
        if (option is long given)
        {
            seconds = given;
            return true;
        }

        string? epoch = environment(SourceDateEpoch);
        if (string.IsNullOrEmpty(epoch))
        {
            seconds = Earliest;
            return true;
        }

        if (TryParse(epoch, out seconds))
        {
            return true;
        }

        error = Invalid(SourceDateEpoch, epoch);
        return false;
    }
}
