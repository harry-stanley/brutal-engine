using System;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Internal;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

/// <summary>Writes entries straight into a memory sink, and reads a log model's shown lines back as text.</summary>
internal static class LogRecords
{
    /// <summary>The timestamp entries get unless given one: 2026-12-11 10:20:30.400 UTC.</summary>
    public static readonly DateTimeOffset Time = new(2026, 12, 11, 10, 20, 30, 400, TimeSpan.Zero);

    /// <summary>Writes one entry to <paramref name="sink"/>, as a logger would.</summary>
    public static void Write(MemoryLogSink sink, LogLevel level, string message, string category = "Game", DateTimeOffset? timestamp = null) =>
        sink.Write(new LogEntry { Level = level, Category = category, Timestamp = timestamp ?? Time, Message = Encoding.UTF8.GetBytes(message) });

    /// <summary>Each shown line's message (first line only), oldest first.</summary>
    public static string[] Messages(LogPanelModel model)
    {
        string[] messages = new string[model.ShownCount];
        for (int i = 0; i < messages.Length; i++)
        {
            messages[i] = Encoding.UTF8.GetString(model.Message(i, out _));
        }

        return messages;
    }

    /// <summary>A shown line's whole text, as the window draws it: its prefix, its first line, then " …" when cut.</summary>
    public static string Line(LogPanelModel model, int line)
    {
        var text = new Utf8TextWriter(1024);
        model.WritePrefix(line, text);
        _ = text.TryEndPiece(out ReadOnlySpan<byte> prefix);
        ReadOnlySpan<byte> message = model.Message(line, out bool cut);
        return Encoding.UTF8.GetString(prefix) + Encoding.UTF8.GetString(message) + (cut ? " \u2026" : "");
    }
}
