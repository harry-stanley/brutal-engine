using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class KeyMapTests
{
    // Written from the design note's key list and BRUTAL's generated ImGuiKey (Brutal.ImGui/Generated/Enums/
    // ImGuiKey.gen.cs:298-613 for the digits and letters, :841-961 for the punctuation), never from the table under test.
    public static TheoryData<char, ImGuiKey> CharacterRows => new()
    {
        { 'a', ImGuiKey.A }, { 'b', ImGuiKey.B }, { 'c', ImGuiKey.C }, { 'd', ImGuiKey.D }, { 'e', ImGuiKey.E },
        { 'f', ImGuiKey.F }, { 'g', ImGuiKey.G }, { 'h', ImGuiKey.H }, { 'i', ImGuiKey.I }, { 'j', ImGuiKey.J },
        { 'k', ImGuiKey.K }, { 'l', ImGuiKey.L }, { 'm', ImGuiKey.M }, { 'n', ImGuiKey.N }, { 'o', ImGuiKey.O },
        { 'p', ImGuiKey.P }, { 'q', ImGuiKey.Q }, { 'r', ImGuiKey.R }, { 's', ImGuiKey.S }, { 't', ImGuiKey.T },
        { 'u', ImGuiKey.U }, { 'v', ImGuiKey.V }, { 'w', ImGuiKey.W }, { 'x', ImGuiKey.X }, { 'y', ImGuiKey.Y },
        { 'z', ImGuiKey.Z },
        { '0', ImGuiKey._0 }, { '1', ImGuiKey._1 }, { '2', ImGuiKey._2 }, { '3', ImGuiKey._3 }, { '4', ImGuiKey._4 },
        { '5', ImGuiKey._5 }, { '6', ImGuiKey._6 }, { '7', ImGuiKey._7 }, { '8', ImGuiKey._8 }, { '9', ImGuiKey._9 },
        { '\'', ImGuiKey.Apostrophe }, { ',', ImGuiKey.Comma }, { '-', ImGuiKey.Minus }, { '.', ImGuiKey.Period },
        { '/', ImGuiKey.Slash }, { ';', ImGuiKey.Semicolon }, { '=', ImGuiKey.Equal }, { '[', ImGuiKey.LeftBracket },
        { '\\', ImGuiKey.Backslash }, { ']', ImGuiKey.RightBracket }, { '`', ImGuiKey.GraveAccent },
    };

    // Written from Platform's Scancode (src/BrutalEngine.Platform/Scancode.cs) and BRUTAL's generated ImGuiKey
    // (Brutal.ImGui/Generated/Enums/ImGuiKey.gen.cs:70-289, :622-829, :970-1192): every keyboard key of ImGui without a
    // character.
    public static TheoryData<Scancode, ImGuiKey> ScancodeRows => new()
    {
        { Scancode.Tab, ImGuiKey.Tab },
        { Scancode.Left, ImGuiKey.LeftArrow },
        { Scancode.Right, ImGuiKey.RightArrow },
        { Scancode.Up, ImGuiKey.UpArrow },
        { Scancode.Down, ImGuiKey.DownArrow },
        { Scancode.Pageup, ImGuiKey.PageUp },
        { Scancode.Pagedown, ImGuiKey.PageDown },
        { Scancode.Home, ImGuiKey.Home },
        { Scancode.End, ImGuiKey.End },
        { Scancode.Insert, ImGuiKey.Insert },
        { Scancode.Delete, ImGuiKey.Delete },
        { Scancode.Backspace, ImGuiKey.Backspace },
        { Scancode.Space, ImGuiKey.Space },
        { Scancode.Return, ImGuiKey.Enter },
        { Scancode.Escape, ImGuiKey.Escape },
        { Scancode.Lctrl, ImGuiKey.LeftCtrl },
        { Scancode.Lshift, ImGuiKey.LeftShift },
        { Scancode.Lalt, ImGuiKey.LeftAlt },
        { Scancode.Lgui, ImGuiKey.LeftSuper },
        { Scancode.Rctrl, ImGuiKey.RightCtrl },
        { Scancode.Rshift, ImGuiKey.RightShift },
        { Scancode.Ralt, ImGuiKey.RightAlt },
        { Scancode.Rgui, ImGuiKey.RightSuper },
        { Scancode.Application, ImGuiKey.Menu },
        { Scancode.F1, ImGuiKey.F1 },
        { Scancode.F2, ImGuiKey.F2 },
        { Scancode.F3, ImGuiKey.F3 },
        { Scancode.F4, ImGuiKey.F4 },
        { Scancode.F5, ImGuiKey.F5 },
        { Scancode.F6, ImGuiKey.F6 },
        { Scancode.F7, ImGuiKey.F7 },
        { Scancode.F8, ImGuiKey.F8 },
        { Scancode.F9, ImGuiKey.F9 },
        { Scancode.F10, ImGuiKey.F10 },
        { Scancode.F11, ImGuiKey.F11 },
        { Scancode.F12, ImGuiKey.F12 },
        { Scancode.F13, ImGuiKey.F13 },
        { Scancode.F14, ImGuiKey.F14 },
        { Scancode.F15, ImGuiKey.F15 },
        { Scancode.F16, ImGuiKey.F16 },
        { Scancode.F17, ImGuiKey.F17 },
        { Scancode.F18, ImGuiKey.F18 },
        { Scancode.F19, ImGuiKey.F19 },
        { Scancode.F20, ImGuiKey.F20 },
        { Scancode.F21, ImGuiKey.F21 },
        { Scancode.F22, ImGuiKey.F22 },
        { Scancode.F23, ImGuiKey.F23 },
        { Scancode.F24, ImGuiKey.F24 },
        { Scancode.Capslock, ImGuiKey.CapsLock },
        { Scancode.Scrolllock, ImGuiKey.ScrollLock },
        { Scancode.Numlockclear, ImGuiKey.NumLock },
        { Scancode.Printscreen, ImGuiKey.PrintScreen },
        { Scancode.Pause, ImGuiKey.Pause },
        { Scancode.Kp0, ImGuiKey.Keypad0 },
        { Scancode.Kp1, ImGuiKey.Keypad1 },
        { Scancode.Kp2, ImGuiKey.Keypad2 },
        { Scancode.Kp3, ImGuiKey.Keypad3 },
        { Scancode.Kp4, ImGuiKey.Keypad4 },
        { Scancode.Kp5, ImGuiKey.Keypad5 },
        { Scancode.Kp6, ImGuiKey.Keypad6 },
        { Scancode.Kp7, ImGuiKey.Keypad7 },
        { Scancode.Kp8, ImGuiKey.Keypad8 },
        { Scancode.Kp9, ImGuiKey.Keypad9 },
        { Scancode.KpPeriod, ImGuiKey.KeypadDecimal },
        { Scancode.KpDivide, ImGuiKey.KeypadDivide },
        { Scancode.KpMultiply, ImGuiKey.KeypadMultiply },
        { Scancode.KpMinus, ImGuiKey.KeypadSubtract },
        { Scancode.KpPlus, ImGuiKey.KeypadAdd },
        { Scancode.KpEnter, ImGuiKey.KeypadEnter },
        { Scancode.KpEquals, ImGuiKey.KeypadEqual },
        { Scancode.AcBack, ImGuiKey.AppBack },
        { Scancode.AcForward, ImGuiKey.AppForward },
        { Scancode.Nonusbackslash, ImGuiKey.Oem102 },
    };

    // A physical key and what another layout prints on it: AZERTY's Q, W and M positions, QWERTZ's Y position, and a
    // Dvorak row.
    public static TheoryData<Scancode, char, ImGuiKey> OtherLayouts => new()
    {
        { Scancode.Q, 'a', ImGuiKey.A },
        { Scancode.W, 'z', ImGuiKey.Z },
        { Scancode.Semicolon, 'm', ImGuiKey.M },
        { Scancode.Y, 'z', ImGuiKey.Z },
        { Scancode.Z, ';', ImGuiKey.Semicolon },
        { Scancode.N1, '1', ImGuiKey._1 },
    };

    [Theory]
    [MemberData(nameof(CharacterRows))]
    public void CharacterKeys_MapByKeycode(char character, ImGuiKey expected)
    {
        var keycode = new Keycode(character);

        // Whatever the scancode: none, or one that maps to another key by position.
        Assert.Equal(expected, KeyMap.ToImGuiKey(Scancode.Unknown, keycode));
        Assert.Equal(expected, KeyMap.ToImGuiKey(Scancode.F1, keycode));
    }

    [Theory]
    [MemberData(nameof(ScancodeRows))]
    public void OtherKeys_MapByScancode(Scancode scancode, ImGuiKey expected)
    {
        // The key's own code, no code, and a character ImGui doesn't name (Return, Escape and Tab report one).
        Assert.Equal(expected, KeyMap.ToImGuiKey(scancode, Keycode.FromScancode(scancode)));
        Assert.Equal(expected, KeyMap.ToImGuiKey(scancode, default));
        Assert.Equal(expected, KeyMap.ToImGuiKey(scancode, new Keycode(0xE9)));
    }

    [Theory]
    [MemberData(nameof(OtherLayouts))]
    public void CharacterOnOtherLayout_UsesKeycode(Scancode scancode, char character, ImGuiKey expected)
    {
        Assert.Equal(expected, KeyMap.ToImGuiKey(scancode, new Keycode(character)));
    }

    [Theory]
    [InlineData(Scancode.N2, 0xE9u)] // AZERTY's 2 key types é: no character ImGui names, no position mapping.
    [InlineData(Scancode.A, 'A')] // An upper-case code: the note names a-z only.
    [InlineData(Scancode.Unknown, 0u)]
    [InlineData(Scancode.Mute, 0x4000007Fu)]
    [InlineData((Scancode)500, 0x400001F4u)]
    public void KeyWithNeitherMapping_IsNone(Scancode scancode, uint keycode)
    {
        Assert.Equal(ImGuiKey.None, KeyMap.ToImGuiKey(scancode, new Keycode(keycode)));
    }

    [Fact]
    public void EveryScancode_MapsOnlyThroughItsRow()
    {
        var rows = ScancodeRows.ToDictionary(row => row.Data.Item1, row => row.Data.Item2);

        // 247 members today: a new Scancode member fails here, so its row (or its absence) is decided, not defaulted.
        Scancode[] members = Enum.GetValues<Scancode>();
        Assert.Equal(247, members.Length);
        foreach (Scancode scancode in members)
        {
            ImGuiKey expected = rows.TryGetValue(scancode, out ImGuiKey key) ? key : ImGuiKey.None;
            Assert.Equal(expected, KeyMap.ToImGuiKey(scancode, Keycode.FromScancode(scancode)));
        }
    }

    [Fact]
    public void Rows_CoverEveryKeyboardKeyOfImGuiOnce()
    {
        ImGuiKey[] mapped = [.. CharacterRows.Select(row => row.Data.Item2), .. ScancodeRows.Select(row => row.Data.Item2)];

        // ImGuiKey.gen.cs: Tab = 512 to Oem102, 120 keys; a key ImGui adds to that range moves Oem102 and fails here.
        Assert.Equal(512, (int)ImGuiKey.Tab);
        Assert.Equal(631, (int)ImGuiKey.Oem102);
        Assert.Equal(Enumerable.Range(512, 120), mapped.Select(key => (int)key).Order());
    }
}
