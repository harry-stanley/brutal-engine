using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Tests.Input;

/// <summary>Synthetic platform events for the input rows, built with <see cref="PlatformEvent"/>'s factories.</summary>
internal static class TestEvents
{
    /// <summary>A <see cref="PlatformEventKind.MouseMotion"/> event at window coordinates (<paramref name="x"/>, <paramref name="y"/>).</summary>
    public static PlatformEvent Motion(WindowId window, float x, float y) =>
        PlatformEvent.CreateMouseMotion(Header(PlatformEventKind.MouseMotion, window), new MouseMotionData(x, y, 0, 0, MouseButtons.None));

    /// <summary>A mouse button event: <see cref="PlatformEventKind.MouseButtonDown"/> when <paramref name="down"/>, otherwise up.</summary>
    public static PlatformEvent Button(WindowId window, MouseButton button, bool down, float x, float y) =>
        PlatformEvent.CreateMouseButton(
            Header(down ? PlatformEventKind.MouseButtonDown : PlatformEventKind.MouseButtonUp, window),
            new MouseButtonData(button, 1, x, y));

    /// <summary>A <see cref="PlatformEventKind.MouseWheel"/> event with the mouse at (1, 1).</summary>
    public static PlatformEvent Wheel(WindowId window, float x, float y) =>
        PlatformEvent.CreateMouseWheel(Header(PlatformEventKind.MouseWheel, window), new MouseWheelData(x, y, 1, 1));

    /// <summary>A key event: <see cref="PlatformEventKind.KeyDown"/> when <paramref name="down"/>, otherwise up.</summary>
    public static PlatformEvent Key(WindowId window, bool down, Scancode scancode, Keycode keycode, KeyModifiers modifiers = KeyModifiers.None, bool repeat = false) =>
        PlatformEvent.CreateKey(Header(down ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp, window), new KeyEventData(scancode, keycode, modifiers, repeat));

    /// <summary>An event without a payload, such as focus or leave.</summary>
    public static PlatformEvent Plain(WindowId window, PlatformEventKind kind) => PlatformEvent.Create(Header(kind, window));

    private static PlatformEventHeader Header(PlatformEventKind kind, WindowId window) => new(kind, window, 1);
}
