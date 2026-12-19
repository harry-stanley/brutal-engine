using System;
using System.IO;

namespace BrutalEngine.Cook.Archive;

/// <summary>A file in the archived folder couldn't be read, as opposed to the archive not being writable.</summary>
internal sealed class ArchiveInputException : IOException
{
    /// <summary>Initializes a new instance of the <see cref="ArchiveInputException"/> class.</summary>
    /// <param name="message">One sentence naming the file and the reason.</param>
    /// <param name="inner">The exception the read threw.</param>
    public ArchiveInputException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
