using System;
using System.Numerics;
using BrutalEngine.Input.Recording;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// The raw state of the keyboard and the mouse, kept by applying each pump's events in order: which keys and buttons are
/// held, where the pointer is, and how far it and the wheel moved in the last batch.
/// </summary>
/// <remarks>
/// <para>
/// Presses, motion, wheel amounts and text count while the input window has the focus, from that window and from events that
/// name no window. Releases always count, from any window, so a key pressed in the game's window and released over another
/// one doesn't stay down. The window is taken to have the focus at first, and again after a skipped batch, which may have
/// held the event that gave it back.
/// </para>
/// <para>
/// A release that never arrives must not leave a control down either. So everything held is released, in scancode order
/// and then in button order, when the input window loses the focus, when it gets it back, when it is restored, and at the
/// start of the batch after a skipped one. The first is where the OS stops reporting releases. The others catch the
/// releases of batches that never got here, a focus loss included.
/// </para>
/// <para>
/// Not thread-safe: its service uses it on one thread. Only the constructor allocates. The state has a fixed size, so a
/// batch of any size allocates nothing.
/// </para>
/// </remarks>
internal sealed class InputDevices
{
    /// <summary>
    /// The number of scancodes with a state of their own: SDL's scancodes end at 511. Scancode 0 is among them but never
    /// goes down, because it stands for every key the backend can't tell apart.
    /// </summary>
    public const int ScancodeCount = 512;

    private const int BitsPerWord = 64;

    private readonly WindowId _window;
    private readonly ulong[] _keysDown = new ulong[ScancodeCount / BitsPerWord];

    // The keycode each held key was pressed under, and default for a key that is up.
    private readonly Keycode[] _keycodes = new Keycode[ScancodeCount];
    private MouseButtons _buttons;
    private Vector2 _position;
    private bool _isInWindow;
    private bool _isFocused = true;
    private bool _isSkipPending;

    /// <summary>Creates the state with nothing held, the pointer outside the window and the window focused.</summary>
    /// <param name="window">The input window, or default when every window is one.</param>
    public InputDevices(WindowId window) => _window = window;

    /// <summary>The input window, or default when every window is one.</summary>
    public WindowId Window => _window;

    /// <summary>Whether the input window has the focus, after the last change.</summary>
    public bool IsFocused => _isFocused;

    /// <summary>Whether <see cref="MarkSkipped"/> was called and no <see cref="Apply"/> has come since.</summary>
    public bool IsSkipPending => _isSkipPending;

    /// <summary>The pointer and the buttons after the last change.</summary>
    public MouseSnapshot Mouse => new(_position, _buttons, _isInWindow);

    /// <summary>
    /// The motion of the last batch, added up over its events since the last <see cref="ClearAmounts"/>, in window coordinates.
    /// </summary>
    public Vector2 Motion { get; private set; }

    /// <summary>
    /// The wheel amounts of the last batch, added up in the same way: +X scrolls right, +Y away from the user.
    /// </summary>
    public Vector2 Wheel { get; private set; }

    /// <summary>Whether a key is held.</summary>
    /// <param name="scancode">The key. Any value: one without a state of its own is never held.</param>
    /// <returns><see langword="true"/> while the key is down.</returns>
    public bool IsKeyDown(Scancode scancode) =>
        IsTracked(scancode) && (_keysDown[(int)scancode / BitsPerWord] & BitOf((int)scancode)) != 0;

    /// <summary>The keycode a held key was pressed under.</summary>
    /// <param name="scancode">The key. Any value.</param>
    /// <returns>The keycode its press reported, or default when the key isn't held.</returns>
    public Keycode KeycodeOf(Scancode scancode) => IsTracked(scancode) ? _keycodes[(int)scancode] : default;

    /// <summary>
    /// Notes that a batch was lost: before its first event, the next <see cref="Apply"/> releases everything held and takes
    /// the input window to have the focus. Several calls before it are one.
    /// </summary>
    public void MarkSkipped() => _isSkipPending = true;

