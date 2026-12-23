using System;
using System.Text;
using Brutal.SdlApi;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

// In the SDL collection for the production scale source's rows, which start SDL video; the rest are pure.
[Collection(SdlNativeTests.Name)]
public sealed unsafe class SdlEventTranslatorTests
{
    // Literal inputs every row shares: distinct values, so a payload read from the wrong field shows.
    private const uint WindowIdValue = 7;
    private const uint DisplayIdValue = 5;
    private const uint GamepadIdValue = 11;
    private const int Data1 = 640;
    private const int Data2 = 480;
    private const long Timestamp = 123_456_789;
    private const float WindowScale = 1.5f;
    private const float DisplayScale = 2.25f;
    private const ushort Modifiers = 0x0041; // SDL_KMOD_LSHIFT | SDL_KMOD_LCTRL

    // "héllo" and its NUL, on the pinned heap so SDL events can point at it for the test run.
    private static readonly byte[] _hello = Pinned("h\u00E9llo\0"u8);

    // The buttons in the order of SDL's numbers, 0 to 25 (Brutal.Sdl/Generated/Enums/SdlGamepadButton.gen.cs:11-36).
    private static readonly GamepadButton[] _sdlGamepadButtons =
    [
        GamepadButton.South, GamepadButton.East, GamepadButton.West, GamepadButton.North, GamepadButton.Back,
        GamepadButton.Guide, GamepadButton.Start, GamepadButton.LeftStick, GamepadButton.RightStick,
        GamepadButton.LeftShoulder, GamepadButton.RightShoulder, GamepadButton.DpadUp, GamepadButton.DpadDown,
        GamepadButton.DpadLeft, GamepadButton.DpadRight, GamepadButton.Misc1, GamepadButton.RightPaddle1,
        GamepadButton.LeftPaddle1, GamepadButton.RightPaddle2, GamepadButton.LeftPaddle2, GamepadButton.Touchpad,
        GamepadButton.Misc2, GamepadButton.Misc3, GamepadButton.Misc4, GamepadButton.Misc5, GamepadButton.Misc6,
    ];

    // One row per SDL quit, window and display type the engine maps, with the kind written from the design's table
    // (docs/design/platform.md, "The event struct"), not from the code under test.
    [Theory]
    [InlineData(SdlEventType.Quit, PlatformEventKind.QuitRequested)]
    [InlineData(SdlEventType.WindowShown, PlatformEventKind.WindowShown)]
    [InlineData(SdlEventType.WindowHidden, PlatformEventKind.WindowHidden)]
    [InlineData(SdlEventType.WindowExposed, PlatformEventKind.WindowExposed)]
    [InlineData(SdlEventType.WindowMoved, PlatformEventKind.WindowMoved)]
    [InlineData(SdlEventType.WindowResized, PlatformEventKind.WindowResized)]
    [InlineData(SdlEventType.WindowPixelSizeChanged, PlatformEventKind.WindowPixelSizeChanged)]
    [InlineData(SdlEventType.WindowMinimized, PlatformEventKind.WindowMinimized)]
    [InlineData(SdlEventType.WindowMaximized, PlatformEventKind.WindowMaximized)]
    [InlineData(SdlEventType.WindowRestored, PlatformEventKind.WindowRestored)]
    [InlineData(SdlEventType.WindowMouseEnter, PlatformEventKind.WindowMouseEntered)]
    [InlineData(SdlEventType.WindowMouseLeave, PlatformEventKind.WindowMouseLeft)]
    [InlineData(SdlEventType.WindowFocusGained, PlatformEventKind.WindowFocusGained)]
    [InlineData(SdlEventType.WindowFocusLost, PlatformEventKind.WindowFocusLost)]
    [InlineData(SdlEventType.WindowCloseRequested, PlatformEventKind.WindowCloseRequested)]
    [InlineData(SdlEventType.WindowDisplayChanged, PlatformEventKind.WindowDisplayChanged)]
    [InlineData(SdlEventType.WindowDisplayScaleChanged, PlatformEventKind.WindowDisplayScaleChanged)]
    [InlineData(SdlEventType.WindowOccluded, PlatformEventKind.WindowOccluded)]
    [InlineData(SdlEventType.DisplayAdded, PlatformEventKind.DisplayAdded)]
    [InlineData(SdlEventType.DisplayRemoved, PlatformEventKind.DisplayRemoved)]
    [InlineData(SdlEventType.DisplayCurrentModeChanged, PlatformEventKind.DisplayCurrentModeChanged)]
    [InlineData(SdlEventType.DisplayContentScaleChanged, PlatformEventKind.DisplayContentScaleChanged)]
    [InlineData(SdlEventType.KeyDown, PlatformEventKind.KeyDown)]
    [InlineData(SdlEventType.KeyUp, PlatformEventKind.KeyUp)]
    [InlineData(SdlEventType.TextInput, PlatformEventKind.TextInput)]
    [InlineData(SdlEventType.MouseMotion, PlatformEventKind.MouseMotion)]
    [InlineData(SdlEventType.MouseButtonDown, PlatformEventKind.MouseButtonDown)]
    [InlineData(SdlEventType.MouseButtonUp, PlatformEventKind.MouseButtonUp)]
    [InlineData(SdlEventType.MouseWheel, PlatformEventKind.MouseWheel)]
    [InlineData(SdlEventType.GamepadButtonDown, PlatformEventKind.GamepadButtonDown)]
    [InlineData(SdlEventType.GamepadButtonUp, PlatformEventKind.GamepadButtonUp)]
    [InlineData(SdlEventType.GamepadAxisMotion, PlatformEventKind.GamepadAxisMotion)]
    public void Translate_Table(SdlEventType type, PlatformEventKind kind)
    {
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = new(WindowIdValue, WindowScale, DisplayIdValue, DisplayScale);

        bool added = SdlEventTranslator.TryAdd(SdlEventOf(type, WindowIdValue), buffer, Timestamp, ref scales);

        Assert.True(added);
        PlatformEvent actual = Assert.Single(buffer.AsBatch().Events.ToArray());
        Assert.Equal(Expected(kind), actual);
        Assert.Equal(Expected(kind).ToString(), actual.ToString()); // names the payload when a row fails
        if (kind == PlatformEventKind.TextInput)
        {
            Assert.Equal("h\u00E9llo"u8.ToArray(), buffer.AsBatch().GetText(actual).ToArray());
        }

        // The source is asked once for the two scale kinds and never for any other, so every other kind stays pure
        // (no SDL call) and is never dropped by a failed query for a window SDL has already destroyed.
        bool scaleKind = kind is PlatformEventKind.WindowDisplayScaleChanged or PlatformEventKind.DisplayContentScaleChanged;
        Assert.Equal(scaleKind ? 1 : 0, scales.Queries);
    }

