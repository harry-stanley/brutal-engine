using System;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class BindingEnumTests
{
    [Fact]
    public void CompositeKind_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Bindings and processors":
        // public enum CompositeKind : byte { None = 0, Axis1D, Axis2D, Vector2 }
        (string Name, byte Value)[] expected = [("None", 0), ("Axis1D", 1), ("Axis2D", 2), ("Vector2", 3)];

        Assert.Equal(expected, NamesAndValues<CompositeKind>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(CompositeKind)));
        Assert.Equal(CompositeKind.None, default(CompositeKind));
    }

    [Fact]
    public void CompositePart_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Bindings and processors":
        // public enum CompositePart : byte { None = 0, Negative, Positive, Up, Down, Left, Right, X, Y }
        (string Name, byte Value)[] expected =
        [
            ("None", 0), ("Negative", 1), ("Positive", 2), ("Up", 3), ("Down", 4), ("Left", 5), ("Right", 6), ("X", 7),
            ("Y", 8),
        ];

        Assert.Equal(expected, NamesAndValues<CompositePart>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(CompositePart)));
        Assert.Equal(CompositePart.None, default(CompositePart));
    }

    [Fact]
    public void ProcessorKind_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 1, "Bindings and processors", without Custom, which a later
        // change adds: public enum ProcessorKind : byte { None = 0, Deadzone, Scale, Invert, Normalize }
        (string Name, byte Value)[] expected = [("None", 0), ("Deadzone", 1), ("Scale", 2), ("Invert", 3), ("Normalize", 4)];

        Assert.Equal(expected, NamesAndValues<ProcessorKind>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(ProcessorKind)));
        Assert.Equal(ProcessorKind.None, default(ProcessorKind));
    }

    [Fact]
    public void RebindResolution_Values_MatchTheNote()
    {
        // Written from docs/design/input.md section 5:
        // public enum RebindResolution : byte { KeepConflicts = 0, UnbindConflicts, Swap }
        (string Name, byte Value)[] expected = [("KeepConflicts", 0), ("UnbindConflicts", 1), ("Swap", 2)];

        Assert.Equal(expected, NamesAndValues<RebindResolution>());
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(RebindResolution)));
        Assert.Equal(RebindResolution.KeepConflicts, default(RebindResolution));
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