    /// <summary>
    /// Zeroes <see cref="Motion"/> and <see cref="Wheel"/>. A listener can call it: the events after its own count again.
    /// </summary>
    public void ClearAmounts()
    {
        Motion = Vector2.Zero;
        Wheel = Vector2.Zero;
    }

    /// <summary>
    /// Starts a frame: zeroes <see cref="Motion"/> and <see cref="Wheel"/>, puts right what a skipped batch may have left
    /// wrong (see <see cref="MarkSkipped"/>), then applies the batch's events in order.
    /// </summary>
    /// <typeparam name="TListener">The listener's type.</typeparam>
    /// <param name="events">The batch. Read here and not kept.</param>
    /// <param name="listener">
    /// Told about each key and button that changes, about key repeats, the wheel and text. See <see cref="IControlListener"/>.
    /// </param>
    public void Apply<TListener>(PlatformEventBatch events, ref TListener listener)
        where TListener : struct, IControlListener
    {
        ClearAmounts();
        if (_isSkipPending)
        {
            _isSkipPending = false;
            _isFocused = true;
            ReleaseAll(ref listener);
        }

        foreach (ref readonly PlatformEvent platformEvent in events.Events)
        {
            ApplyEvent(in events, in platformEvent, ref listener);
        }
    }

    /// <summary>
    /// Takes the state that a recording starts with, in place of everything there is: a noted skip and the frame's amounts go
    /// too. Tells no listener. Allocates nothing.
    /// </summary>
    /// <param name="start">The state. Its keys have to be from 1 to 511.</param>
    public void Restore(in RecordingStart start)
    {
        Array.Clear(_keysDown);
        Array.Clear(_keycodes);
        foreach (HeldKey key in start.HeldKeys)
        {
            _keysDown[(int)key.Scancode / BitsPerWord] |= BitOf((int)key.Scancode);
            _keycodes[(int)key.Scancode] = key.Keycode;
        }

        _buttons = start.HeldButtons;
        _position = start.MousePosition;
        _isInWindow = start.IsInWindow;
        _isFocused = start.IsFocused;
        _isSkipPending = false;
        ClearAmounts();
    }

    private static bool IsTracked(Scancode scancode) => scancode != Scancode.Unknown && (int)scancode < ScancodeCount;

    private static ulong BitOf(int scancode) => 1UL << (scancode % BitsPerWord);

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    // The button's flag, or none for a value without a member. Without the range check a shift would wrap: button 33
    // would be Left.
    private static MouseButtons FlagOf(MouseButton button) =>
        button is >= MouseButton.Left and <= MouseButton.X2 ? (MouseButtons)(1 << ((int)button - 1)) : MouseButtons.None;

    private void ApplyEvent<TListener>(in PlatformEventBatch events, in PlatformEvent platformEvent, ref TListener listener)
        where TListener : struct, IControlListener
    {
        switch (platformEvent.Kind)
        {
            case PlatformEventKind.KeyDown when IsNewInput(in platformEvent):
                PressKey(platformEvent.Key, ref listener);
                break;
            case PlatformEventKind.KeyUp:
                ReleaseKey(platformEvent.Key.Scancode, ref listener);
                break;
            case PlatformEventKind.MouseButtonDown when IsNewInput(in platformEvent):
                PressButton(platformEvent.MouseButton.Button, ref listener);
                break;
            case PlatformEventKind.MouseButtonUp:
                ReleaseButton(platformEvent.MouseButton.Button, ref listener);
                break;
            case PlatformEventKind.MouseMotion when IsNewInput(in platformEvent):
                Move(platformEvent.MouseMotion);
                break;
            case PlatformEventKind.MouseWheel when IsNewInput(in platformEvent):
                Scroll(platformEvent.MouseWheel, ref listener);
                break;
            case PlatformEventKind.TextInput when IsNewInput(in platformEvent):
                listener.TextEntered(events.GetText(in platformEvent));
                break;
            case PlatformEventKind.WindowMouseEntered when IsFromInputWindow(in platformEvent):
                _isInWindow = true;
                break;
            case PlatformEventKind.WindowMouseLeft when IsFromInputWindow(in platformEvent):
                _isInWindow = false;
                break;
            case PlatformEventKind.WindowFocusLost when IsFromInputWindow(in platformEvent):
                _isFocused = false;
                ReleaseAll(ref listener);
                break;
            case PlatformEventKind.WindowFocusGained when IsFromInputWindow(in platformEvent):
                _isFocused = true;
                ReleaseAll(ref listener);
                break;
            case PlatformEventKind.WindowRestored when IsFromInputWindow(in platformEvent):
                ReleaseAll(ref listener);
                break;
            default:
                break;
        }
    }

