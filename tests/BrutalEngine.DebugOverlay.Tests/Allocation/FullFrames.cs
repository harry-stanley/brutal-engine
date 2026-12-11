using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay.Tests.Panels;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Tests.Allocation;

/// <summary>
/// Whole overlay frames for the allocation and arena rows: a full log tail of every level, three schedules, and every
/// GPU state in turn; each frame is <c>BeginFrame</c>, <c>Layout</c> and <c>Record</c> into a device frame on the fake
/// backend. Counts the managed bytes the overlay's three calls allocate, nothing else.
/// </summary>
internal sealed class FullFrames : IDisposable
{
    private static readonly LogLevel[] _levels = [LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical];

    private readonly OverlayFixture _fixture;
    private readonly TextureHandle _texture;
    private readonly OverlayTarget _target;
    private readonly OverlayScheduleTimings[] _schedules = LayoutStateTests.Schedules();
    private readonly PassTiming[] _passes;
    private readonly byte[][] _messages = [.. _levels.Select((l, i) => System.Text.Encoding.UTF8.GetBytes(i % 2 == 0 ? $"{l} entry" : $"{l} entry\nwith a second line"))];

    public FullFrames(OverlayFixture fixture, Overlay overlay, MemoryLogSink sink)
    {
        (_fixture, Overlay, Sink) = (fixture, overlay, sink);
        _texture = fixture.Device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 800, Height = 600, Usage = TextureUsage.ColorTarget }).Value;
        _target = new OverlayTarget(fixture.Device.GetDefaultView(_texture), 800, 600, TextureFormat.Rgba8Unorm);
        _passes = [new(0, fixture.Device.CreateDebugLabel("Sprites"), 1.25), new(2, fixture.Device.CreateDebugLabel("DebugOverlay"), 0.5)];

        // Full: more entries than the sink holds, so it drops from the first frame on.
        for (int i = 0; i <= sink.CapacityEntries; i++)
        {
            WriteEntry(i);
        }
    }

    public Overlay Overlay { get; }

    public MemoryLogSink Sink { get; }

    /// <summary>Record calls that didn't succeed.</summary>
    public int RecordFailures { get; private set; }

    /// <summary>Record calls that recorded at least one draw.</summary>
    public int FramesDrawn { get; private set; }

    /// <summary>
    /// Runs one frame: a new entry of the frame's level and a minimum level that cycles through every level (both outside
    /// the count), then the overlay's three calls, with the GPU state cycling unavailable, pending, passes.
    /// </summary>
    /// <returns>The managed bytes the overlay's <c>BeginFrame</c>, <c>Layout</c> and <c>Record</c> allocated.</returns>
    public long Run(int frame)
    {
        WriteEntry(frame);
        if (Overlay.LogPanel.Model is { } model)
        {
            model.MinimumLevel = _levels[frame % _levels.Length];
        }

        var input = new OverlayInput { Events = default, Delta = TimeSpan.FromTicks(160_000 + (frame % 7 * 1_000)) };

        long before = GC.GetAllocatedBytesForCurrentThread();
        Overlay.BeginFrame(input);
        Overlay.Layout(new OverlayStats
        {
            FixedSteps = frame % 3,
            SpiralCount = frame,
            Schedules = _schedules,
            GpuTimingAvailable = frame % 3 != 0,
            GpuFrameNumber = frame % 3 == 2 ? frame : 0,
            GpuPasses = _passes,
        });
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        _ = _fixture.Device.BeginFrame(out CommandList commands);
        before = GC.GetAllocatedBytesForCurrentThread();
        Result<OverlayRecordStats> recorded = Overlay.Record(commands, _target);
        allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        _ = _fixture.Device.SubmitFrame(commands);

        if (!recorded.TryGetValue(out OverlayRecordStats stats))
        {
            RecordFailures++;
        }
        else if (stats.DrawCalls > 0)
        {
            FramesDrawn++;
        }

        return allocated;
    }

    public void Dispose() => _fixture.Device.Destroy(_texture);

    private void WriteEntry(int index)
    {
        int level = index % _levels.Length;
        Sink.Write(new LogEntry { Level = _levels[level], Category = "Game", Timestamp = LogRecords.Time.AddMilliseconds(index), Message = _messages[level] });
    }
}
