using System;
using BrutalEngine.World;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The numbers the frame-timings window shows, computed apart from the ImGui calls that draw them
/// (docs/design/debug-overlay.md section 5, "Panel models are pure"): the frame history and its statistics, and each
/// schedule's summary and system rows.
/// </summary>
/// <remarks>
/// The history is a ring of the last <see cref="Capacity"/> frame deltas in milliseconds, as <see cref="float"/>s, which
/// only <see cref="Push"/> fills. Not thread-safe: use it on one thread. Only the constructor allocates.
/// </remarks>
internal sealed class TimingPanelModel
{
    private readonly float[] _deltas;
    private int _count;
    private int _next;
    private TimeSpan _last;

    /// <param name="capacity">The number of deltas the history keeps, at least 1.</param>
    public TimingPanelModel(int capacity) => _deltas = new float[capacity];

    /// <summary>Gets the number of deltas the history keeps.</summary>
    public int Capacity => _deltas.Length;

    /// <summary>Gets the number of deltas in the history: those pushed, at most <see cref="Capacity"/>.</summary>
    public int Count => _count;

    /// <summary>
    /// Gets the history's values in milliseconds for <c>PlotLines</c>, oldest first from <see cref="Offset"/>, wrapping
    /// at the end: the filled part only.
    /// </summary>
    public ReadOnlySpan<float> Deltas => _deltas.AsSpan(0, _count);

    /// <summary>Gets the index of the oldest value in <see cref="Deltas"/>: 0 until the ring is full.</summary>
    public int Offset => _count < _deltas.Length ? 0 : _next;

    /// <summary>Adds a frame's delta, replacing the oldest once the history is full.</summary>
    public void Push(TimeSpan delta)
    {
        _last = delta;
        _deltas[_next] = (float)delta.TotalMilliseconds;
        _next = (_next + 1) % _deltas.Length;
        _count = Math.Min(_count + 1, _deltas.Length);
    }

    /// <summary>Summarises the history and the last pushed delta.</summary>
    /// <returns>
    /// The last delta in milliseconds, exact, and its rate (0 for a delta that isn't positive); the minimum, average and
    /// maximum of the deltas in the history; and their count. All 0 before the first <see cref="Push"/>.
    /// </returns>
    public FrameSummary Summarise()
    {
        ReadOnlySpan<float> deltas = Deltas;
        double min = deltas.IsEmpty ? 0 : double.MaxValue;
        double max = deltas.IsEmpty ? 0 : double.MinValue;
        double sum = 0;
        foreach (float delta in deltas)
        {
            (min, max, sum) = (Math.Min(min, delta), Math.Max(max, delta), sum + delta);
        }

        double last = _last.TotalMilliseconds;
        return new FrameSummary(last, last > 0 ? 1000 / last : 0, min, deltas.IsEmpty ? 0 : sum / deltas.Length, max, deltas.Length);
    }

    /// <summary>Summarises one schedule's timings.</summary>
    /// <returns>
    /// Its name, its runs this frame, whether its table is labelled as the last step's (the schedule named
    /// <see cref="ScheduleLabel.FixedUpdate"/>'s name, whatever its runs), its system count and the sum of its systems'
    /// milliseconds.
    /// </returns>
    public static ScheduleSummary Summarise(in OverlayScheduleTimings schedule)
    {
        double sum = 0;
        foreach (SystemTiming system in schedule.Systems.Span)
        {
            sum += system.Elapsed.TotalMilliseconds;
        }

        bool lastStep = string.Equals(schedule.Name, ScheduleLabel.FixedUpdate.Name, StringComparison.Ordinal);
        return new ScheduleSummary(schedule.Name, schedule.Runs, lastStep, schedule.Systems.Length, sum);
    }

    /// <summary>One row of a schedule's system table, in execution order.</summary>
    /// <param name="schedule">The schedule.</param>
    /// <param name="index">The system's place in the schedule's run order, from 0.</param>
    /// <returns>The system's name and its milliseconds in its last run.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the schedule's systems.</exception>
    public static SystemRow System(in OverlayScheduleTimings schedule, int index)
    {
        SystemTiming system = schedule.Systems.Span[index];
        return new SystemRow(system.Name, system.Elapsed.TotalMilliseconds);
    }
}
