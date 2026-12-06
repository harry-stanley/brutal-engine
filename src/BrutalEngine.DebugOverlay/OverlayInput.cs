using System;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// What <see cref="Overlay.BeginFrame(in OverlayInput)"/> reads each frame: the platform's events of this frame and the
/// frame's delta.
/// </summary>
/// <remarks>
/// A <see langword="ref"/> struct over the caller's batch, so a frame passes it without allocating. It is valid only
/// as long as its <see cref="Events"/> are: until the platform's next pump. Use it on the platform's main thread, like
/// the batch.
/// </remarks>
public readonly ref struct OverlayInput
{
    /// <summary>Gets the events of this frame's pump: <see cref="IPlatform.Events"/> after the host pumped.</summary>
    /// <value>The batch, read in place and not copied; <c>default</c> is an empty batch.</value>
    public required PlatformEventBatch Events { get; init; }

    /// <summary>Gets the frame's simulated delta (in the Runtime host, <c>FrameTiming.Delta</c>).</summary>
    /// <value>
    /// The delta. The overlay passes ImGui at least 0.0001 seconds, since ImGui needs a positive delta and a host's first
    /// frame after a rebase can have a zero one.
    /// </value>
    public required TimeSpan Delta { get; init; }
}
