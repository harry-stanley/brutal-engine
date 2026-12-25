using System;

namespace BrutalEngine.Input;

/// <summary>How <see cref="InputService.StartRecording"/> records. An immutable record, safe to use from any thread.</summary>
public sealed record InputRecorderOptions
{
    private const int MinCapacityBytes = 64 * 1024;
    private const int MaxCapacityBytes = 1024 * 1024 * 1024;

    /// <summary>
    /// The size of the buffer in bytes, which is the most that the recording can have. A frame takes 24 bytes, 40 more for each
    /// event that input uses, and its text, rounded up to a multiple of 8. When the next frame doesn't fit, the recording ends.
    /// </summary>
    /// <value>Default, 16 MiB. From 64 KiB to 1 GiB. The recorder allocates them once, when it starts.</value>
    public int CapacityBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Checks the options.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="CapacityBytes"/> is outside its range.</exception>
    internal void Validate()
    {
        if (CapacityBytes is < MinCapacityBytes or > MaxCapacityBytes)
        {
            throw new ArgumentOutOfRangeException(
                "options", CapacityBytes, "InputRecorderOptions.CapacityBytes must be from 65,536 to 1,073,741,824.");
        }
    }
}
