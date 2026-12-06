using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

/// <summary>The settings <see cref="Overlay.Create(OverlayOptions)"/> reads: the device, platform, window and logger the overlay uses.</summary>
/// <remarks>
/// An immutable record, safe to share between threads. The overlay owns none of the objects it names: each must outlive
/// the overlay, so the host disposes the overlay before the device and the window. Every member is required and must not
/// be <see langword="null"/>; <see cref="Overlay.Create(OverlayOptions)"/> checks them before anything else.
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
}
