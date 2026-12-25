using System;

namespace BrutalEngine.Assets.Internal;

/// <summary>
/// The text of an exception that a loader or an importer threw. Its <see cref="Exception.Message"/> and
/// <see cref="Exception.ToString"/> are the game's code too, so they can throw themselves or give nothing, and what the
/// database still has to do after such an exception must not depend on them.
/// </summary>
internal static class ExceptionText
{
    /// <summary>Gets an exception's message.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>
    /// The message; or the name of the exception's type when the message is <see langword="null"/> or empty, or reading it
    /// throws.
    /// </returns>
    internal static string Message(Exception exception) => Read(exception, static e => e.Message);

    /// <summary>Gets an exception's full text, usually with its stack.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>
    /// The text; or the name of the exception's type when the text is <see langword="null"/> or empty, or making it throws.
    /// </returns>
    internal static string Full(Exception exception) => Read(exception, static e => e.ToString());

    /// <summary>Cuts a text that is too long.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxChars">The most characters to keep, at least 1.</param>
    /// <returns>The start of the text, one character shorter when it would end in the first half of a surrogate pair.</returns>
    internal static string Cut(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..(char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars)];

    private static string Read(Exception exception, Func<Exception, string> read)
    {
        try
        {
            return read(exception) is { Length: > 0 } text ? text : exception.GetType().ToString();
        }
#pragma warning disable CA1031 // The text is only for a log line or an error's message, and any exception from it would hide the one it describes.
        catch (Exception)
#pragma warning restore CA1031
        {
            return exception.GetType().ToString();
        }
    }
}
