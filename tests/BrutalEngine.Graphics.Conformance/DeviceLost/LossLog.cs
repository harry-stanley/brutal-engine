using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.DeviceLost;

/// <summary>
/// A logger for a device the test makes lose itself. A loss logs one <c>Error</c> line by design (docs/design/graphics.md
/// section 12), which the fixture's log rule would report, so such a device logs here instead, and <see cref="Check"/>
/// applies the same rule (<see cref="ValidationGuard.CheckLog"/>) to every record but the loss lines the test announced
/// with <see cref="ExpectLossLine"/>, which must all be there, in order.
/// </summary>
/// <remarks>Made, used and checked on the test's thread.</remarks>
internal sealed class LossLog : IDisposable
{
    private readonly MemoryLogSink _sink = new(ConformanceFixture.LogCapacity, 1 << 20);
    private readonly List<string> _expected = [];

    public LossLog() => Logger = new Logger(new LoggerOptions { Sinks = [_sink] });

    /// <summary>Gets the logger to give the device.</summary>
    public Logger Logger { get; }

    /// <summary>Announces that the device logs one loss line for <paramref name="operation"/>, which the rule then allows.</summary>
    public void ExpectLossLine(string operation) => _expected.Add($"Device lost in {operation}: ");

    /// <summary>Disposes the logger; call it after the device is disposed. Idempotent.</summary>
    public void Dispose() => Logger.Dispose();

    /// <summary>Disposes the logger, then applies the log rule; call it after the device is disposed.</summary>
    public void Check()
    {
        Dispose();
        var records = new MemoryLogRecord[_sink.CapacityEntries];
        int count = _sink.CopyTo(records, new byte[_sink.CapacityBytes]);
        List<MemoryLogRecord> kept = [];
        int matched = 0;
        for (int i = 0; i < count; i++)
        {
            if (matched < _expected.Count && records[i].Level == LogLevel.Error && Encoding.UTF8.GetString(records[i].Message.Span).StartsWith(_expected[matched], StringComparison.Ordinal))
            {
                matched++;
                continue;
            }

            kept.Add(records[i]);
        }

        List<string> violations = [];
        ValidationGuard.CheckLog(kept.ToArray(), _sink.DroppedCount, violations);
        Assert.True(matched == _expected.Count, $"{matched} of the expected loss lines were logged: {string.Join(", ", _expected)}");
        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }
}