    [Theory]
    [InlineData(SdlEventType.WindowDisplayScaleChanged, true, 0.75f)]
    [InlineData(SdlEventType.WindowDisplayScaleChanged, true, 3f)]
    [InlineData(SdlEventType.WindowDisplayScaleChanged, false, 0f)] // the window is already gone
    [InlineData(SdlEventType.DisplayContentScaleChanged, true, 1.25f)]
    [InlineData(SdlEventType.DisplayContentScaleChanged, true, 4f)]
    [InlineData(SdlEventType.DisplayContentScaleChanged, false, 0f)] // the display is already unplugged
    public void Scale_UsesScaleSource(SdlEventType type, bool known, float scale)
    {
        PlatformEventBuffer buffer = NewBuffer();

        // The fake knows only these ids, so a query for any other (the wrong field, a constant) fails.
        FakeScales scales = known
            ? new FakeScales(WindowIdValue, scale, DisplayIdValue, scale)
            : new FakeScales(WindowIdValue + 1, 1f, DisplayIdValue + 1, 1f);

        bool added = SdlEventTranslator.TryAdd(SdlEventOf(type, WindowIdValue), buffer, Timestamp, ref scales);

        Assert.Equal(known, added);
        Assert.Equal(1, scales.Queries);
        Assert.Equal(known ? 1 : 0, buffer.Count);
        if (known)
        {
            PlatformEvent actual = buffer.AsBatch().Events[0];
            Assert.Equal(scale, actual.Scale);
            Assert.Equal(type == SdlEventType.WindowDisplayScaleChanged ? new WindowId(WindowIdValue) : default, actual.Window);
        }
    }

    [Theory]
    [InlineData(SdlEventType.First, WindowIdValue)]
    [InlineData(SdlEventType.Terminating, WindowIdValue)]
    [InlineData(SdlEventType.LowMemory, WindowIdValue)]
    [InlineData(SdlEventType.LocaleChanged, WindowIdValue)]
    [InlineData(SdlEventType.SystemThemeChanged, WindowIdValue)]
    [InlineData(SdlEventType.DisplayOrientation, WindowIdValue)]
    [InlineData(SdlEventType.DisplayMoved, WindowIdValue)]
    [InlineData(SdlEventType.DisplayDesktopModeChanged, WindowIdValue)]
    [InlineData(SdlEventType.DisplayUsableBoundsChanged, WindowIdValue)]
    [InlineData(SdlEventType.WindowMetalViewResized, WindowIdValue)]
    [InlineData(SdlEventType.WindowHitTest, WindowIdValue)]
    [InlineData(SdlEventType.WindowIccprofChanged, WindowIdValue)]
    [InlineData(SdlEventType.WindowSafeAreaChanged, WindowIdValue)]
    [InlineData(SdlEventType.WindowEnterFullscreen, WindowIdValue)]
    [InlineData(SdlEventType.WindowLeaveFullscreen, WindowIdValue)]
    [InlineData(SdlEventType.WindowDestroyed, WindowIdValue)]
    [InlineData(SdlEventType.WindowHdrStateChanged, WindowIdValue)]
    [InlineData(SdlEventType.TextEditing, WindowIdValue)]
    [InlineData(SdlEventType.TextEditingCandidates, WindowIdValue)]
    [InlineData(SdlEventType.KeymapChanged, WindowIdValue)]
    [InlineData(SdlEventType.KeyboardAdded, WindowIdValue)]
    [InlineData(SdlEventType.ScreenKeyboardShown, WindowIdValue)]
    [InlineData(SdlEventType.MouseAdded, WindowIdValue)]
    [InlineData(SdlEventType.MouseRemoved, WindowIdValue)]
    [InlineData(SdlEventType.JoystickAxisMotion, WindowIdValue)]
    [InlineData(SdlEventType.JoystickAdded, WindowIdValue)]
    [InlineData(SdlEventType.GamepadAdded, WindowIdValue)] // the pump adds the gamepad device events
    [InlineData(SdlEventType.GamepadRemoved, WindowIdValue)]
    [InlineData(SdlEventType.GamepadRemapped, WindowIdValue)]
    [InlineData(SdlEventType.GamepadTouchpadDown, WindowIdValue)]
    [InlineData(SdlEventType.GamepadSensorUpdate, WindowIdValue)]
    [InlineData(SdlEventType.FingerDown, WindowIdValue)]
    [InlineData(SdlEventType.FingerMotion, WindowIdValue)]
    [InlineData(SdlEventType.PinchBegin, WindowIdValue)]
    [InlineData(SdlEventType.ClipboardUpdate, WindowIdValue)]
    [InlineData(SdlEventType.DropFile, WindowIdValue)]
    [InlineData(SdlEventType.DropText, WindowIdValue)]
    [InlineData(SdlEventType.DropBegin, WindowIdValue)]
    [InlineData(SdlEventType.AudioDeviceAdded, WindowIdValue)]
    [InlineData(SdlEventType.AudioDeviceRemoved, WindowIdValue)]
    [InlineData(SdlEventType.SensorUpdate, WindowIdValue)]
    [InlineData(SdlEventType.PenProximityIn, WindowIdValue)]
    [InlineData(SdlEventType.PenDown, WindowIdValue)]
    [InlineData(SdlEventType.PenMotion, WindowIdValue)]
    [InlineData(SdlEventType.CameraDeviceAdded, WindowIdValue)]
    [InlineData(SdlEventType.User, WindowIdValue)]
    [InlineData((SdlEventType)uint.MaxValue, WindowIdValue)] // a type SDL may add later

