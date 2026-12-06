using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Runtime.Tests.Logging;

/// <summary>
/// A disposable sink that records every entry it gets and counts its flushes, so a test can see which entries reached
/// it and whether its owner disposed it; <see cref="OnFlush"/> runs at each flush.
/// </summary>
internal sealed class RecordingSink : ILogSink, IDisposable
{
    public List<(LogLevel Level, string Category, string Message)> Entries { get; } = [];

    public Action? OnFlush { get; set; }

    public int Flushes { get; private set; }

    public bool Disposed { get; private set; }

    public List<string> Messages => Entries.ConvertAll(entry => entry.Message);

    public void Write(scoped in LogEntry entry)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Entries.Add((entry.Level, entry.Category, Encoding.UTF8.GetString(entry.Message)));
    }

    public void Flush()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Flushes++;
        OnFlush?.Invoke();
    }

    public void Dispose() => Disposed = true;
}

/// <summary>A fresh, empty folder under the temporary directory, deleted with everything in it at dispose.</summary>
internal sealed class TempFolder : IDisposable
{
    public string Path { get; } =
        Directory.CreateDirectory(System.IO.Path.Join(System.IO.Path.GetTempPath(), "BrutalEngine-LoggingTests-" + Guid.NewGuid().ToString("N"))).FullName;

    // The messages of a log file's lines ("<time> LEVEL [Category] message"), as "[Category] message", in file order.
    public static List<string> ReadLog(string path)
    {
        List<string> lines = [];
        foreach (string line in File.ReadAllLines(path))
        {
            lines.Add(line[(line.IndexOf('[', StringComparison.Ordinal))..]);
        }

        return lines;
    }

    public void Dispose()
    {
        if (Directory.Exists(Path))
        {
            Directory.Delete(Path, recursive: true);
        }
    }
}
