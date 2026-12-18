namespace BrutalEngine.Platform;

/// <summary>The kind of a gamepad: SDL's <c>SDL_GamepadType</c>, so a game can show the matching button labels.</summary>
/// <remarks>
/// <para>
/// The values are SDL 3's (<c>SDL_GAMEPAD_TYPE_UNKNOWN</c> is 0 ... <c>SDL_GAMEPAD_TYPE_GAMECUBE</c> is 11), so a
/// backend translates SDL's type with a cast. <c>SDL_GAMEPAD_TYPE_COUNT</c> has no member. <c>default(GamepadType)</c>
/// is <see cref="Unknown"/>.
/// </para>
/// <para>
/// Backed by a <see langword="byte"/>. The values are fixed: new members are only ever added, never renumbered.
/// </para>
/// </remarks>
public enum GamepadType : byte
{
    /// <summary>A gamepad SDL can't identify (<c>SDL_GAMEPAD_TYPE_UNKNOWN</c>).</summary>
    Unknown = 0,

    /// <summary>A standard gamepad with no specific type (<c>SDL_GAMEPAD_TYPE_STANDARD</c>).</summary>
    Standard = 1,

    /// <summary>An Xbox 360 controller (<c>SDL_GAMEPAD_TYPE_XBOX360</c>).</summary>
    Xbox360 = 2,

    /// <summary>An Xbox One or Xbox Series controller (<c>SDL_GAMEPAD_TYPE_XBOXONE</c>).</summary>
    XboxOne = 3,

    /// <summary>A PlayStation 3 controller (<c>SDL_GAMEPAD_TYPE_PS3</c>).</summary>
    Ps3 = 4,

    /// <summary>A PlayStation 4 controller (<c>SDL_GAMEPAD_TYPE_PS4</c>).</summary>
    Ps4 = 5,

    /// <summary>A PlayStation 5 controller (<c>SDL_GAMEPAD_TYPE_PS5</c>).</summary>
    Ps5 = 6,

    /// <summary>A Nintendo Switch Pro Controller (<c>SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_PRO</c>).</summary>
    NintendoSwitchPro = 7,

    /// <summary>A single left Nintendo Switch Joy-Con (<c>SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_LEFT</c>).</summary>
    NintendoSwitchJoyconLeft = 8,

    /// <summary>A single right Nintendo Switch Joy-Con (<c>SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_RIGHT</c>).</summary>
    NintendoSwitchJoyconRight = 9,

    /// <summary>A pair of Nintendo Switch Joy-Cons used as one gamepad (<c>SDL_GAMEPAD_TYPE_NINTENDO_SWITCH_JOYCON_PAIR</c>).</summary>
    NintendoSwitchJoyconPair = 10,

    /// <summary>A GameCube controller (<c>SDL_GAMEPAD_TYPE_GAMECUBE</c>).</summary>
    Gamecube = 11,
}
