using System;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// A recorded frame, as <see cref="InputReplayer.NextFrame"/> gives it out: what to pass to
/// <see cref="InputService.BeginFrame"/>, and how many times to call <see cref="InputService.BeginFixedStep"/> after that.
/// </summary>
/// <remarks>Belongs to the thread of its replayer's service. <c>default</c> is a frame without events, steps and time.</remarks>
public readonly ref struct ReplayFrame
{
    /// <summary>Creates a frame.</summary>
    /// <param name="events">Its events.</param>
    /// <param name="fixedSteps">Its number of fixed steps.</param>
    /// <param name="frameDelta">Its time.</param>
    internal ReplayFrame(PlatformEventBatch events, int fixedSteps, TimeSpan frameDelta)
    {
        Events = events;
        FixedSteps = fixedSteps;
        FrameDelta = frameDelta;
    }

    /// <summary>
    /// The frame's events that input uses, with the timestamps they had. Valid until the next
    /// <see cref="InputReplayer.NextFrame"/>.
    /// </summary>
    /// <remarks>
    /// Those of the recorded service's input window are of this service's. In a service without an input window they are of
    /// some window, and most events of other windows are left out, because the recorded service ignored them.
    /// </remarks>
    public PlatformEventBatch Events { get; }

    /// <summary>The number of fixed steps that the game made after the frame began, before the next one: 0 to 65,535.</summary>
    public int FixedSteps { get; }

    /// <summary>The time that the frame was given, zero or more.</summary>
    public TimeSpan FrameDelta { get; }
}
