using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Audio.Sdl3.Tests;

/// <summary>Keeps every log line as <c>Level Category: message</c>.</summary>
internal sealed class RecordingSink : ILogSink
{
    public List<string> Entries { get; } = [];

    public void Write(scoped in LogEntry entry) =>
        Entries.Add($"{entry.Level} {entry.Category}: {Encoding.UTF8.GetString(entry.Message)}");

    public void Flush()
    {
    }
}
