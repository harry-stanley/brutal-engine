namespace BrutalEngine.Input;

/// <summary>Which control a rebind makes of a key that the player presses.</summary>
/// <remarks>
/// Backed by a <see langword="byte"/>. <see cref="Scancode"/> is <c>default(RebindKeyMode)</c>. The values are fixed: new
/// members are only ever added, never renumbered.
/// </remarks>
public enum RebindKeyMode : byte
{
    /// <summary>
    /// The physical key, as a <see cref="ControlKind.Key"/> control (value 0), the default: it stays in its place on the
    /// keyboard when the layout changes.
    /// </summary>
    Scancode = 0,

    /// <summary>
    /// The key as the keyboard layout names it, as a <see cref="ControlKind.Keycode"/> control (value 1): it stays with its
    /// letter when the layout changes.
    /// </summary>
    Keycode = 1,
}
