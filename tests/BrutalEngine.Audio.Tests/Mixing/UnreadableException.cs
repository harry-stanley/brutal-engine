using System;

namespace BrutalEngine.Audio.Tests.Mixing;

/// <summary>
/// An exception as a game can write it, whose text can't be had: <see cref="ToString"/> throws, or gives null or nothing.
/// </summary>
internal sealed class UnreadableException(string text) : Exception
{
    public override string ToString() => text switch
    {
        "throws" => throw new InvalidOperationException("The exception has no text."),
        "null" => null!,
        _ => string.Empty,
    };
}
