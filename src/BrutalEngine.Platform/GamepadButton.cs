namespace BrutalEngine.Platform;

/// <summary>One gamepad button: SDL's <c>SDL_GamepadButton</c>, named by position rather than by label.</summary>
/// <remarks>
/// <para>
/// The values are SDL 3's (<c>SDL_GAMEPAD_BUTTON_SOUTH</c> is 0 ... <c>SDL_GAMEPAD_BUTTON_MISC6</c> is 25), so a backend
/// translates SDL's button with a cast. SDL's <c>SDL_GAMEPAD_BUTTON_INVALID</c> (-1) has no member and is never
/// translated, and neither is <c>SDL_GAMEPAD_BUTTON_COUNT</c>. <c>default(GamepadButton)</c> is
/// <see cref="South"/>, a real button.
/// </para>
/// <para>
/// Backed by a <see langword="byte"/>, so a button event fits the event payload. The face buttons are named by
/// position, because their labels differ between makers. The values are fixed: new members are only ever added,
/// never renumbered.
/// </para>
/// </remarks>
public enum GamepadButton : byte
{
    /// <summary>The bottom face button: A on Xbox, cross on PlayStation (<c>SDL_GAMEPAD_BUTTON_SOUTH</c>).</summary>
    South = 0,

    /// <summary>The right face button: B on Xbox, circle on PlayStation (<c>SDL_GAMEPAD_BUTTON_EAST</c>).</summary>
    East = 1,

    /// <summary>The left face button: X on Xbox, square on PlayStation (<c>SDL_GAMEPAD_BUTTON_WEST</c>).</summary>
    West = 2,

    /// <summary>The top face button: Y on Xbox, triangle on PlayStation (<c>SDL_GAMEPAD_BUTTON_NORTH</c>).</summary>
    North = 3,

    /// <summary>The back or select button (<c>SDL_GAMEPAD_BUTTON_BACK</c>).</summary>
    Back = 4,

    /// <summary>The guide or home button (<c>SDL_GAMEPAD_BUTTON_GUIDE</c>).</summary>
    Guide = 5,

    /// <summary>The start button (<c>SDL_GAMEPAD_BUTTON_START</c>).</summary>
    Start = 6,

    /// <summary>The left stick pressed in (<c>SDL_GAMEPAD_BUTTON_LEFT_STICK</c>).</summary>
    LeftStick = 7,

    /// <summary>The right stick pressed in (<c>SDL_GAMEPAD_BUTTON_RIGHT_STICK</c>).</summary>
    RightStick = 8,

    /// <summary>The left shoulder button (<c>SDL_GAMEPAD_BUTTON_LEFT_SHOULDER</c>).</summary>
    LeftShoulder = 9,

    /// <summary>The right shoulder button (<c>SDL_GAMEPAD_BUTTON_RIGHT_SHOULDER</c>).</summary>
    RightShoulder = 10,

    /// <summary>Up on the directional pad (<c>SDL_GAMEPAD_BUTTON_DPAD_UP</c>).</summary>
    DpadUp = 11,

    /// <summary>Down on the directional pad (<c>SDL_GAMEPAD_BUTTON_DPAD_DOWN</c>).</summary>
    DpadDown = 12,

    /// <summary>Left on the directional pad (<c>SDL_GAMEPAD_BUTTON_DPAD_LEFT</c>).</summary>
    DpadLeft = 13,

    /// <summary>Right on the directional pad (<c>SDL_GAMEPAD_BUTTON_DPAD_RIGHT</c>).</summary>
    DpadRight = 14,

    /// <summary>The first extra button, such as the Xbox Series X share button or the PS5 microphone button (<c>SDL_GAMEPAD_BUTTON_MISC1</c>).</summary>
    Misc1 = 15,

    /// <summary>The upper or primary paddle under the right hand (<c>SDL_GAMEPAD_BUTTON_RIGHT_PADDLE1</c>).</summary>
    RightPaddle1 = 16,

    /// <summary>The upper or primary paddle under the left hand (<c>SDL_GAMEPAD_BUTTON_LEFT_PADDLE1</c>).</summary>
    LeftPaddle1 = 17,

    /// <summary>The lower or secondary paddle under the right hand (<c>SDL_GAMEPAD_BUTTON_RIGHT_PADDLE2</c>).</summary>
    RightPaddle2 = 18,

    /// <summary>The lower or secondary paddle under the left hand (<c>SDL_GAMEPAD_BUTTON_LEFT_PADDLE2</c>).</summary>
    LeftPaddle2 = 19,

    /// <summary>The PS4 and PS5 touchpad pressed in (<c>SDL_GAMEPAD_BUTTON_TOUCHPAD</c>).</summary>
    Touchpad = 20,

    /// <summary>The second extra button (<c>SDL_GAMEPAD_BUTTON_MISC2</c>).</summary>
    Misc2 = 21,

    /// <summary>The third extra button (<c>SDL_GAMEPAD_BUTTON_MISC3</c>).</summary>
    Misc3 = 22,

    /// <summary>The fourth extra button (<c>SDL_GAMEPAD_BUTTON_MISC4</c>).</summary>
    Misc4 = 23,

    /// <summary>The fifth extra button (<c>SDL_GAMEPAD_BUTTON_MISC5</c>).</summary>
    Misc5 = 24,

    /// <summary>The sixth extra button (<c>SDL_GAMEPAD_BUTTON_MISC6</c>).</summary>
    Misc6 = 25,
}
