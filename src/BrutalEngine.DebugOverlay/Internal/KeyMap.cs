using Brutal.ImGuiApi;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The key table of docs/design/debug-overlay.md section 2 ("Keys"): a platform key event's key as an
/// <see cref="ImGuiKey"/>.
/// </summary>
/// <remarks>
/// A key is chosen by its <see cref="Keycode"/> when that is a character ImGui names (<c>a</c>-<c>z</c>,
/// <c>0</c>-<c>9</c> and the eleven punctuation keys <c>'</c> <c>,</c> <c>-</c> <c>.</c> <c>/</c> <c>;</c> <c>=</c>
/// <c>[</c> <c>\</c> <c>]</c> and the backtick), so shortcuts follow the key's label on any layout; otherwise by its
/// <see cref="Scancode"/> (navigation, editing, function, lock, modifier and keypad keys), so keys without a character
/// map by position. Together the two halves cover every keyboard member of <see cref="ImGuiKey"/> from
/// <see cref="ImGuiKey.Tab"/> to <see cref="ImGuiKey.Oem102"/>, each exactly once. Stateless and safe on any thread.
/// </remarks>
internal static class KeyMap
{
    /// <summary>Returns the ImGui key for a platform key.</summary>
    /// <param name="scancode">The physical key.</param>
    /// <param name="keycode">The key as the layout names it.</param>
    /// <returns>
    /// The key by <paramref name="keycode"/> when it is a character ImGui names, otherwise by
    /// <paramref name="scancode"/>; <see cref="ImGuiKey.None"/> when neither maps.
    /// </returns>
    public static ImGuiKey ToImGuiKey(Scancode scancode, Keycode keycode)
    {
        ImGuiKey byCharacter = ByKeycode(keycode.Value);
        return byCharacter != ImGuiKey.None ? byCharacter : ByScancode(scancode);
    }

    /// <summary>The 47 characters ImGui names: letters, digits and eleven punctuation keys (US layout labels).</summary>
    private static ImGuiKey ByKeycode(uint value) => value switch
    {
        >= 'a' and <= 'z' => ImGuiKey.A + (int)(value - 'a'),
        >= '0' and <= '9' => ImGuiKey._0 + (int)(value - '0'),
        '\'' => ImGuiKey.Apostrophe,
        ',' => ImGuiKey.Comma,
        '-' => ImGuiKey.Minus,
        '.' => ImGuiKey.Period,
        '/' => ImGuiKey.Slash,
        ';' => ImGuiKey.Semicolon,
        '=' => ImGuiKey.Equal,
        '[' => ImGuiKey.LeftBracket,
        '\\' => ImGuiKey.Backslash,
        ']' => ImGuiKey.RightBracket,
        '`' => ImGuiKey.GraveAccent,
        _ => ImGuiKey.None,
    };

    /// <summary>The 73 keyboard keys of ImGui that have no character, by position.</summary>
    private static ImGuiKey ByScancode(Scancode scancode) => scancode switch
    {
        Scancode.Tab => ImGuiKey.Tab,
        Scancode.Left => ImGuiKey.LeftArrow,
        Scancode.Right => ImGuiKey.RightArrow,
        Scancode.Up => ImGuiKey.UpArrow,
        Scancode.Down => ImGuiKey.DownArrow,
        Scancode.Pageup => ImGuiKey.PageUp,
        Scancode.Pagedown => ImGuiKey.PageDown,
        Scancode.Home => ImGuiKey.Home,
        Scancode.End => ImGuiKey.End,
        Scancode.Insert => ImGuiKey.Insert,
        Scancode.Delete => ImGuiKey.Delete,
        Scancode.Backspace => ImGuiKey.Backspace,
        Scancode.Space => ImGuiKey.Space,
        Scancode.Return => ImGuiKey.Enter,
        Scancode.Escape => ImGuiKey.Escape,
        Scancode.Lctrl => ImGuiKey.LeftCtrl,
        Scancode.Lshift => ImGuiKey.LeftShift,
        Scancode.Lalt => ImGuiKey.LeftAlt,
        Scancode.Lgui => ImGuiKey.LeftSuper,
        Scancode.Rctrl => ImGuiKey.RightCtrl,
        Scancode.Rshift => ImGuiKey.RightShift,
        Scancode.Ralt => ImGuiKey.RightAlt,
        Scancode.Rgui => ImGuiKey.RightSuper,
        Scancode.Application => ImGuiKey.Menu,
        Scancode.F1 => ImGuiKey.F1,
        Scancode.F2 => ImGuiKey.F2,
        Scancode.F3 => ImGuiKey.F3,
        Scancode.F4 => ImGuiKey.F4,
        Scancode.F5 => ImGuiKey.F5,
        Scancode.F6 => ImGuiKey.F6,
        Scancode.F7 => ImGuiKey.F7,
        Scancode.F8 => ImGuiKey.F8,
        Scancode.F9 => ImGuiKey.F9,
        Scancode.F10 => ImGuiKey.F10,
        Scancode.F11 => ImGuiKey.F11,
        Scancode.F12 => ImGuiKey.F12,
        Scancode.F13 => ImGuiKey.F13,
        Scancode.F14 => ImGuiKey.F14,
        Scancode.F15 => ImGuiKey.F15,
        Scancode.F16 => ImGuiKey.F16,
        Scancode.F17 => ImGuiKey.F17,
        Scancode.F18 => ImGuiKey.F18,
        Scancode.F19 => ImGuiKey.F19,
        Scancode.F20 => ImGuiKey.F20,
        Scancode.F21 => ImGuiKey.F21,
        Scancode.F22 => ImGuiKey.F22,
        Scancode.F23 => ImGuiKey.F23,
        Scancode.F24 => ImGuiKey.F24,
        Scancode.Capslock => ImGuiKey.CapsLock,
        Scancode.Scrolllock => ImGuiKey.ScrollLock,
        Scancode.Numlockclear => ImGuiKey.NumLock,
        Scancode.Printscreen => ImGuiKey.PrintScreen,
        Scancode.Pause => ImGuiKey.Pause,
        Scancode.Kp0 => ImGuiKey.Keypad0,
        Scancode.Kp1 => ImGuiKey.Keypad1,
        Scancode.Kp2 => ImGuiKey.Keypad2,
        Scancode.Kp3 => ImGuiKey.Keypad3,
        Scancode.Kp4 => ImGuiKey.Keypad4,
        Scancode.Kp5 => ImGuiKey.Keypad5,
        Scancode.Kp6 => ImGuiKey.Keypad6,
        Scancode.Kp7 => ImGuiKey.Keypad7,
        Scancode.Kp8 => ImGuiKey.Keypad8,
        Scancode.Kp9 => ImGuiKey.Keypad9,
        Scancode.KpPeriod => ImGuiKey.KeypadDecimal,
        Scancode.KpDivide => ImGuiKey.KeypadDivide,
        Scancode.KpMultiply => ImGuiKey.KeypadMultiply,
        Scancode.KpMinus => ImGuiKey.KeypadSubtract,
        Scancode.KpPlus => ImGuiKey.KeypadAdd,
        Scancode.KpEnter => ImGuiKey.KeypadEnter,
        Scancode.KpEquals => ImGuiKey.KeypadEqual,
        Scancode.AcBack => ImGuiKey.AppBack,
        Scancode.AcForward => ImGuiKey.AppForward,
        Scancode.Nonusbackslash => ImGuiKey.Oem102,
        _ => ImGuiKey.None,
    };
}