    private bool IsNewInput(in PlatformEvent platformEvent) => _isFocused && IsFromInputWindow(in platformEvent);

    private bool IsFromInputWindow(in PlatformEvent platformEvent) =>
        _window == default || platformEvent.Window == default || platformEvent.Window == _window;

    private void ReleaseAll<TListener>(ref TListener listener)
        where TListener : struct, IControlListener
    {
        for (int word = 0; word < _keysDown.Length; word++)
        {
            for (ulong down = _keysDown[word]; down != 0; down &= down - 1)
            {
                ReleaseKey((Scancode)((word * BitsPerWord) + BitOperations.TrailingZeroCount(down)), ref listener);
            }
        }

        for (MouseButton button = MouseButton.Left; button <= MouseButton.X2; button++)
        {
            ReleaseButton(button, ref listener);
        }
    }

    private void PressKey<TListener>(KeyEventData key, ref TListener listener)
        where TListener : struct, IControlListener
    {
        int index = (int)key.Scancode;
        if (IsKeyDown(key.Scancode) && key.IsRepeat)
        {
            listener.KeyRepeated(key.Scancode, _keycodes[index]);
        }

        if (key.IsRepeat || !IsTracked(key.Scancode) || IsKeyDown(key.Scancode))
        {
            return;
        }

        _keysDown[index / BitsPerWord] |= BitOf(index);
        _keycodes[index] = key.Keycode;
        listener.KeyChanged(key.Scancode, key.Keycode, isDown: true);
    }

    private void ReleaseKey<TListener>(Scancode scancode, ref TListener listener)
        where TListener : struct, IControlListener
    {
        if (!IsKeyDown(scancode))
        {
            return;
        }

        int index = (int)scancode;
        Keycode keycode = _keycodes[index];
        _keysDown[index / BitsPerWord] &= ~BitOf(index);
        _keycodes[index] = default;
        listener.KeyChanged(scancode, keycode, isDown: false);
    }

    private void PressButton<TListener>(MouseButton button, ref TListener listener)
        where TListener : struct, IControlListener
    {
        MouseButtons flag = FlagOf(button);
        if ((_buttons | flag) != _buttons)
        {
            _buttons |= flag;
            listener.ButtonChanged(button, isDown: true);
        }
    }

    private void ReleaseButton<TListener>(MouseButton button, ref TListener listener)
        where TListener : struct, IControlListener
    {
        MouseButtons flag = FlagOf(button);
        if ((_buttons & flag) != 0)
        {
            _buttons &= ~flag;
            listener.ButtonChanged(button, isDown: false);
        }
    }

    private void Move(MouseMotionData motion)
    {
        Vector2 position = new(motion.X, motion.Y);
        Vector2 delta = new(motion.DeltaX, motion.DeltaY);
        if (IsFinite(position) && IsFinite(delta))
        {
            _position = position;
            Motion += delta;
        }
    }

    private void Scroll<TListener>(MouseWheelData wheel, ref TListener listener)
        where TListener : struct, IControlListener
    {
        Vector2 amounts = new(wheel.X, wheel.Y);
        if (IsFinite(amounts) && IsFinite(new(wheel.MouseX, wheel.MouseY)))
        {
            Wheel += amounts;
            listener.WheelTurned(amounts);
        }
    }
}
