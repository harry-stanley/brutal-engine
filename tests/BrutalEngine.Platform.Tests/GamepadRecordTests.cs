using System;
using System.Collections.Generic;
using System.Globalization;
using Xunit;

namespace BrutalEngine.Platform.Tests;

public sealed class GamepadRecordTests
{
    private static readonly GamepadInfo _info = new() { Id = new GamepadId(1), Name = "Pad" };

    // Each record built with its defaults, the same value with every default written out, and one value per changed member.
    public static TheoryData<object, object, object[]> Records => new()
    {
        {
            _info,
            new GamepadInfo { Id = new GamepadId(1), Name = "Pad", Type = GamepadType.Unknown, VendorId = 0, ProductId = 0, HasRumble = false },
            [
                _info with { Id = new GamepadId(2) }, _info with { Name = "pad" }, _info with { Type = GamepadType.Ps5 },
                _info with { VendorId = 1 }, _info with { ProductId = 1 }, _info with { HasRumble = true },
            ]
        },
        {
            default(GamepadRumble),
            new GamepadRumble(0f, 0f, TimeSpan.Zero),
            [new GamepadRumble(1f, 0f, TimeSpan.Zero), new GamepadRumble(0f, 1f, TimeSpan.Zero), new GamepadRumble(0f, 0f, new TimeSpan(1))]
        },
    };

    [Theory]
    [MemberData(nameof(Records))]
    public void Defaults_AndEquality(object value, object same, IEnumerable<object> others)
    {
        Assert.Equal(value, same);
        Assert.Equal(value.GetHashCode(), same.GetHashCode());
        Assert.All(others, other => Assert.NotEqual(value, other));
    }

    [Fact]
    public void GamepadRumble_ToString_UsesTheInvariantCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(
                "GamepadRumble { LowFrequency = 0.25, HighFrequency = 0.5, Duration = 00:00:01.5000000 }",
                new GamepadRumble(0.25f, 0.5f, TimeSpan.FromSeconds(1.5)).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
