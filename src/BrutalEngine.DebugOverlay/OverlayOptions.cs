using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// The settings <see cref="Overlay.Create(OverlayOptions)"/> reads: the device, platform, window and logger the overlay
/// uses, and how it starts.
/// </summary>
/// <remarks>
/// An immutable record, safe to share between threads. The overlay owns none of the objects it names: each must outlive
/// the overlay, so the host disposes the overlay before the device and the window. <see cref="Device"/>,
/// <see cref="Platform"/>, <see cref="Window"/> and <see cref="Logger"/> are required and must not be
/// <see langword="null"/>; <see cref="Overlay.Create(OverlayOptions)"/> checks them before anything else.
/// </remarks>
public sealed record OverlayOptions
{
    /// <summary>The device the overlay draws with. Not owned.</summary>
    /// <value>
    /// A live device whose owner thread is the platform's main thread: <see cref="Overlay.Create(OverlayOptions)"/> runs on that one thread,
    /// which becomes the overlay's owner thread.
    /// </value>
    public required GraphicsDevice Device { get; init; }

    /// <summary>The platform whose clipboard and cursors the overlay uses. Not owned.</summary>
    /// <value>The platform that created <see cref="Window"/>.</value>
    public required IPlatform Platform { get; init; }

    /// <summary>The window whose events, size and scale the overlay uses. Not owned.</summary>
    /// <value>A live window of <see cref="Platform"/>, read on the platform's main thread.</value>
    public required IWindow Window { get; init; }

    /// <summary>The logger the overlay writes to, in the category <c>DebugOverlay</c>. Not owned.</summary>
    /// <value>A live logger.</value>
    public required Logger Logger { get; init; }

    /// <summary>The key that shows and hides the overlay, by its physical position on the keyboard.</summary>
    /// <value>
    /// <see cref="Scancode.Grave"/> (left of 1 on a US layout) by default; <see langword="null"/>: no key, so only
    /// <see cref="Overlay.SetVisible(bool)"/> shows and hides the overlay. The key's events are never fed to ImGui.
    /// Otherwise it must be a defined <see cref="Scancode"/> other than <see cref="Scancode.Unknown"/>: the key events
    /// without a scancode would all toggle the overlay, and an undefined value would never toggle it.
    /// <see cref="Overlay.Create(OverlayOptions)"/> throws <see cref="System.ArgumentException"/> for either, before it
    /// creates anything.
    /// </value>
    public Scancode? ToggleKey { get; init; } = Scancode.Grave;

    /// <summary>Whether the overlay is shown from the start.</summary>
    /// <value>
    /// <see langword="false"/> by default: hidden until the toggle key or <see cref="Overlay.SetVisible(bool)"/> shows it.
    /// </value>
    public bool StartVisible { get; init; }

    /// <summary>The number of frame deltas the frame-timings window keeps for its graph and statistics.</summary>
    /// <value>
    /// 240 by default; 16 to 4096. <see cref="Overlay.Create(OverlayOptions)"/> throws
    /// <see cref="System.ArgumentOutOfRangeException"/> for any other value, before it creates anything, and allocates the
    /// history at this size.
    /// </value>
    public int FrameHistory { get; init; } = 240;

    /// <summary>The log tail the log window shows: the host's memory sink. Not owned.</summary>
    /// <value>
    /// <see langword="null"/> by default: the log window says "No log tail". Otherwise
    /// <see cref="Overlay.Create(OverlayOptions)"/> allocates the window's copy of the tail at the sink's
    /// <see cref="MemoryLogSink.CapacityEntries"/> and <see cref="MemoryLogSink.CapacityBytes"/>, so no frame allocates it.
    /// </value>
    public MemoryLogSink? LogTail { get; init; }

    /// <summary>The smallest <see cref="FrameHistory"/> allowed.</summary>
    internal const int MinFrameHistory = 16;

    /// <summary>The largest <see cref="FrameHistory"/> allowed.</summary>
    internal const int MaxFrameHistory = 4096;
}
