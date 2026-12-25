using System;

namespace BrutalEngine.Rendering2D;

/// <summary>
/// The settings of a <see cref="RetainedBatch2D"/>: how many instances it holds, and its name (docs/design/rendering2d.md,
/// section 8).
/// </summary>
/// <remarks>
/// An immutable record, safe to share between threads. Setting a property checks nothing: the range in the property docs is
/// checked when a batch is made from these options.
/// </remarks>
public sealed record RetainedBatch2DOptions
{
    /// <summary>The largest <see cref="Capacity"/> allowed.</summary>
    internal const int CapacityLimit = 65_536;

    /// <summary>The number of instances the batch has room for. It never grows.</summary>
    /// <value>
    /// Required; from 1 to 65,536. Each one costs 48 bytes of unmanaged memory and 48 of GPU memory for as long as the
    /// batch lives.
    /// </value>
    public required int Capacity { get; init; }

    /// <summary>The debug name of the batch's GPU buffer, for GPU debuggers and the device's leak report.</summary>
    /// <value><see langword="null"/> by default, meaning no name.</value>
    public string? DebugName { get; init; }

    /// <summary>Throws if <see cref="Capacity"/> is outside its documented range; returns normally otherwise.</summary>
    /// <remarks>Allocates only when it throws. Safe to call from any thread.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="Capacity"/> is outside 1 to 65,536. The message names the option and
    /// <see cref="ArgumentOutOfRangeException.ActualValue"/> is its value.
    /// </exception>
    internal void Validate()
    {
        const string Parameter = "options";
        if (Capacity is < 1 or > CapacityLimit)
        {
            throw new ArgumentOutOfRangeException(
                Parameter, Capacity, "RetainedBatch2DOptions.Capacity must be from 1 to 65,536.");
        }
    }
}
