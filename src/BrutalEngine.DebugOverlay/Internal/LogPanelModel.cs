using System;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The lines the log window shows, computed apart from the ImGui calls that draw them (docs/design/debug-overlay.md
/// section 5, "Log" and "Panel models are pure"): a copy of the log tail, the indices of the records at or above the
/// minimum level, each shown line's text and the dropped count.
/// </summary>
/// <remarks>
/// The copy is a <see cref="MemoryLogRecord"/> array and a message buffer at the sink's capacities, so a
/// <see cref="Copy"/> always receives every entry the sink holds; the index buffer has one slot per record. Not
/// thread-safe: use it on one thread. Only the constructor allocates.
/// </remarks>
internal sealed class LogPanelModel
{
    private readonly MemoryLogRecord[] _records;
    private readonly byte[] _messages;
    private readonly int[] _shown;
    private int _count;
    private int _shownCount;
    private long _dropped;
    private LogLevel _minimumLevel = LogLevel.Information;

    /// <param name="capacityEntries">The records the copy holds: the sink's <see cref="MemoryLogSink.CapacityEntries"/>.</param>
    /// <param name="capacityBytes">The message bytes the copy holds: the sink's <see cref="MemoryLogSink.CapacityBytes"/>.</param>
    public LogPanelModel(int capacityEntries, int capacityBytes) =>
        (_records, _messages, _shown) = (new MemoryLogRecord[capacityEntries], new byte[capacityBytes], new int[capacityEntries]);

    /// <summary>Gets the number of records the copy holds.</summary>
    public int CapacityEntries => _records.Length;

    /// <summary>Gets the number of message bytes the copy holds.</summary>
    public int CapacityBytes => _messages.Length;

    /// <summary>Gets the number of records the last <see cref="Copy"/> took: 0 before the first.</summary>
    public int Count => _count;

    /// <summary>Gets the number of shown lines: the copied records at or above <see cref="MinimumLevel"/>.</summary>
    public int ShownCount => _shownCount;

    /// <summary>Gets the sink's <see cref="MemoryLogSink.DroppedCount"/> as the last <see cref="Copy"/> read it.</summary>
    public long Dropped => _dropped;

    /// <summary>Gets or sets the lowest level shown; setting it filters the copy again.</summary>
    /// <value><see cref="LogLevel.Information"/> at first; <see cref="LogLevel.Trace"/> to <see cref="LogLevel.Critical"/>.</value>
    public LogLevel MinimumLevel
    {
        get => _minimumLevel;
        set
        {
            _minimumLevel = value;
            Filter();
        }
    }

    /// <summary>Copies the sink's entries, oldest first, and its dropped count, then filters them.</summary>
    /// <param name="sink">The sink whose capacities sized this model.</param>
    public void Copy(MemoryLogSink sink)
    {
        _count = sink.CopyTo(_records, _messages);
        _dropped = sink.DroppedCount;
        Filter();
    }

    /// <summary>Gets a shown line's level.</summary>
    /// <param name="line">The line, from 0 (the oldest shown) to <see cref="ShownCount"/> - 1.</param>
    public LogLevel Level(int line) => _records[_shown[line]].Level;

    /// <summary>
    /// Appends a shown line's text before its message to the open piece of <paramref name="text"/>:
    /// <c>HH:mm:ss.fff LEVEL [Category] </c>, the time in UTC, the level as the log file's four-letter token.
    /// </summary>
    /// <param name="line">The line, from 0 (the oldest shown) to <see cref="ShownCount"/> - 1.</param>
    /// <param name="text">The writer.</param>
    public void WritePrefix(int line, Utf8TextWriter text)
    {
        ref readonly MemoryLogRecord record = ref _records[_shown[line]];
        text.AppendUtcTime(record.Timestamp);
        text.Append(" "u8);
        text.Append(LevelToken(record.Level));
        text.Append(" ["u8);
        text.Append(record.Category);
        text.Append("] "u8);
    }

    /// <summary>Gets a shown line's message up to its first line break: a slice of the copied message buffer.</summary>
    /// <param name="line">The line, from 0 (the oldest shown) to <see cref="ShownCount"/> - 1.</param>
    /// <param name="cut">Whether text other than line breaks follows the first line break.</param>
    /// <returns>The first line, valid until the next <see cref="Copy"/>.</returns>
    public ReadOnlySpan<byte> Message(int line, out bool cut) => FirstLine(_records[_shown[line]].Message.Span, out cut);

    /// <summary>Appends <c>N dropped</c>, N being <see cref="Dropped"/>, to the open piece of <paramref name="text"/>.</summary>
    /// <param name="text">The writer.</param>
    public void WriteDropped(Utf8TextWriter text)
    {
        text.Append(_dropped);
        text.Append(" dropped"u8);
    }

    /// <summary>Gets a message's first line: the bytes before its first <c>\n</c> or <c>\r</c>.</summary>
    /// <param name="message">The message, valid UTF-8.</param>
    /// <param name="cut">Whether text other than line breaks follows the first line break.</param>
    /// <returns>The first line: all of <paramref name="message"/> when it has no line break.</returns>
    public static ReadOnlySpan<byte> FirstLine(ReadOnlySpan<byte> message, out bool cut)
    {
        int end = message.IndexOfAny((byte)'\n', (byte)'\r');
        if (end < 0)
        {
            cut = false;
            return message;
        }

        cut = message[end..].IndexOfAnyExcept((byte)'\n', (byte)'\r') >= 0;
        return message[..end];
    }

    /// <summary>Gets a level's name for the minimum-level menu, as a NUL-terminated UTF-8 literal.</summary>
    /// <param name="level">A level from <see cref="LogLevel.Trace"/> to <see cref="LogLevel.Critical"/>.</param>
    public static ReadOnlySpan<byte> LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "Trace"u8,
        LogLevel.Debug => "Debug"u8,
        LogLevel.Information => "Information"u8,
        LogLevel.Warning => "Warning"u8,
        LogLevel.Error => "Error"u8,
        _ => "Critical"u8,
    };

    // The log file's level tokens (docs/design/logging.md, "Line format").
    private static ReadOnlySpan<byte> LevelToken(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRCE"u8,
        LogLevel.Debug => "DBUG"u8,
        LogLevel.Information => "INFO"u8,
        LogLevel.Warning => "WARN"u8,
        LogLevel.Error => "EROR"u8,
        _ => "CRIT"u8,
    };

    // Fills the index buffer with the copied records at or above the minimum level, oldest first.
    private void Filter()
    {
        int shown = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_records[i].Level >= _minimumLevel)
            {
                _shown[shown++] = i;
            }
        }

        _shownCount = shown;
    }
}
