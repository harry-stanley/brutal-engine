using System;

namespace BrutalEngine.Audio.Internal;

/// <summary>
/// The text of an exception that a game's effect threw. Its <see cref="Exception.ToString"/> is the game's code too, so it can
/// throw itself or give nothing, and what the engine still has to do after an effect's exception must not depend on it.
/// </summary>
internal static class ExceptionText
{
    /// <summary>Gets an exception's full text, usually with its stack.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>
    /// The text; or the name of the exception's type when the text is <see langword="null"/> or empty, or making it throws.
    /// </returns>
    internal static string Full(Exception exception)
    {
        try
        {
            return exception.ToString() is { Length: > 0 } text ? text : exception.GetType().ToString();
        }
#pragma warning disable CA1031 // The text is only for a log line, and any exception from it would hide the one it describes.
        catch (Exception)
#pragma warning restore CA1031
        {
            return exception.GetType().ToString();
        }
    }
}
