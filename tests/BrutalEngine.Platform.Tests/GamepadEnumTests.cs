using System;
using System.Linq;
using Xunit;

namespace BrutalEngine.Platform.Tests;

// The tables are written from docs/design/input.md section 6 ("What Platform adds after the 0.2.0 release"), whose
// values are SDL 3's SDL_GamepadButton, SDL_GamepadAxis and SDL_GamepadType. Platform.Sdl3.Tests compares the same
// enums with BRUTAL's generated SDL enums.
public sealed class GamepadEnumTests
{
    private static readonly (string Name, byte Value)[] _expectedButtons =
    [
        ("South", 0), ("East", 1), ("West", 2), ("North", 3), ("Back", 4), ("Guide", 5), ("Start", 6),
        ("LeftStick", 7), ("RightStick", 8), ("LeftShoulder", 9), ("RightShoulder", 10), ("DpadUp", 11),
        ("DpadDown", 12), ("DpadLeft", 13), ("DpadRight", 14), ("Misc1", 15), ("RightPaddle1", 16),
        ("LeftPaddle1", 17), ("RightPaddle2", 18), ("LeftPaddle2", 19), ("Touchpad", 20), ("Misc2", 21),
        ("Misc3", 22), ("Misc4", 23), ("Misc5", 24), ("Misc6", 25),
    ];

    private static readonly (string Name, byte Value)[] _expectedAxes =
    [
        ("LeftX", 0), ("LeftY", 1), ("RightX", 2), ("RightY", 3), ("LeftTrigger", 4), ("RightTrigger", 5),
    ];

    private static readonly (string Name, byte Value)[] _expectedTypes =
    [
        ("Unknown", 0), ("Standard", 1), ("Xbox360", 2), ("XboxOne", 3), ("Ps3", 4), ("Ps4", 5), ("Ps5", 6),
        ("NintendoSwitchPro", 7), ("NintendoSwitchJoyconLeft", 8), ("NintendoSwitchJoyconRight", 9),
        ("NintendoSwitchJoyconPair", 10), ("Gamecube", 11),
    ];

    [Fact]
    public void GamepadButton_Values_MatchTheNote()
    {
        Assert.Equal(_expectedButtons, NamesAndValues<GamepadButton>());
    }

    [Fact]
    public void GamepadAxis_Values_MatchTheNote()
    {
        Assert.Equal(_expectedAxes, NamesAndValues<GamepadAxis>());
    }

    [Fact]
    public void GamepadType_Values_MatchTheNote()
    {
        Assert.Equal(_expectedTypes, NamesAndValues<GamepadType>());
    }

    [Theory]
    [InlineData(typeof(GamepadButton))]
    [InlineData(typeof(GamepadAxis))]
    [InlineData(typeof(GamepadType))]
    public void UnderlyingType_IsByteWithoutFlags(Type enumType)
    {
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(enumType));
        Assert.False(enumType.IsDefined(typeof(FlagsAttribute), inherit: false));
    }

    [Fact]
    public void Defaults_AreTheValueZeroMembers()
    {
        Assert.Equal("South", Enum.GetName(default(GamepadButton)));
        Assert.Equal("LeftX", Enum.GetName(default(GamepadAxis)));
        Assert.Equal("Unknown", Enum.GetName(default(GamepadType)));
    }

    private static (string, byte)[] NamesAndValues<T>()
        where T : struct, Enum
    {
        return [.. Enum.GetValues<T>().Select(value => (Enum.GetName(value)!, Convert.ToByte(value, null)))];
    }
}
