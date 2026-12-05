using System;

namespace BrutalEngine.Runtime.Crash;

/// <summary>
/// The last <see cref="Capacity"/> frame deltas, for the crash report's frame timings (docs/design/runtime.md section
/// 6): a ring of <see langword="long"/> tick counts allocated once at start-up, which the frame loop fills each frame.
/// </summary>
/// <remarks>
/// Not thread-safe: the frame loop adds and the crash path reads on the main thread. <see cref="Add"/> allocates
/// nothing.
/// </remarks>
internal sealed class FrameTimingRing
{
    /// <summary>The number of deltas kept: the newest 120.</summary>
    public const int Capacity = 120;

    private readonly long[] _ticks = new long[Capacity];
    private int _next;
    private int _count;

    /// <summary>The number of deltas held: the number added, up to <see cref="Capacity"/>.</summary>
    public int Count => _count;

    /// <summary>Records one frame's delta, replacing the oldest once <see cref="Capacity"/> are held.</summary>
    /// <param name="delta">The frame's delta (<see cref="FrameTiming.Delta"/>).</param>
    /// <remarks>Allocates nothing.</remarks>
    public void Add(TimeSpan delta)
    {
        _ticks[_next] = delta.Ticks;
        _next = _next == Capacity - 1 ? 0 : _next + 1;
        if (_count < Capacity)
        {
            _count++;
        }
    }

    /// <summary>Copies the held deltas into <paramref name="destination"/>, oldest first, from index 0.</summary>
    /// <param name="destination">Receives the deltas. At least <see cref="Count"/> elements long.</param>
    /// <returns>The number of deltas copied: <see cref="Count"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="Count"/>.</exception>
    public int CopyTo(Span<TimeSpan> destination)
    {
        if (destination.Length < _count)
        {
            throw new ArgumentException("The destination is shorter than Count.", nameof(destination));
        }

        // The oldest held delta sits Count slots behind the next write position.
        int slot = _next - _count;
        if (slot < 0)
        {
            slot += Capacity;
        }

        for (int i = 0; i < _count; i++)
        {
            destination[i] = TimeSpan.FromTicks(_ticks[slot]);
            slot = slot == Capacity - 1 ? 0 : slot + 1;
        }

        return _count;
    }
}
