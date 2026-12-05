using System;

namespace BrutalEngine.Runtime.Tests.Crash;

/// <summary>A game exception type whose <see cref="ToString"/> override throws.</summary>
internal sealed class ToStringThrowsException(string message) : Exception(message)
{
    public override string ToString() => throw new NotSupportedException("ToString is broken.");
}

/// <summary>A game exception type whose <see cref="ToString"/> and <see cref="Message"/> overrides both throw.</summary>
internal sealed class MessageAlsoThrowsException : Exception
{
    public override string Message => throw new InvalidOperationException("Message is broken.");

    public override string ToString() => throw new NotSupportedException("ToString is broken.");
}