    // Every window kind needs a window, so a window event SDL reports without one (id 0) is ignored.
    [InlineData(SdlEventType.WindowShown, 0u)]
    [InlineData(SdlEventType.WindowHidden, 0u)]
    [InlineData(SdlEventType.WindowExposed, 0u)]
    [InlineData(SdlEventType.WindowMoved, 0u)]
    [InlineData(SdlEventType.WindowResized, 0u)]
    [InlineData(SdlEventType.WindowPixelSizeChanged, 0u)]
    [InlineData(SdlEventType.WindowMinimized, 0u)]
    [InlineData(SdlEventType.WindowMaximized, 0u)]
    [InlineData(SdlEventType.WindowRestored, 0u)]
    [InlineData(SdlEventType.WindowMouseEnter, 0u)]
    [InlineData(SdlEventType.WindowMouseLeave, 0u)]
    [InlineData(SdlEventType.WindowFocusGained, 0u)]
    [InlineData(SdlEventType.WindowFocusLost, 0u)]
    [InlineData(SdlEventType.WindowCloseRequested, 0u)]
    [InlineData(SdlEventType.WindowDisplayChanged, 0u)]
    [InlineData(SdlEventType.WindowDisplayScaleChanged, 0u)]
    [InlineData(SdlEventType.WindowOccluded, 0u)]
    public void Ignored_AddsNothing(SdlEventType type, uint windowId)
    {
        PlatformEventBuffer buffer = NewBuffer();

        // A scale source that knows window 0, so the id-0 rows are ignored for the id, not for a failed query.
        FakeScales scales = new(windowId, WindowScale, DisplayIdValue, DisplayScale);

        bool added = SdlEventTranslator.TryAdd(SdlEventOf(type, windowId), buffer, Timestamp, ref scales);

        Assert.False(added);
        Assert.Equal(0, buffer.Count);
        Assert.Equal(0, buffer.AsBatch().Events.Length);
        Assert.Equal(0, scales.Queries);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("h\u00E9llo")] // 2-byte sequence
    [InlineData("\u65E5\u672C\u8A9E")] // 3-byte sequences
    [InlineData("\U0001F600")] // a 4-byte sequence
    [InlineData("")] // SDL never sends one, but it is valid UTF-8
    public void TextInput_CopiesUtf8UntilNul(string text)
    {
        // The bytes after the NUL must not be copied.
        byte[] expected = Encoding.UTF8.GetBytes(text);
        byte[] native = Pinned([.. expected, 0, (byte)'x', (byte)'y', 0]);
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        bool added;
        fixed (byte* pointer = native)
        {
            added = SdlEventTranslator.TryAdd(TextEvent(pointer, WindowIdValue), buffer, Timestamp, ref scales);
        }

        Assert.True(added);
        PlatformEvent actual = Assert.Single(buffer.AsBatch().Events.ToArray());
        Assert.Equal(PlatformEvent.CreateText(new(PlatformEventKind.TextInput, new WindowId(WindowIdValue), Timestamp), new TextEventData(0, expected.Length)), actual);
        Assert.Equal(expected, buffer.AsBatch().GetText(actual).ToArray());
        Assert.Equal(0, buffer.TruncatedTextCount);
    }

    [Fact]
    public void TextInput_LongerThanFreeSpace_IsCutAtCodePointAndCounted()
    {
        // 1,000 three-byte characters (3,000 bytes) into 2,048 bytes of text storage: 682 whole characters fit.
        byte[] native = Pinned([.. Encoding.UTF8.GetBytes(new string('\u65E5', 1000)), 0]);
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        bool added;
        fixed (byte* pointer = native)
        {
            added = SdlEventTranslator.TryAdd(TextEvent(pointer, 0), buffer, Timestamp, ref scales);
        }

        Assert.True(added);
        PlatformEvent actual = Assert.Single(buffer.AsBatch().Events.ToArray());
        Assert.Equal(default, actual.Window);
        Assert.Equal(new TextEventData(0, 2046), actual.Text);
        Assert.Equal(native.AsSpan(0, 2046).ToArray(), buffer.AsBatch().GetText(actual).ToArray());
        Assert.Equal(1, buffer.TruncatedTextCount);
    }

