using System;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ActionKindTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Actions and their ids":
        // public enum ActionKind : byte { Button = 0, Axis1D, Axis2D }
        (string Name, byte Value)[] expected = [("Button", 0), ("Axis1D", 1), ("Axis2D", 2)];

        ActionKind[] values = Enum.GetValues<ActionKind>();
        (string Name, byte Value)[] actual = new (string, byte)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            actual[i] = (Enum.GetName(values[i])!, (byte)values[i]);
        }

        Assert.Equal(expected, actual);
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(ActionKind)));
    }

    [Fact]
    public void Default_IsButton()
    {
        Assert.Equal(ActionKind.Button, default(ActionKind));
    }
}
