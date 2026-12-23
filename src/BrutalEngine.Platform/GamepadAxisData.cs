using System.Globalization;

namespace BrutalEngine.Platform;

/// <summary>
/// The payload of a <c>GamepadAxisMotion</c> event: which axis of which gamepad moved, and its new value.
/// </summary>
/// <param name="Gamepad">
/// The gamepad whose axis moved. It may be gone from <see cref="IPlatform.Gamepads"/> already: that list is as it is after
/// the whole batch of events.
/// </param>
/// <param name="Axis">The axis that moved.</param>
/// <param name="Value">
/// The axis's new value. Backends report it normalised (sticks from -1 to 1, negative up and left; triggers from 0 to
/// 1, docs/design/input.md section 6); this record stores it as given.
/// </param>
/// <remarks>
/// <para>
/// 12 bytes with no references (the gamepad at 0, the axis at 4, the value at 8), so it fits the event's payload at
/// offsets 16 to 27 (docs/design/input.md section 6, "What Platform adds after the 0.2.0 release"). A plain value:
/// the constructor stores every field as given. It doesn't check <see cref="Value"/>'s range or that it is finite, and
/// doesn't normalise it; producing normalised values is the backend's job.
/// </para>
/// <para>
/// Equality compares every field; <see cref="Value"/> compares as <see cref="float.Equals(float)"/> does. Immutable
/// and safe to use from any thread. No member allocates, except <c>ToString</c>, which formats with the invariant
/// culture.
/// </para>
/// </remarks>
public readonly record struct GamepadAxisData(GamepadId Gamepad, GamepadAxis Axis, float Value)
{
    /// <summary>
    /// Returns every field in the record's usual form, for example
    /// <c>GamepadAxisData { Gamepad = GamepadId { Value = 3 }, Axis = LeftY, Value = -0.5 }</c>.
    /// </summary>
    /// <returns>
    /// A diagnostic string, formatted with the invariant culture whatever the current culture is. Allocates.
    /// </returns>
    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture, $"GamepadAxisData {{ Gamepad = {Gamepad}, Axis = {Axis}, Value = {Value} }}");
}
