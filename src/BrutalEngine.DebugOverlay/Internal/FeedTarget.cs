using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>The overlay's window and scale, and its toggle key, as <see cref="InputFeeder"/> reads them.</summary>
/// <param name="Window">The overlay's window: events for any other window, except the default id, are skipped.</param>
/// <param name="Density">The window's pixel density.</param>
/// <param name="Scale">The window's display scale: mouse positions become window coordinates × density / scale.</param>
/// <param name="ToggleKey">The overlay's toggle key, whose key events are skipped; <see langword="null"/>: none.</param>
internal readonly record struct FeedTarget(WindowId Window, float Density, float Scale, Scancode? ToggleKey);
