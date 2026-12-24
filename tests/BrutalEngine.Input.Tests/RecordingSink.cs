using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Input.Tests;

/// <summary>Keeps every log entry as <c>Level Category: message</c>.</summary>
internal sealed class RecordingSink : ILogSink
{
    public List<string> Entries { get; } = [];

    /// <summary>Thrown by every write, once the entry is kept. A logger lets only an <see cref="OutOfMemoryException"/> through.</summary>
    public Exception? Failure { get; init; }

    public void Write(scoped in LogEntry entry)
    {
        Entries.Add($"{entry.Level} {entry.Category}: {Encoding.UTF8.GetString(entry.Message)}");
        if (Failure is not null)
        {
            throw Failure;
        }
    }

    public void Flush()
    {
    }
}