    [Theory]
    [InlineData(new byte[0], true)] // the null pointer row: the bytes aren't used
    [InlineData(new byte[] { 0x80, 0 }, false)] // a lone continuation byte
    [InlineData(new byte[] { 0x61, 0xE6, 0x97, 0 }, false)] // 'a' then a cut 3-byte sequence
    [InlineData(new byte[] { 0xC0, 0xAF, 0 }, false)] // an overlong '/'
    [InlineData(new byte[] { 0xED, 0xA0, 0x80, 0 }, false)] // a UTF-16 surrogate
    [InlineData(new byte[] { 0xF4, 0x90, 0x80, 0x80, 0 }, false)] // above U+10FFFF
    [InlineData(new byte[] { 0xFF, 0 }, false)]
    public void TextInput_InvalidOrNull_AddsNothing(byte[] bytes, bool isNull)
    {
        byte[] native = Pinned(bytes);
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        bool added;
        fixed (byte* pointer = native)
        {
            added = SdlEventTranslator.TryAdd(TextEvent(isNull ? null : pointer, WindowIdValue), buffer, Timestamp, ref scales);
        }

        Assert.False(added);
        Assert.Equal(0, buffer.Count);
        Assert.Equal(0, buffer.TruncatedTextCount);
    }

    // Keycodes and modifiers are SDL's encodings, so every value passes through unchanged, including bits and values
    // without a member.
    [Theory]
    [InlineData(SdlEventType.KeyDown, 97u, (ushort)0, (byte)0, false)] // 'a'
    [InlineData(SdlEventType.KeyDown, 13u, (ushort)0x00C0, (byte)0, false)] // Return with SDL_KMOD_CTRL
    [InlineData(SdlEventType.KeyDown, 1073741882u, (ushort)0x0001, (byte)1, true)] // F1 repeated, left Shift
    [InlineData(SdlEventType.KeyDown, 0u, (ushort)0xFFFF, (byte)2, true)] // every bit, any non-zero repeat
    [InlineData(SdlEventType.KeyUp, 0xFFFFFFFFu, (ushort)0x8000, (byte)0, false)] // Scroll Lock on
    [InlineData(SdlEventType.KeyUp, 0x10FFFFu, (ushort)0x0038, (byte)0, false)] // modifier bits SDL leaves unnamed
    public void KeyEvent_PassesKeycodeAndModifiers(SdlEventType type, uint key, ushort modifiers, byte repeat, bool isRepeat)
    {
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        bool added = SdlEventTranslator.TryAdd(KeyEvent(type, SdlScancode.Return, key, modifiers, repeat, 0), buffer, Timestamp, ref scales);

        Assert.True(added);
        PlatformEvent actual = Assert.Single(buffer.AsBatch().Events.ToArray());
        PlatformEventKind kind = type == SdlEventType.KeyDown ? PlatformEventKind.KeyDown : PlatformEventKind.KeyUp;
        Assert.Equal(new PlatformEventHeader(kind, default, Timestamp), actual.Header); // no window: default
        Assert.Equal(new KeyEventData(Scancode.Return, new Keycode(key), (KeyModifiers)modifiers, isRepeat), actual.Key);
        Assert.Equal(key, actual.Key.Keycode.Value);
        Assert.Equal(modifiers, (ushort)actual.Key.Modifiers);
    }

    // The payload uses SDL's normal convention: SDL_MOUSEWHEEL_FLIPPED amounts are negated back, so a natural-scrolling
    // setting doesn't reverse them. The pointer position is never negated.
    [Theory]
    [InlineData(SdlMouseWheelDirection.Normal, 1.5f, -2f, 1.5f, -2f)]
    [InlineData(SdlMouseWheelDirection.Normal, -0.25f, 3f, -0.25f, 3f)]
    [InlineData(SdlMouseWheelDirection.Flipped, 1.5f, -2f, -1.5f, 2f)]
    [InlineData(SdlMouseWheelDirection.Flipped, -0.25f, 3f, 0.25f, -3f)]
    [InlineData((SdlMouseWheelDirection)2, 1.5f, -2f, 1.5f, -2f)] // only FLIPPED flips
    public void Wheel_Flipped_IsNatural(SdlMouseWheelDirection direction, float x, float y, float expectedX, float expectedY)
    {
        PlatformEvent actual = TranslateOne(new SdlEvent { wheel = WheelEvent(direction, x, y, WindowIdValue) });

        Assert.Equal(new MouseWheelData(expectedX, expectedY, 10.5f, 20.25f), actual.MouseWheel);
    }

    // SDL's button numbers (SDL_BUTTON_LEFT = 1 ... SDL_BUTTON_X2 = 5, Brutal.Sdl/Generated/Sdl.Constants.gen.cs).
    [Theory]
    [InlineData((byte)1, MouseButton.Left)]
    [InlineData((byte)2, MouseButton.Middle)]
    [InlineData((byte)3, MouseButton.Right)]
    [InlineData((byte)4, MouseButton.X1)]
    [InlineData((byte)5, MouseButton.X2)]
    [InlineData((byte)6, (MouseButton)6)] // buttons beyond X2 keep their number
    [InlineData((byte)255, (MouseButton)255)]
    public void MouseButton_MapsSdlButtonNumbers(byte button, MouseButton expected)
    {
        SdlEvent sdlEvent = new()
        {
            button = new SdlMouseButtonEvent { type = SdlEventType.MouseButtonUp, button = button, clicks = 255, x = -4f, y = 1e6f },
        };

        PlatformEvent actual = TranslateOne(sdlEvent);

        Assert.Equal(new PlatformEventHeader(PlatformEventKind.MouseButtonUp, default, Timestamp), actual.Header);
        Assert.Equal(new MouseButtonData(expected, 255, -4f, 1e6f), actual.MouseButton);
    }

