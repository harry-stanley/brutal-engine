namespace BrutalEngine.Platform;

/// <summary>Identifies a gamepad for as long as it stays connected: SDL's <c>SDL_JoystickID</c>.</summary>
/// <param name="Value">The backend's id for the gamepad. <c>0</c> is invalid.</param>
/// <remarks>
/// <para>
/// <c>default(GamepadId)</c> (<see cref="Value"/> <c>0</c>) is invalid: it names no gamepad. Every connected gamepad
/// has a non-zero id, and a gamepad that is unplugged and plugged in again gets a new one. The constructor accepts
/// <c>0</c>; the rule is documented, not enforced.
/// </para>
/// <para>
/// A plain value, so events that carry it stay unmanaged. Equality compares <see cref="Value"/>. Immutable and safe to
/// use from any thread. No member allocates, except <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct GamepadId(uint Value);
