using System;
using System.Linq;
using Brutal.SdlApi;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

// The gamepad enums carry SDL's values (docs/design/input.md section 6). These compare them with BRUTAL's generated
// SdlGamepadButton, SdlGamepadAxis and SdlGamepadType (Brutal.Sdl/Generated/Enums/), the independent source. SDL
// writes Leftx, Lefty, Rightx, Righty and Xboxone, so names are compared ignoring case.
public sealed class GamepadEnumMirrorTests
{
    // SDL members that are not buttons, axes or types: SDL_GAMEPAD_*_INVALID (-1) and the *_COUNT sentinels.
    private static readonly string[] _sdlOnly = ["Invalid", "Count"];

    public static TheoryData<Type, Type> EnumPairs => new()
    {
        { typeof(GamepadButton), typeof(SdlGamepadButton) },
        { typeof(GamepadAxis), typeof(SdlGamepadAxis) },
        { typeof(GamepadType), typeof(SdlGamepadType) },
    };

    [Theory]
    [MemberData(nameof(EnumPairs))]
    public void EachMember_MatchesSdlByNameIgnoringCase(Type engineEnum, Type sdlEnum)
    {
        string[] engineNames = Enum.GetNames(engineEnum);
        string[] sdlNames = Enum.GetNames(sdlEnum);

        // Guards the loop below against passing on an enum with no members.
        Assert.NotEmpty(engineNames);
        foreach (string name in engineNames)
        {
            string[] matches = [.. sdlNames.Where(sdlName => string.Equals(sdlName, name, StringComparison.OrdinalIgnoreCase))];
            string sdlName = Assert.Single(matches);
            Assert.Equal(ValueOf(sdlEnum, sdlName), ValueOf(engineEnum, name));
        }
    }

    [Theory]
    [MemberData(nameof(EnumPairs))]
    public void MemberSets_EqualSdlMinusInvalidAndCount(Type engineEnum, Type sdlEnum)
    {
        string[] expected =
        [
            .. Enum.GetNames(sdlEnum)
                .Where(name => !_sdlOnly.Contains(name, StringComparer.Ordinal))
                .Select(name => name.ToUpperInvariant())
                .Order(StringComparer.Ordinal),
        ];
        string[] actual = [.. Enum.GetNames(engineEnum).Select(name => name.ToUpperInvariant()).Order(StringComparer.Ordinal)];

        Assert.Equal(expected, actual);
    }

    private static long ValueOf(Type enumType, string name)
    {
        return Convert.ToInt64(Enum.Parse(enumType, name, ignoreCase: false), null);
    }
}