    // SDL_MouseButtonFlags bits; the state narrows to a byte, so buttons 9 and above are dropped.
    [Theory]
    [InlineData(0u, MouseButtons.None)]
    [InlineData(1u, MouseButtons.Left)]
    [InlineData(2u, MouseButtons.Middle)]
    [InlineData(4u, MouseButtons.Right)]
    [InlineData(8u, MouseButtons.X1)]
    [InlineData(16u, MouseButtons.X2)]
    [InlineData(0xE0u, (MouseButtons)0xE0)] // buttons 6-8, without a member
    [InlineData(0x100u, MouseButtons.None)] // button 9
    [InlineData(0xFFFFFF05u, MouseButtons.Left | MouseButtons.Right)]
    public void MouseMotion_MapsHeldButtons(uint state, MouseButtons expected)
    {
        SdlEvent sdlEvent = new()
        {
            motion = new SdlMouseMotionEvent { type = SdlEventType.MouseMotion, state = (SdlMouseButtonFlags)state, x = 1f, y = 2f, xrel = 3f, yrel = 4f },
        };

        PlatformEvent actual = TranslateOne(sdlEvent);

        Assert.Equal(new MouseMotionData(1f, 2f, 3f, 4f, expected), actual.MouseMotion);
    }

    public static TheoryData<byte, GamepadButton> GamepadButtonNumbers
    {
        get
        {
            TheoryData<byte, GamepadButton> rows = [];
            for (int i = 0; i < _sdlGamepadButtons.Length; i++)
            {
                rows.Add((byte)i, _sdlGamepadButtons[i]);
            }

            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(GamepadButtonNumbers))]
    public void GamepadButtons_Translate(byte button, GamepadButton expected)
    {
        GamepadButtonData data = new(new GamepadId(GamepadIdValue), expected);

        Assert.Equal(
            PlatformEvent.CreateGamepadButton(new(PlatformEventKind.GamepadButtonDown, default, Timestamp), data),
            TranslateOne(GamepadButtonEvent(SdlEventType.GamepadButtonDown, button)));
        Assert.Equal(
            PlatformEvent.CreateGamepadButton(new(PlatformEventKind.GamepadButtonUp, default, Timestamp), data),
            TranslateOne(GamepadButtonEvent(SdlEventType.GamepadButtonUp, button)));
    }

    // Both ends, the values beside them and beside the middle, on every axis; a trigger has no negative side.
    [Theory]
    [InlineData((short)-32768, -1f, 0f)]
    [InlineData((short)-32767, -1f, 0f)]
    [InlineData((short)-1, -1f / 32767f, 0f)]
    [InlineData((short)0, 0f, 0f)]
    [InlineData((short)1, 1f / 32767f, 1f / 32767f)]
    [InlineData((short)32767, 1f, 1f)]
    public void GamepadAxes_Normalise(short value, float stick, float trigger)
    {
        GamepadAxis[] sticks = [GamepadAxis.LeftX, GamepadAxis.LeftY, GamepadAxis.RightX, GamepadAxis.RightY];
        for (byte axis = 0; axis < 6; axis++)
        {
            // SDL's axes 4 and 5 are the triggers.
            GamepadAxisData expected = axis < 4
                ? new(new GamepadId(GamepadIdValue), sticks[axis], stick)
                : new(new GamepadId(GamepadIdValue), axis == 4 ? GamepadAxis.LeftTrigger : GamepadAxis.RightTrigger, trigger);

            PlatformEvent actual = TranslateOne(GamepadAxisEvent(axis, value));

            Assert.Equal(PlatformEvent.CreateGamepadAxis(new(PlatformEventKind.GamepadAxisMotion, default, Timestamp), expected), actual);
        }
    }

    // The first number behind SDL's last button and axis, and the highest one.
    [Theory]
    [InlineData((byte)26, (byte)6)]
    [InlineData((byte)255, (byte)255)]
    public void GamepadButtonOrAxis_WithoutAMember_AddsNothing(byte button, byte axis)
    {
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        Assert.False(SdlEventTranslator.TryAdd(GamepadButtonEvent(SdlEventType.GamepadButtonDown, button), buffer, Timestamp, ref scales));
        Assert.False(SdlEventTranslator.TryAdd(GamepadButtonEvent(SdlEventType.GamepadButtonUp, button), buffer, Timestamp, ref scales));
        Assert.False(SdlEventTranslator.TryAdd(GamepadAxisEvent(axis, 32767), buffer, Timestamp, ref scales));
        Assert.Equal(0, buffer.Count);
    }

    [Fact]
    public void TryAdd_NullBuffer_Throws()
    {
        FakeScales scales = new(WindowIdValue, WindowScale, DisplayIdValue, DisplayScale);

        Assert.Throws<ArgumentNullException>(
            "buffer", () => SdlEventTranslator.TryAdd(SdlEventOf(SdlEventType.Quit, 0), null!, Timestamp, ref scales));
    }

    [Fact]
    public void TryAdd_FullBuffer_ThrowsAndAddsNothing()
    {
        // The pump checks HasRoom first, so a full buffer is a bug the buffer reports.
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = new(WindowIdValue, WindowScale, DisplayIdValue, DisplayScale);
        SdlEvent quit = SdlEventOf(SdlEventType.Quit, 0);
        for (int i = 0; i < buffer.Capacity; i++)
        {
            Assert.True(SdlEventTranslator.TryAdd(quit, buffer, i, ref scales));
        }

        Assert.Throws<InvalidOperationException>(
            () => SdlEventTranslator.TryAdd(SdlEventOf(SdlEventType.WindowShown, WindowIdValue), buffer, Timestamp, ref scales));
        Assert.Equal(buffer.Capacity, buffer.Count);
    }

