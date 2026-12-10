using System;
using System.Text;
using Brutal.ImGuiApi;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// Turns a frame's platform events into ImGui input events, as docs/design/debug-overlay.md section 2 ("Events") says:
/// mouse motion, buttons, wheel and leave, focus, keys with their modifiers, and text. Every other kind is ignored, and so
/// is every event of the overlay's toggle key.
/// </summary>
/// <remarks>
/// Call inside the overlay's serialised scope, with its context current. Reads the batch in place.
/// </remarks>
internal static class InputFeeder
{
    /// <summary>ImGui's "no mouse" coordinate, sent when the mouse leaves the window.</summary>
    internal const float NoMouse = -float.MaxValue;

    /// <summary>Feeds <paramref name="events"/> to <paramref name="io"/>, in order.</summary>
    /// <param name="io">The current context's IO.</param>
    /// <param name="batch">The frame's batch, which holds the text of its text events.</param>
    /// <param name="events">The events to feed: <paramref name="batch"/>'s, or a run of them.</param>
    /// <param name="target">The overlay's window, scale and toggle key.</param>
    public static void Feed(ImGuiIOPtr io, in PlatformEventBatch batch, ReadOnlySpan<PlatformEvent> events, in FeedTarget target)
    {
        float density = target.Density;
        float scale = target.Scale;
        foreach (ref readonly PlatformEvent e in events)
        {
            if (e.Window != target.Window && e.Window != default)
            {
                continue;
            }

            switch (e.Kind)
            {
                case PlatformEventKind.MouseMotion:
                    io.AddMousePosEvent(e.MouseMotion.X * density / scale, e.MouseMotion.Y * density / scale);
                    break;
                case PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp:
                    FeedButton(io, e.MouseButton, e.Kind == PlatformEventKind.MouseButtonDown, density, scale);
                    break;
                case PlatformEventKind.MouseWheel:
                    // Platform's +X scrolls right, ImGui's positive wheel_x scrolls left; +Y is away from the user on both.
                    io.AddMouseWheelEvent(-e.MouseWheel.X, e.MouseWheel.Y);
                    break;
                case PlatformEventKind.WindowMouseLeft:
                    io.AddMousePosEvent(NoMouse, NoMouse);
                    break;
                case PlatformEventKind.WindowFocusGained or PlatformEventKind.WindowFocusLost:
                    io.AddFocusEvent(e.Kind == PlatformEventKind.WindowFocusGained);
                    break;
                case PlatformEventKind.KeyDown or PlatformEventKind.KeyUp:
                    // The toggle key is the overlay's own: ImGui never sees it, presses, repeats or releases.
                    if (e.Key.Scancode != target.ToggleKey)
                    {
                        FeedKey(io, e.Key, e.Kind == PlatformEventKind.KeyDown);
                    }

                    break;
                case PlatformEventKind.TextInput:
                    FeedText(io, batch.GetText(e));
                    break;
                default:
                    // Window and display changes are read from the window's snapshots.
                    break;
            }
        }
    }

    /// <summary>
    /// ImGui's four modifier keys from the event's modifiers, either side counting, then the key from
    /// <see cref="KeyMap"/>; a key the table doesn't map is skipped after the modifiers. Repeats are passed on.
    /// </summary>
    private static void FeedKey(ImGuiIOPtr io, KeyEventData key, bool down)
    {
        io.AddKeyEvent(ImGuiKey.Mod_Ctrl, (key.Modifiers & KeyModifiers.Control) != 0);
        io.AddKeyEvent(ImGuiKey.Mod_Shift, (key.Modifiers & KeyModifiers.Shift) != 0);
        io.AddKeyEvent(ImGuiKey.Mod_Alt, (key.Modifiers & KeyModifiers.Alt) != 0);
        io.AddKeyEvent(ImGuiKey.Mod_Super, (key.Modifiers & KeyModifiers.Gui) != 0);
        var mapped = KeyMap.ToImGuiKey(key.Scancode, key.Keycode);
        if (mapped != ImGuiKey.None)
        {
            io.AddKeyEvent(mapped, down);
        }
    }

    /// <summary>The button's position, then the button by ImGui's number; a button ImGui doesn't number is skipped.</summary>
    private static void FeedButton(ImGuiIOPtr io, MouseButtonData data, bool down, float density, float scale)
    {
        int number = data.Button switch
        {
            MouseButton.Left => 0,
            MouseButton.Right => 1,
            MouseButton.Middle => 2,
            MouseButton.X1 => 3,
            MouseButton.X2 => 4,
            _ => -1,
        };
        if (number < 0)
        {
            return;
        }

        io.AddMousePosEvent(data.X * density / scale, data.Y * density / scale);
        io.AddMouseButtonEvent(number, down);
    }

    /// <summary>
    /// Each Unicode scalar of <paramref name="text"/>, in order. Not <c>AddInputCharactersUTF8</c>: it reads a
    /// NUL-terminated string, and the batch's text isn't terminated.
    /// </summary>
    private static void FeedText(ImGuiIOPtr io, ReadOnlySpan<byte> text)
    {
        while (!text.IsEmpty)
        {
            // Platform's text is valid UTF-8; a malformed sequence would decode as U+FFFD and still move forward.
            _ = Rune.DecodeFromUtf8(text, out Rune scalar, out int consumed);
            io.AddInputCharacter((uint)scalar.Value);
            text = text[consumed..];
        }
    }
}
