using System;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Panels;

public sealed class LogPanelModelTests
{
    private static readonly LogLevel[] _levels = [LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical];

    public static TheoryData<LogLevel, LogLevel> LevelPairs()
    {
        var data = new TheoryData<LogLevel, LogLevel>();
        foreach (LogLevel minimum in _levels)
        {
            foreach (LogLevel level in _levels)
            {
                data.Add(minimum, level);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LevelPairs))]
    public void MinimumLevel_Filters(LogLevel minimum, LogLevel level)
    {
        var sink = new MemoryLogSink(16, 4096);
        LogRecords.Write(sink, level, "target");
        foreach (LogLevel other in _levels)
        {
            LogRecords.Write(sink, other, other.ToString());
        }

        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes) { MinimumLevel = minimum };
        model.Copy(sink);

        // The target is shown exactly when its level is at or above the minimum; so is each level's own record.
        string[] expected = [.. (level >= minimum ? ["target"] : Array.Empty<string>()), .. _levels.Where(l => l >= minimum).Select(l => l.ToString())];
        Assert.Equal(expected, LogRecords.Messages(model));
        Assert.Equal(7, model.Count);
        Assert.Equal(expected.Length, model.ShownCount);
        Assert.All(Enumerable.Range(0, model.ShownCount), i => Assert.True(model.Level(i) >= minimum));
    }

    [Fact]
    public void MinimumLevel_DefaultsToInformation()
    {
        var sink = new MemoryLogSink(16, 4096);
        foreach (LogLevel level in _levels)
        {
            LogRecords.Write(sink, level, level.ToString());
        }

        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);

        Assert.Equal(LogLevel.Information, model.MinimumLevel);
        Assert.Equal(["Information", "Warning", "Error", "Critical"], LogRecords.Messages(model));
    }

    [Fact]
    public void MinimumLevel_SetAfterCopy_FiltersAgain()
    {
        var sink = new MemoryLogSink(16, 4096);
        foreach (LogLevel level in _levels)
        {
            LogRecords.Write(sink, level, level.ToString());
        }

        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);

        // Lowering, then raising: the same copy, filtered again each time, without a new Copy.
        model.MinimumLevel = LogLevel.Trace;
        Assert.Equal(6, model.ShownCount);
        model.MinimumLevel = LogLevel.Error;
        Assert.Equal(["Error", "Critical"], LogRecords.Messages(model));
    }

    [Fact]
    public void Copy_TakesEveryEntryOfAFullSink()
    {
        // Entries and bytes both at the sink's capacity: 3 entries of 20, 20 and 24 bytes in 64.
        var sink = new MemoryLogSink(3, 64);
        LogRecords.Write(sink, LogLevel.Information, "dropped first entry!");
        LogRecords.Write(sink, LogLevel.Information, new string('a', 20));
        LogRecords.Write(sink, LogLevel.Information, new string('b', 20));
        LogRecords.Write(sink, LogLevel.Information, new string('c', 24));

        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);

        Assert.Equal(3, model.Count);
        Assert.Equal([new string('a', 20), new string('b', 20), new string('c', 24)], LogRecords.Messages(model));
    }

    [Theory]
    [InlineData("first\nsecond", "first", true)]
    [InlineData("break at the end\n", "break at the end", false)]
    [InlineData("crlf\r\nnext", "crlf", true)]
    [InlineData("only breaks after\r\n\n", "only breaks after", false)]
    [InlineData("carriage return\rnext", "carriage return", true)]
    [InlineData("caf\u00e9\nmore", "caf\u00e9", true)]
    [InlineData("x\n\u20ac", "x", true)]
    [InlineData("\nleading", "", true)]
    [InlineData("no break \u00e9\u20ac", "no break \u00e9\u20ac", false)]
    [InlineData("", "", false)]
    public void FirstLine_CutWithEllipsis(string message, string shown, bool cut)
    {
        var sink = new MemoryLogSink(4, 256);
        LogRecords.Write(sink, LogLevel.Information, message);
        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);

        ReadOnlySpan<byte> line = model.Message(0, out bool wasCut);

        Assert.Equal(Encoding.UTF8.GetBytes(shown), line.ToArray());
        Assert.Equal(cut, wasCut);
        Assert.EndsWith(cut ? shown + " \u2026" : shown, LogRecords.Line(model, 0), StringComparison.Ordinal);
        Assert.Equal(Encoding.UTF8.GetBytes(shown), LogPanelModel.FirstLine(Encoding.UTF8.GetBytes(message), out bool staticCut).ToArray());
        Assert.Equal(cut, staticCut);
    }

    [Theory]
    [InlineData(LogLevel.Trace, "02:34:05.007 TRCE [Render] drawn")]
    [InlineData(LogLevel.Debug, "02:34:05.007 DBUG [Render] drawn")]
    [InlineData(LogLevel.Information, "02:34:05.007 INFO [Render] drawn")]
    [InlineData(LogLevel.Warning, "02:34:05.007 WARN [Render] drawn")]
    [InlineData(LogLevel.Error, "02:34:05.007 EROR [Render] drawn")]
    [InlineData(LogLevel.Critical, "02:34:05.007 CRIT [Render] drawn")]
    public void Line_FormatsUtcTimestampLevelAndCategory(LogLevel level, string expected)
    {
        // 08:04:05.007 at +05:30 is 02:34:05.007 UTC: hours and milliseconds padded.
        var sink = new MemoryLogSink(4, 256);
        LogRecords.Write(sink, level, "drawn", "Render", new DateTimeOffset(2026, 12, 11, 8, 4, 5, 7, TimeSpan.FromMinutes(330)));
        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes) { MinimumLevel = LogLevel.Trace };
        model.Copy(sink);

        // A current culture whose time and decimal separators differ: the line must not use them.
        CultureInfo saved = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.TimeSeparator = "-";
        culture.NumberFormat.NumberDecimalSeparator = ",";
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(expected, LogRecords.Line(model, 0));
            Assert.Equal(level, model.Level(0));
        }
        finally
        {
            CultureInfo.CurrentCulture = saved;
        }
    }

    [Fact]
    public void Line_EncodesNonAsciiCategory()
    {
        var sink = new MemoryLogSink(4, 256);
        LogRecords.Write(sink, LogLevel.Warning, "m", "R\u00e9seau");
        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);

        Assert.Equal("10:20:30.400 WARN [R\u00e9seau] m", LogRecords.Line(model, 0));
    }

    [Fact]
    public void Dropped_IsShown()
    {
        var sink = new MemoryLogSink(4, 256);
        var model = new LogPanelModel(sink.CapacityEntries, sink.CapacityBytes);
        model.Copy(sink);
        Assert.Equal("0 dropped", Dropped(model));

        for (int i = 0; i < 7; i++)
        {
            LogRecords.Write(sink, LogLevel.Information, $"entry {i}");
        }

        // Read at the copy, not live: 3 of the 7 were dropped for a capacity of 4.
        Assert.Equal("0 dropped", Dropped(model));
        model.Copy(sink);
        Assert.Equal(3, model.Dropped);
        Assert.Equal("3 dropped", Dropped(model));
    }

    [Theory]
    [InlineData(LogLevel.Trace, "Trace")]
    [InlineData(LogLevel.Debug, "Debug")]
    [InlineData(LogLevel.Information, "Information")]
    [InlineData(LogLevel.Warning, "Warning")]
    [InlineData(LogLevel.Error, "Error")]
    [InlineData(LogLevel.Critical, "Critical")]
    public void LevelName_IsNulTerminatedUtf8(LogLevel level, string name)
    {
        ReadOnlySpan<byte> bytes = LogPanelModel.LevelName(level);

        // ImGui reads the menu's names as C strings, so the byte after each must be its NUL.
        Assert.Equal(Encoding.UTF8.GetBytes(name), bytes.ToArray());
        Assert.Equal(0, Unsafe.Add(ref MemoryMarshal.GetReference(bytes), bytes.Length));
    }

    private static string Dropped(LogPanelModel model)
    {
        var text = new Utf8TextWriter(64);
        model.WriteDropped(text);
        Assert.True(text.TryEndPiece(out ReadOnlySpan<byte> piece));
        return Encoding.UTF8.GetString(piece);
    }
}
