using System;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// One control of a keyboard or mouse that a binding names: a key, a mouse button, or one component of the mouse
/// movement, wheel or position.
/// </summary>
/// <remarks>
/// <para>
/// A control is its <see cref="Kind"/> and a <see cref="Code"/> whose meaning the kind gives:
/// </para>
/// <list type="bullet">
/// <item><description><see cref="ControlKind.Key"/>: the <see cref="Scancode"/> value.</description></item>
/// <item><description><see cref="ControlKind.Keycode"/>: the <see cref="Keycode"/>'s <c>Value</c>.</description></item>
/// <item><description><see cref="ControlKind.MouseButton"/>: the <see cref="MouseButton"/> value, 1 to 5.</description></item>
/// <item><description>
/// <see cref="ControlKind.MouseDelta"/>, <see cref="ControlKind.MouseWheel"/> and <see cref="ControlKind.MousePosition"/>:
/// the <see cref="AxisComponent"/>, 0 for X and 1 for Y.
/// </description></item>
/// <item><description>
/// <see cref="ControlKind.MouseWheelStep"/>: 0 for X+, 1 for X-, 2 for Y+ and 3 for Y-.
/// </description></item>
/// </list>
/// <para>
/// Only the factories (<see cref="ForKey"/> and the other <c>For</c> methods) make a control other than
/// <c>default(InputControl)</c>, whose kind is <see cref="ControlKind.None"/> and code <c>0</c>: it means unbound.
/// </para>
/// <para>
/// Equality compares the kind and the code. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>; a factory that throws allocates its exception.
/// </para>
/// </remarks>
public readonly record struct InputControl
{
    // Declared largest first, so the struct is 8 bytes: the code at offset 0, the kind at 4.
    private readonly uint _code;
    private readonly ControlKind _kind;

    private InputControl(ControlKind kind, uint code)
    {
        _kind = kind;
        _code = code;
    }

    /// <summary>The kind of control. <see cref="ControlKind.None"/> for <c>default(InputControl)</c>.</summary>
    public ControlKind Kind => _kind;

    /// <summary>The control's code, which <see cref="Kind"/> gives the meaning of. <c>0</c> for <c>default(InputControl)</c>.</summary>
    public uint Code => _code;

    /// <summary>
    /// <see langword="true"/> for the controls that read as a button, pressed or not: <see cref="ControlKind.Key"/>,
    /// <see cref="ControlKind.Keycode"/>, <see cref="ControlKind.MouseButton"/> and <see cref="ControlKind.MouseWheelStep"/>.
    /// <see langword="false"/> for every other kind, <see cref="ControlKind.None"/> included.
    /// </summary>
    public bool IsButtonLike =>
        _kind is ControlKind.Key or ControlKind.Keycode or ControlKind.MouseButton or ControlKind.MouseWheelStep;

    /// <summary>
    /// <see langword="true"/> for the controls that read an amount accumulated since the last read:
    /// <see cref="ControlKind.MouseDelta"/> and <see cref="ControlKind.MouseWheel"/>. <see langword="false"/> for every
    /// other kind, <see cref="ControlKind.None"/> included.
    /// </summary>
    public bool IsDelta => _kind is ControlKind.MouseDelta or ControlKind.MouseWheel;

    /// <summary>Returns the control for a physical key.</summary>
    /// <param name="scancode">The key. Must be a member of <see cref="Scancode"/> other than <see cref="Scancode.Unknown"/>.</param>
    /// <returns>A <see cref="ControlKind.Key"/> control whose code is the scancode's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="scancode"/> is <see cref="Scancode.Unknown"/> or a value without a member.
    /// </exception>
    public static InputControl ForKey(Scancode scancode)
    {
        if (!IsInRange(ControlKind.Key, (uint)scancode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(scancode), scancode, "The scancode must be a member of Scancode other than Unknown.");
        }

        return new(ControlKind.Key, (uint)scancode);
    }

    /// <summary>Returns the control for a key as the current keyboard layout names it.</summary>
    /// <param name="keycode">The key code. Any value other than <c>0</c>, SDL's unknown key.</param>
    /// <returns>A <see cref="ControlKind.Keycode"/> control whose code is the key code's <c>Value</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The value of <paramref name="keycode"/> is <c>0</c>.</exception>
    public static InputControl ForKeycode(Keycode keycode)
    {
        if (!IsInRange(ControlKind.Keycode, keycode.Value))
        {
            throw new ArgumentOutOfRangeException(nameof(keycode), keycode.Value, "The key code must not be 0, the unknown key.");
        }

        return new(ControlKind.Keycode, keycode.Value);
    }

    /// <summary>Returns the control for a mouse button.</summary>
    /// <param name="button">The button, <see cref="MouseButton.Left"/> to <see cref="MouseButton.X2"/>.</param>
    /// <returns>A <see cref="ControlKind.MouseButton"/> control whose code is the button's value, 1 to 5.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="button"/> is <see cref="MouseButton.None"/> or a value without a member.
    /// </exception>
    public static InputControl ForMouseButton(MouseButton button)
    {
        if (!IsInRange(ControlKind.MouseButton, (uint)button))
        {
            throw new ArgumentOutOfRangeException(nameof(button), button, "The button must be a MouseButton from Left to X2.");
        }

        return new(ControlKind.MouseButton, (uint)button);
    }

    /// <summary>Returns the control for one component of the mouse movement, in window coordinates.</summary>
    /// <param name="component">The component, <see cref="AxisComponent.X"/> or <see cref="AxisComponent.Y"/>.</param>
    /// <returns>A <see cref="ControlKind.MouseDelta"/> control whose code is the component's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="component"/> is a value without a member.</exception>
    public static InputControl ForMouseDelta(AxisComponent component) =>
        new(ControlKind.MouseDelta, RequireComponent(component));

    /// <summary>Returns the control for one component of the mouse wheel amount.</summary>
    /// <param name="component">The component, <see cref="AxisComponent.X"/> or <see cref="AxisComponent.Y"/>.</param>
    /// <returns>A <see cref="ControlKind.MouseWheel"/> control whose code is the component's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="component"/> is a value without a member.</exception>
    public static InputControl ForMouseWheel(AxisComponent component) =>
        new(ControlKind.MouseWheel, RequireComponent(component));

    /// <summary>Returns the button-like control for one direction of the mouse wheel.</summary>
    /// <param name="component">The wheel's component, <see cref="AxisComponent.X"/> or <see cref="AxisComponent.Y"/>.</param>
    /// <param name="negative"><see langword="true"/> for the negative direction, <see langword="false"/> for the positive.</param>
    /// <returns>
    /// A <see cref="ControlKind.MouseWheelStep"/> control whose code is 0 for X+, 1 for X-, 2 for Y+ and 3 for Y-.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="component"/> is a value without a member.</exception>
    public static InputControl ForMouseWheelStep(AxisComponent component, bool negative)
    {
        uint code = (RequireComponent(component) * 2) + (negative ? 1u : 0u);
        return new(ControlKind.MouseWheelStep, code);
    }

    /// <summary>Returns the control for one component of the mouse position, in window coordinates.</summary>
    /// <param name="component">The component, <see cref="AxisComponent.X"/> or <see cref="AxisComponent.Y"/>.</param>
    /// <returns>A <see cref="ControlKind.MousePosition"/> control whose code is the component's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="component"/> is a value without a member.</exception>
    public static InputControl ForMousePosition(AxisComponent component) =>
        new(ControlKind.MousePosition, RequireComponent(component));

    /// <summary>Reads a control from its text form, the form input maps and user bindings store.</summary>
    /// <param name="text">
    /// The text: <c>key:</c> and a <see cref="Scancode"/> member name, <c>keycode:</c> and one character or <c>0x</c>
    /// and 8 hex digits, <c>mouse:</c> and a <see cref="MouseButton"/> member name, <c>mouse-delta:</c>,
    /// <c>mouse-wheel:</c> or <c>mouse-position:</c> and an <see cref="AxisComponent"/> name, or <c>mouse-wheel:</c> and
    /// <c>X+</c>, <c>X-</c>, <c>Y+</c> or <c>Y-</c> for a wheel step.
    /// </param>
    /// <param name="control">The control the text names, or <c>default(InputControl)</c> when this returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="text"/> is exactly one control's text form.</returns>
    /// <remarks>
    /// <para>
    /// Prefixes match exactly, in lower case. Member names match the declared names ignoring case
    /// (<c>key:lctrl</c> reads as <c>key:Lctrl</c>), never numbers or comma lists; <c>Unknown</c> and <c>None</c> are
    /// rejected. Nothing else is accepted: no white space anywhere, and not <c>none</c>, the text of
    /// <c>default(InputControl)</c>.
    /// </para>
    /// <para>
    /// A <c>keycode:</c> character is one Unicode scalar (a surrogate pair is one) that is not white space, a control
    /// character or a format character (Unicode category Cf, such as U+200B); ASCII upper-case letters fold to lower
    /// case, because SDL reports letter keys as lower-case code points (<c>keycode:I</c> reads as <c>keycode:i</c>),
    /// and no other character folds. The hex form,
    /// <c>keycode:0x</c> with exactly 8 hex digits in either case, names any key code but <c>0</c> and never folds
    /// (<c>keycode:0x00000049</c> stays upper-case <c>I</c>).
    /// </para>
    /// <para>
    /// Safe to call from any thread. Allocates nothing: the name tables it reads are built once per process, on first
    /// use, so they never depend on a cache that a garbage collection drops.
    /// </para>
    /// </remarks>
    public static bool TryParse(ReadOnlySpan<char> text, out InputControl control) => ControlText.TryParse(text, out control);

    /// <summary>Returns the control's text form, which <see cref="TryParse"/> reads back as the same control.</summary>
    /// <returns>
    /// The text form, with member names in their declared casing (<c>key:Lctrl</c>, <c>mouse:X1</c>,
    /// <c>mouse-wheel:Y-</c>), or <c>none</c> for <c>default(InputControl)</c>, which <see cref="TryParse"/> rejects
    /// because files omit unbound controls. Allocates.
    /// </returns>
    /// <remarks>
    /// A key code is written as its character (<c>keycode:i</c>) when it is one, except in two cases written in the hex
    /// form with upper-case digits, like every other key code (<c>keycode:0x4000003A</c>): the ASCII upper-case letters
    /// (<c>keycode:0x00000049</c>), which the character form would fold, and white space, control and format (Unicode
    /// category Cf) characters (Space is <c>keycode:0x00000020</c>, U+200B <c>keycode:0x0000200B</c>), so every text is
    /// visible. Never throws. For a kind or code that no factory makes (only unsafe code can make one), it writes a
    /// diagnostic text that <see cref="TryParse"/> rejects.
    /// </remarks>
    public override string ToString() => ControlText.Write(this);

    /// <summary>
    /// <see langword="true"/> for a control a factory makes: a kind that is a member of <see cref="ControlKind"/> other
    /// than <c>None</c>, and a code in its range. Never throws and allocates nothing.
    /// </summary>
    internal bool IsValid => IsInRange(_kind, _code);

    /// <summary>Returns whether <paramref name="scancode"/> is a member of <see cref="Scancode"/> other than <c>Unknown</c>.</summary>
    /// <param name="scancode">The value to check.</param>
    /// <returns><see langword="true"/> when <see cref="ForKey"/> accepts the value.</returns>
    /// <remarks>
    /// A check over the ranges of member values in <c>src/BrutalEngine.Platform/Scancode.cs</c>, not
    /// <see cref="Enum.IsDefined{TEnum}(TEnum)"/>: that reads a cache the runtime keeps only through a weak handle, so its
    /// first call after a garbage collection allocates. A test compares this check with <c>Enum.IsDefined</c> for every
    /// value, so a member that Platform adds fails it until the ranges here include the new value.
    /// </remarks>
    internal static bool IsKeyScancode(Scancode scancode) => (ushort)scancode switch
    {
        >= 4 and <= 129 => true, // A ... Volumedown
        >= 133 and <= 164 => true, // KpComma ... Exsel
        >= 176 and <= 221 => true, // Kp00 ... KpHexadecimal
        >= 224 and <= 231 => true, // Lctrl ... Rgui
        >= 257 and <= 290 => true, // Mode ... Endcall
        _ => false,
    };

    // The one place the codes' ranges are, for the factories and for the rules of an input map. No code is in the range of
    // None or of an undefined kind.
    private static bool IsInRange(ControlKind kind, uint code) => kind switch
    {
        ControlKind.Key => code <= ushort.MaxValue && IsKeyScancode((Scancode)code),
        ControlKind.Keycode => code != 0,
        ControlKind.MouseButton => code is >= (uint)MouseButton.Left and <= (uint)MouseButton.X2,
        ControlKind.MouseDelta or ControlKind.MouseWheel or ControlKind.MousePosition => code <= (uint)AxisComponent.Y,
        ControlKind.MouseWheelStep => code <= 3, // X+, X-, Y+ and Y-
        _ => false,
    };

    /// <summary>Returns the code of <paramref name="component"/>: <c>0</c> for X, <c>1</c> for Y.</summary>
    /// <param name="component">The component an axis factory was given.</param>
    /// <returns>The component's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="component"/> is a value without a member.</exception>
    private static uint RequireComponent(AxisComponent component)
    {
        if (!IsInRange(ControlKind.MouseDelta, (uint)component)) // the range of every axis kind
        {
            throw new ArgumentOutOfRangeException(nameof(component), component, "The component must be X or Y.");
        }

        return (uint)component;
    }
}
