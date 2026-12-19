using System;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ControlEnumTests
{
    [Fact]
    public void ControlKind_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Controls":
        // None = 0, Key, Keycode, MouseButton, MouseDelta, MouseWheel, MouseWheelStep, MousePosition.
        (string Name, byte Value)[] expected =
        [
            ("None", 0), ("Key", 1), ("Keycode", 2), ("MouseButton", 3), ("MouseDelta", 4), ("MouseWheel", 5),
            ("MouseWheelStep", 6), ("MousePosition", 7),
        ];

        Assert.Equal(expected, NamesAndValues<ControlKind>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(ControlKind)));
        Assert.Equal(ControlKind.None, default(ControlKind));
    }

    [Fact]
    public void AxisComponent_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Controls": public enum AxisComponent : byte { X = 0, Y }
        (string Name, byte Value)[] expected = [("X", 0), ("Y", 1)];

        Assert.Equal(expected, NamesAndValues<AxisComponent>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(AxisComponent)));
        Assert.Equal(AxisComponent.X, default(AxisComponent));
    }

    private static (string Name, byte Value)[] NamesAndValues<T>()
        where T : struct, Enum
    {
        T[] values = Enum.GetValues<T>();
        (string Name, byte Value)[] actual = new (string, byte)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            actual[i] = (Enum.GetName(values[i])!, Convert.ToByte(values[i], System.Globalization.CultureInfo.InvariantCulture));
        }

        return actual;
    }
}
