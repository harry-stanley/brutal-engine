using System.Globalization;

namespace BrutalEngine.Cook.Archive;

/// <summary>
/// The time every entry gets, given as whole Unix seconds in the range a zip entry can hold.
/// </summary>
internal static class ArchiveTime
{
    /// <summary>1980-01-01T00:00:00Z, the earliest time a zip entry can hold, and the default.</summary>
    public const long Earliest = 315532800;

    /// <summary>2107-12-31T23:59:59Z, the latest time a zip entry can hold.</summary>
    public const long Latest = 4354819199;

    private const string Range = "whole Unix seconds from 315532800 (1980-01-01) to 4354819199 (2107-12-31)";

    /// <summary>Parses a time given as decimal digits only (no sign, space or exponent).</summary>
    /// <param name="text">The text.</param>
    /// <param name="seconds">The time in Unix seconds when this returns true.</param>
    /// <returns>True when <paramref name="text"/> is digits only and in range.</returns>
    public static bool TryParse(string text, out long seconds) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds is >= Earliest and <= Latest;

    /// <summary>The error for a time that <see cref="TryParse"/> rejects.</summary>
    /// <param name="source">What gave the time, such as <c>--mtime</c>.</param>
    /// <param name="text">The rejected text.</param>
    /// <returns>One sentence naming the source, the text and the accepted range.</returns>
    public static string Invalid(string source, string text) => $"{source} '{text}' must be {Range}.";
}
