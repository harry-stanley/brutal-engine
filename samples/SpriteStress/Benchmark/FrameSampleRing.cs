using System;

namespace SpriteStress.Benchmark;

/// <summary>
/// A preallocated ring of <see cref="FrameSample"/>s: it keeps the newest <see cref="Capacity"/> samples, oldest first,
/// so recording a frame never allocates (README, "Benchmark").
/// </summary>
/// <remarks>
/// The benchmark sizes it to its measured frames, so it never drops one. Not thread-safe (the main thread records).
/// Only the constructor allocates.
/// </remarks>
internal sealed class FrameSampleRing
{
    private readonly FrameSample[] _samples;
    private int _next;

    /// <summary>Creates an empty ring.</summary>
    /// <param name="capacity">The samples it keeps, from 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is below 1.</exception>
    public FrameSampleRing(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _samples = new FrameSample[capacity];
    }

    /// <summary>The number of samples the ring keeps.</summary>
    public int Capacity => _samples.Length;

    /// <summary>The number of samples it holds: those recorded, up to <see cref="Capacity"/>.</summary>
    public int Count { get; private set; }

    /// <summary>A sample, oldest first.</summary>
    /// <param name="index">From 0 (the oldest sample held) to <see cref="Count"/> - 1 (the newest).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="Count"/>.</exception>
    public FrameSample this[int index] => _samples[Slot(index)];

    /// <summary>Adds a sample as the newest; when the ring is full, the oldest is dropped. Allocates nothing.</summary>
    /// <param name="sample">The sample.</param>
    public void Record(in FrameSample sample)
    {
        _samples[_next] = sample;
        _next = (_next + 1) % _samples.Length;
        Count = Math.Min(Count + 1, _samples.Length);
    }

    /// <summary>Sets the GPU time of a sample held, which keeps its other values. Allocates nothing.</summary>
    /// <param name="index">The sample's index, as for the indexer.</param>
    /// <param name="milliseconds">The GPU time in milliseconds.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="Count"/>.</exception>
    public void SetGpu(int index, double milliseconds)
    {
        ref FrameSample sample = ref _samples[Slot(index)];
        sample = sample with { GpuMilliseconds = milliseconds };
    }

    // The array slot of the index-th oldest sample.
    private int Slot(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        return (_next - Count + index + _samples.Length) % _samples.Length;
    }
}
