using System;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's steady-state allocation measurement (docs/design/runtime.md section 4, "Zero allocation"): the managed bytes
/// the main thread allocates over each frame, added to <see cref="AllocatedBytes"/> unless the frame is non-steady.
/// </summary>
/// <remarks>
/// A frame is non-steady when it is the first of its phase, when <see cref="MarkNonSteady"/> was called during it (the
/// loop's own causes), when a schedule's system count differs from its count before its previous run
/// (<see cref="BeforeScheduleRun"/>), or when game code marked it (<see cref="EndFrame"/>). Used on the main thread by one
/// run; not thread-safe. Allocates nothing after construction.
/// </remarks>
internal sealed class SteadyFrameMeter
{
    // Each tracked schedule's system count before its last run, by the slot the loop gave it.
    private readonly int[] _systemCounts;
    private long _start;
    private bool _nonSteady;

    // The phase of the last measured frame; null before the first.
    private HostPhase? _phase;

    /// <summary>Starts a measurement with the schedules' system counts as built before the first frame.</summary>
    /// <param name="systemCounts">Each tracked schedule's system count, by slot; copied.</param>
    public SteadyFrameMeter(ReadOnlySpan<int> systemCounts) => _systemCounts = systemCounts.ToArray();

    /// <summary>The managed bytes the steady frames allocated.</summary>
    public long AllocatedBytes { get; private set; }

    /// <summary>The number of steady frames measured.</summary>
    public long Frames { get; private set; }

    /// <summary>Starts measuring a frame: called before its pump, so the pump's allocations count.</summary>
    public void BeginFrame()
    {
        _nonSteady = false;
        _start = GC.GetAllocatedBytesForCurrentThread();
    }

    /// <summary>Marks the frame being measured as non-steady.</summary>
    public void MarkNonSteady() => _nonSteady = true;

    /// <summary>
    /// Compares a schedule's system count, read just before its run, with its count before its previous run, and marks the
    /// frame non-steady when they differ (an added system makes the run rebuild the schedule, which allocates).
    /// </summary>
    /// <param name="slot">The schedule's slot, as given to the constructor.</param>
    /// <param name="systemCount">The schedule's system count now.</param>
    public void BeforeScheduleRun(int slot, int systemCount)
    {
        if (_systemCounts[slot] != systemCount)
        {
            _systemCounts[slot] = systemCount;
            _nonSteady = true;
        }
    }

    /// <summary>
    /// Ends the frame's measurement and adds its bytes to the total unless it is non-steady. A frame that never ends (a
    /// minimised wait, a failure that stops the loop before the frame runs) isn't measured.
    /// </summary>
    /// <param name="phase">The frame's phase: the first frame of a phase is non-steady.</param>
    /// <param name="marked">Whether game or module code marked the frame non-steady.</param>
    public void EndFrame(HostPhase phase, bool marked)
    {
        long allocated = GC.GetAllocatedBytesForCurrentThread() - _start;
        bool firstOfPhase = phase != _phase;
        _phase = phase;
        if (_nonSteady || marked || firstOfPhase)
        {
            return;
        }

        AllocatedBytes += allocated;
        Frames++;
    }
}
