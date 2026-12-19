namespace BrutalEngine.Platform;

/// <summary>One gamepad axis: SDL's <c>SDL_GamepadAxis</c>, the two sticks and the two triggers.</summary>
/// <remarks>
/// <para>
/// The values are SDL 3's (<c>SDL_GAMEPAD_AXIS_LEFTX</c> is 0 ... <c>SDL_GAMEPAD_AXIS_RIGHT_TRIGGER</c> is 5), so a
/// backend translates SDL's axis with a cast. SDL's <c>SDL_GAMEPAD_AXIS_INVALID</c> (-1) has no member and is never
/// translated, and neither is <c>SDL_GAMEPAD_AXIS_COUNT</c>. <c>default(GamepadAxis)</c> is <see cref="LeftX"/>, a
/// real axis.
/// </para>
/// <para>
/// Backed by a <see langword="byte"/>, so an axis event fits the event payload. The values are fixed: new members are
/// only ever added, never renumbered.
/// </para>
/// </remarks>
public enum GamepadAxis : byte
{
    /// <summary>The left stick's horizontal axis (<c>SDL_GAMEPAD_AXIS_LEFTX</c>).</summary>
    LeftX = 0,

    /// <summary>The left stick's vertical axis (<c>SDL_GAMEPAD_AXIS_LEFTY</c>).</summary>
    LeftY = 1,

    /// <summary>The right stick's horizontal axis (<c>SDL_GAMEPAD_AXIS_RIGHTX</c>).</summary>
    RightX = 2,

    /// <summary>The right stick's vertical axis (<c>SDL_GAMEPAD_AXIS_RIGHTY</c>).</summary>
    RightY = 3,

    /// <summary>The left trigger (<c>SDL_GAMEPAD_AXIS_LEFT_TRIGGER</c>).</summary>
    LeftTrigger = 4,

    /// <summary>The right trigger (<c>SDL_GAMEPAD_AXIS_RIGHT_TRIGGER</c>).</summary>
    RightTrigger = 5,
}
