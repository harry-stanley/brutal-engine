namespace BrutalEngine.Platform;

/// <summary>
/// The payload of a <c>GamepadAdded</c>, <c>GamepadRemoved</c> or <c>GamepadRemapped</c> event: the gamepad it is
/// about.
/// </summary>
/// <param name="Gamepad">
/// The gamepad that was connected, disconnected or remapped, as the backend reported it. Even one that was connected may be
/// gone from <see cref="IPlatform.Gamepads"/> already: that list is as it is after the whole batch of events.
/// </param>
/// <remarks>
/// <para>
/// 4 bytes with no references, so it fits the event's payload at offsets 16 to 19 (docs/design/input.md section 6,
/// "What Platform adds after the 0.2.0 release"). A plain value: the constructor stores <paramref name="Gamepad"/>
/// as given, the invalid default included.
/// </para>
/// <para>
/// Equality compares <see cref="Gamepad"/>. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct GamepadDeviceData(GamepadId Gamepad);