    [Fact]
    public void Translate_KeepsOrderAndTimestamps()
    {
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = new(WindowIdValue, WindowScale, DisplayIdValue, DisplayScale);

        Assert.True(SdlEventTranslator.TryAdd(SdlEventOf(SdlEventType.WindowFocusGained, WindowIdValue), buffer, 30, ref scales));
        Assert.False(SdlEventTranslator.TryAdd(SdlEventOf(SdlEventType.GamepadAdded, WindowIdValue), buffer, 20, ref scales));
        Assert.True(SdlEventTranslator.TryAdd(SdlEventOf(SdlEventType.Quit, 0), buffer, 10, ref scales));

        PlatformEvent[] events = buffer.AsBatch().Events.ToArray();
        Assert.Equal(2, events.Length);
        Assert.Equal(new PlatformEventHeader(PlatformEventKind.WindowFocusGained, new WindowId(WindowIdValue), 30), events[0].Header);
        Assert.Equal(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 10), events[1].Header);
    }

    [Fact]
    public void Translate_DoesNotAllocate()
    {
        SdlEventType[] types =
        [
            SdlEventType.Quit, SdlEventType.WindowShown, SdlEventType.WindowHidden, SdlEventType.WindowExposed,
            SdlEventType.WindowMoved, SdlEventType.WindowResized, SdlEventType.WindowPixelSizeChanged,
            SdlEventType.WindowMinimized, SdlEventType.WindowMaximized, SdlEventType.WindowRestored,
            SdlEventType.WindowMouseEnter, SdlEventType.WindowMouseLeave, SdlEventType.WindowFocusGained,
            SdlEventType.WindowFocusLost, SdlEventType.WindowCloseRequested, SdlEventType.WindowDisplayChanged,
            SdlEventType.WindowDisplayScaleChanged, SdlEventType.WindowOccluded, SdlEventType.DisplayAdded,
            SdlEventType.DisplayRemoved, SdlEventType.DisplayCurrentModeChanged, SdlEventType.DisplayContentScaleChanged,
            SdlEventType.KeyDown, SdlEventType.KeyUp, SdlEventType.TextInput, SdlEventType.MouseMotion,
            SdlEventType.MouseButtonDown, SdlEventType.MouseButtonUp, SdlEventType.MouseWheel,
            SdlEventType.GamepadButtonDown, SdlEventType.GamepadButtonUp, SdlEventType.GamepadAxisMotion,
            SdlEventType.GamepadTouchpadDown, SdlEventType.DropFile,
        ];
        var events = new SdlEvent[types.Length];
        for (int i = 0; i < types.Length; i++)
        {
            events[i] = SdlEventOf(types[i], WindowIdValue);
        }

        // 1,000 six-byte texts fit the text storage, so text is copied every time, not cut.
        PlatformEventBuffer buffer = new(1024, 8192);
        FakeScales scales = new(WindowIdValue, WindowScale, DisplayIdValue, DisplayScale);
        int added = TranslateEach(events, buffer, ref scales); // warm-up: JIT and first-call costs

        long before = GC.GetAllocatedBytesForCurrentThread();
        added += TranslateEach(events, buffer, ref scales);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(2 * 1000 * (types.Length - 2), added); // the last two are ignored
        Assert.Equal(0, buffer.TruncatedTextCount);
    }

    [Fact]
    public void SdlScaleSource_LiveWindowAndDisplay_ReadSdlScales()
    {
        using var variable = NativeEnvironmentVariable.Set("SDL_VIDEO_DRIVER", null);
        using SdlVideoSession session = StartDummy();
        WindowOptions options = new() { Title = "Platform.Sdl3.Tests", ContentSize = new(320, 200), Surface = WindowSurface.None };
        using SdlPlatformWindow window = session.CreateWindow(options).Value;
        uint primary = Sdl.PInvoke.GetPrimaryDisplay();
        SdlEventTranslator.SdlScaleSource source = default;

        // The dummy driver's display, and so its windows, are at scale 1 (as SdlDisplaysTests observes).
        Assert.True(source.TryGetWindowDisplayScale(window.Id, out float windowScale));
        Assert.Equal(window.DisplayScale, windowScale);
        Assert.Equal(1f, windowScale);
        Assert.True(source.TryGetDisplayContentScale(new DisplayId(primary), out float displayScale));
        Assert.Equal(1f, displayScale);
    }

    [Fact]
    public void SdlScaleSource_GoneWindowOrDisplay_Fails()
    {
        using var variable = NativeEnvironmentVariable.Set("SDL_VIDEO_DRIVER", null);
        using SdlVideoSession session = StartDummy();
        WindowOptions options = new() { Title = "Platform.Sdl3.Tests", ContentSize = new(320, 200), Surface = WindowSurface.None };
        SdlPlatformWindow window = session.CreateWindow(options).Value;
        WindowId closed = window.Id;
        window.Dispose();
        SdlEventTranslator.SdlScaleSource source = default;

        Assert.False(source.TryGetWindowDisplayScale(closed, out _));
        Assert.False(source.TryGetWindowDisplayScale(default, out _));
        Assert.False(source.TryGetDisplayContentScale(default, out _));

        // Display ids count up across SDL restarts, so an unknown id is derived from the primary's.
        Assert.False(source.TryGetDisplayContentScale(new DisplayId(Sdl.PInvoke.GetPrimaryDisplay() + 1), out _));
    }

    [Fact]
    public void SdlScaleSource_Queries_DoNotAllocate()
    {
        using var variable = NativeEnvironmentVariable.Set("SDL_VIDEO_DRIVER", null);
        using SdlVideoSession session = StartDummy();
        WindowOptions options = new() { Title = "Platform.Sdl3.Tests", ContentSize = new(320, 200), Surface = WindowSurface.None };
        using SdlPlatformWindow window = session.CreateWindow(options).Value;
        WindowId id = window.Id;
        DisplayId primary = new(Sdl.PInvoke.GetPrimaryDisplay());
        SdlEventTranslator.SdlScaleSource source = default;
        int read = QueryEach(source, id, primary); // warm-up

        long before = GC.GetAllocatedBytesForCurrentThread();
        read += QueryEach(source, id, primary);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(2 * 2 * 1000, read);
    }

    private static int QueryEach(SdlEventTranslator.SdlScaleSource source, WindowId window, DisplayId display)
    {
        int read = 0;
        for (int i = 0; i < 1000; i++)
        {
            read += source.TryGetWindowDisplayScale(window, out _) ? 1 : 0;
            read += source.TryGetDisplayContentScale(display, out _) ? 1 : 0;
        }

        return read;
    }

    private static int TranslateEach(SdlEvent[] events, PlatformEventBuffer buffer, ref FakeScales scales)
    {
        int added = 0;
        foreach (SdlEvent sdlEvent in events)
        {
            buffer.Clear();
            for (int i = 0; i < 1000; i++)
            {
                if (SdlEventTranslator.TryAdd(sdlEvent, buffer, i, ref scales))
                {
                    added++;
                }
            }
        }

        return added;
    }

    private static PlatformEventBuffer NewBuffer() => new(64, 2048);

    // A copy of the bytes on the pinned heap, which the garbage collector never moves.
    private static byte[] Pinned(ReadOnlySpan<byte> bytes)
    {
        byte[] pinned = GC.AllocateArray<byte>(bytes.Length, pinned: true);
        bytes.CopyTo(pinned);
        return pinned;
    }

    private static SdlEvent TextEvent(byte* text, uint windowId) =>
        new() { text = new SdlTextInputEvent { type = SdlEventType.TextInput, windowID = windowId, text = text } };

    private static SdlEvent KeyEvent(SdlEventType type, SdlScancode scancode, uint key, ushort modifiers, byte repeat, uint windowId) =>
        new()
        {
            key = new SdlKeyboardEvent
            {
                type = type,
                windowID = windowId,
                scancode = scancode,
                key = (SdlKeycode)key,
                mod = modifiers,
                repeat = repeat,
                down = type == SdlEventType.KeyDown ? (byte)1 : (byte)0,
            },
        };

    private static SdlMouseWheelEvent WheelEvent(SdlMouseWheelDirection direction, float x, float y, uint windowId) =>
        new()
        {
            type = SdlEventType.MouseWheel,
            windowID = windowId,
            which = 2,
            x = x,
            y = y,
            direction = direction,
            mouse_x = 10.5f,
            mouse_y = 20.25f,
            integer_x = (int)x,
            integer_y = (int)y,
        };

    private static SdlEvent GamepadButtonEvent(SdlEventType type, byte button) =>
        new()
        {
            gbutton = new SdlGamepadButtonEvent
            {
                type = type,
                which = GamepadIdValue,
                button = button,
                down = type == SdlEventType.GamepadButtonDown ? (byte)1 : (byte)0,
            },
        };

    private static SdlEvent GamepadAxisEvent(byte axis, short value) =>
        new() { gaxis = new SdlGamepadAxisEvent { type = SdlEventType.GamepadAxisMotion, which = GamepadIdValue, axis = axis, value = value } };

    private static PlatformEvent TranslateOne(SdlEvent sdlEvent)
    {
        PlatformEventBuffer buffer = NewBuffer();
        FakeScales scales = default;

        Assert.True(SdlEventTranslator.TryAdd(sdlEvent, buffer, Timestamp, ref scales));
        return Assert.Single(buffer.AsBatch().Events.ToArray());
    }

    private static SdlVideoSession StartDummy()
    {
        PlatformOptions options = new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = HeadlessMode.NoSurface };
        return SdlVideoSession.Start(options, null).Value;
    }

    // The SDL event a row describes. Window rows fill SDL's window view, display rows its display view; other types
    // only set the type, with the window view's bytes left non-zero so the union holds data where SDL would.
    private static SdlEvent SdlEventOf(SdlEventType type, uint windowId)
    {
        SdlEvent sdlEvent = default;
        if (type is >= SdlEventType.DisplayFirst and <= SdlEventType.DisplayLast)
        {
            sdlEvent.display = new SdlDisplayEvent { type = type, displayID = DisplayIdValue, data1 = Data1, data2 = Data2 };
        }
        else if (type is SdlEventType.KeyDown or SdlEventType.KeyUp)
        {
            // The Z key on a layout where it types 'z', pressed with left Shift and left Control.
            sdlEvent.key = new SdlKeyboardEvent
            {
                type = type,
                windowID = windowId,
                which = 3,
                scancode = SdlScancode.Z,
                key = (SdlKeycode)'z',
                mod = Modifiers,
                raw = 0x2C,
                down = type == SdlEventType.KeyDown ? (byte)1 : (byte)0,
            };
        }
        else if (type == SdlEventType.TextInput)
        {
            fixed (byte* text = _hello)
            {
                // Sound: _hello is on the pinned heap, so the pointer stays valid after the fixed block.
                sdlEvent.text = new SdlTextInputEvent { type = type, windowID = windowId, text = text };
            }
        }
        else if (type == SdlEventType.MouseMotion)
        {
            // Left and right held (SDL_BUTTON_LMASK | SDL_BUTTON_RMASK).
            sdlEvent.motion = new SdlMouseMotionEvent
            {
                type = type,
                windowID = windowId,
                which = 2,
                state = SdlMouseButtonFlags.Left | SdlMouseButtonFlags.Right,
                x = 10.5f,
                y = 20.25f,
                xrel = -1.5f,
                yrel = 3f,
            };
        }
        else if (type is SdlEventType.MouseButtonDown or SdlEventType.MouseButtonUp)
        {
            // SDL_BUTTON_RIGHT, double-clicked.
            sdlEvent.button = new SdlMouseButtonEvent
            {
                type = type,
                windowID = windowId,
                which = 2,
                button = 3,
                clicks = 2,
                x = 10.5f,
                y = 20.25f,
                down = type == SdlEventType.MouseButtonDown ? (byte)1 : (byte)0,
            };
        }
        else if (type == SdlEventType.MouseWheel)
        {
            sdlEvent.wheel = WheelEvent(SdlMouseWheelDirection.Normal, 0.5f, -2f, windowId);
        }
        else if (type is SdlEventType.GamepadButtonDown or SdlEventType.GamepadButtonUp)
        {
            sdlEvent = GamepadButtonEvent(type, 11);
        }
        else if (type == SdlEventType.GamepadAxisMotion)
        {
            sdlEvent = GamepadAxisEvent(3, -32768);
        }
        else if (type == SdlEventType.WindowDisplayChanged)
        {
            // SDL sends the new display's id in data1 (SDL_video.c, SDL_CheckWindowDisplayChanged).
            sdlEvent.window = new SdlWindowEvent { type = type, windowID = windowId, data1 = (int)DisplayIdValue };
        }
        else
        {
            sdlEvent.window = new SdlWindowEvent { type = type, windowID = windowId, data1 = Data1, data2 = Data2 };
        }

        return sdlEvent;
    }

    // The event each kind should produce from SdlEventOf's inputs, built with the Platform factories.
    private static PlatformEvent Expected(PlatformEventKind kind)
    {
        PlatformEventHeader window = new(kind, new WindowId(WindowIdValue), Timestamp);
        PlatformEventHeader platform = new(kind, default, Timestamp);
        return kind switch
        {
            PlatformEventKind.QuitRequested => PlatformEvent.Create(platform),
            PlatformEventKind.WindowResized or PlatformEventKind.WindowPixelSizeChanged =>
                PlatformEvent.CreateSize(window, new WindowSize(Data1, Data2)),
            PlatformEventKind.WindowDisplayChanged => PlatformEvent.CreateDisplay(window, new DisplayId(DisplayIdValue)),
            PlatformEventKind.WindowDisplayScaleChanged => PlatformEvent.CreateScale(window, WindowScale),
            PlatformEventKind.DisplayAdded or PlatformEventKind.DisplayRemoved or PlatformEventKind.DisplayCurrentModeChanged =>
                PlatformEvent.CreateDisplay(platform, new DisplayId(DisplayIdValue)),
            PlatformEventKind.DisplayContentScaleChanged =>
                PlatformEvent.CreateDisplayScale(platform, new DisplayId(DisplayIdValue), DisplayScale),
            PlatformEventKind.KeyDown or PlatformEventKind.KeyUp => PlatformEvent.CreateKey(
                window, new KeyEventData(Scancode.Z, new Keycode('z'), KeyModifiers.LeftShift | KeyModifiers.LeftControl, false)),
            PlatformEventKind.TextInput => PlatformEvent.CreateText(window, new TextEventData(0, 6)),
            PlatformEventKind.MouseMotion => PlatformEvent.CreateMouseMotion(
                window, new MouseMotionData(10.5f, 20.25f, -1.5f, 3f, MouseButtons.Left | MouseButtons.Right)),
            PlatformEventKind.MouseButtonDown or PlatformEventKind.MouseButtonUp =>
                PlatformEvent.CreateMouseButton(window, new MouseButtonData(MouseButton.Right, 2, 10.5f, 20.25f)),
            PlatformEventKind.MouseWheel => PlatformEvent.CreateMouseWheel(window, new MouseWheelData(0.5f, -2f, 10.5f, 20.25f)),
            PlatformEventKind.GamepadButtonDown or PlatformEventKind.GamepadButtonUp =>
                PlatformEvent.CreateGamepadButton(platform, new GamepadButtonData(new GamepadId(GamepadIdValue), GamepadButton.DpadUp)),
            PlatformEventKind.GamepadAxisMotion =>
                PlatformEvent.CreateGamepadAxis(platform, new GamepadAxisData(new GamepadId(GamepadIdValue), GamepadAxis.RightY, -1f)),
            _ => PlatformEvent.Create(window),
        };
    }

    // Knows one window's and one display's scale; every other id fails, as a gone window or display does in SDL.
    private struct FakeScales(uint window, float windowScale, uint display, float displayScale) : SdlEventTranslator.IScaleSource
    {
        public int Queries { get; private set; }

        public bool TryGetWindowDisplayScale(WindowId id, out float scale)
        {
            Queries++;
            scale = id.Value == window ? windowScale : 0f;
            return id.Value == window;
        }

        public bool TryGetDisplayContentScale(DisplayId id, out float scale)
        {
            Queries++;
            scale = id.Value == display ? displayScale : 0f;
            return id.Value == display;
        }
    }
}
