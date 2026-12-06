using System;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// The host's steady-state allocation measurement (docs/design/runtime.md section 4, "Zero allocation"): the managed bytes
/// the main thread allocates over each frame, added to <see cref="AllocatedBytes"/> unless the frame is non-steady.
/// </summary>
/// <remarks>
/// A frame is non-steady when it is the first of its phase, when <see cref="MarkNonSteady"/> was called during it (the
/// loop's own causes), or when game code marked it (<see cref="EndFrame"/>). Used on the main thread by one run; not
/// thread-safe. Allocates nothing.
/// </remarks>
internal sealed class SteadyFrameMeter
{
    private long _start;
    private bool _nonSteady;

    // The phase of the last measured frame; null before the first.
    private HostPhase? _phase;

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
