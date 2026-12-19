namespace BrutalEngine.Input;

/// <summary>The kind of device control an <c>InputControl</c> names, which also says what its code means.</summary>
/// <remarks>
/// <para>
/// Backed by a <see langword="byte"/>. <see cref="None"/> is <c>default(ControlKind)</c>, the kind of an unbound
/// control. The values are fixed: new members are only ever added, never renumbered.
/// </para>
/// </remarks>
public enum ControlKind : byte
{
    /// <summary>No control (value 0), the default: the kind of <c>default(InputControl)</c>, which means unbound.</summary>
    None = 0,

    /// <summary>A physical key. The code is the key's <c>Scancode</c> value.</summary>
    Key = 1,

    /// <summary>A key as the current keyboard layout names it. The code is the key's <c>Keycode.Value</c>.</summary>
    Keycode = 2,

    /// <summary>A mouse button. The code is the <c>MouseButton</c> value, 1 (left) to 5 (second extra button).</summary>
    MouseButton = 3,

    /// <summary>
    /// One component of the mouse movement, in window coordinates. The code is the <see cref="AxisComponent"/>.
    /// </summary>
    MouseDelta = 4,

    /// <summary>One component of the wheel amount. The code is the <see cref="AxisComponent"/>.</summary>
    MouseWheel = 5,

    /// <summary>One direction of the wheel, button-like. The code is 0 for X+, 1 for X-, 2 for Y+ and 3 for Y-.</summary>
    MouseWheelStep = 6,

    /// <summary>
    /// One component of the mouse position, in window coordinates. The code is the <see cref="AxisComponent"/>.
    /// </summary>
    MousePosition = 7,
}
