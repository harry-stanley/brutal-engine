namespace BrutalEngine.Platform;

/// <summary>
/// The payload of a <c>GamepadButtonDown</c> or <c>GamepadButtonUp</c> event: which button of which gamepad.
/// </summary>
/// <param name="Gamepad">
/// The gamepad whose button changed. It may be gone from <see cref="IPlatform.Gamepads"/> already: that list is as it is
/// after the whole batch of events.
/// </param>
/// <param name="Button">The button that was pressed or released.</param>
/// <remarks>
/// <para>
/// 8 bytes with no references (the gamepad at 0, the button at 4, then 3 bytes of padding), so it fits the event's
/// payload at offsets 16 to 23 (docs/design/input.md section 6, "What Platform adds after the 0.2.0 release"). A
/// plain value: the constructor stores both fields as given, a <see cref="Button"/> value without a member included.
/// </para>
/// <para>
/// Equality compares every field. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct GamepadButtonData(GamepadId Gamepad, GamepadButton Button);
