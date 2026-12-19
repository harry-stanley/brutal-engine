using System;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class InputProcessorTests
{
    [Theory]
    [InlineData(nameof(InputProcessor.Deadzone), 0.125f, 0.875f, ProcessorKind.Deadzone, 0.125f, 0.875f)]
    [InlineData(nameof(InputProcessor.Scale), 2.5f, -0.5f, ProcessorKind.Scale, 2.5f, -0.5f)]
    [InlineData(nameof(InputProcessor.Scale), 0f, 0f, ProcessorKind.Scale, 0f, 0f)]
    [InlineData(nameof(InputProcessor.Scale), float.MaxValue, float.MinValue, ProcessorKind.Scale, float.MaxValue, float.MinValue)]
    [InlineData(nameof(InputProcessor.Invert), 1f, 0f, ProcessorKind.Invert, 1f, 0f)]
    [InlineData(nameof(InputProcessor.Invert), 0f, 1f, ProcessorKind.Invert, 0f, 1f)]
    [InlineData(nameof(InputProcessor.Invert), 1f, 1f, ProcessorKind.Invert, 1f, 1f)]
    [InlineData(nameof(InputProcessor.Invert), 0f, 0f, ProcessorKind.Invert, 0f, 0f)]
    [InlineData(nameof(InputProcessor.Normalize), 0f, 0f, ProcessorKind.Normalize, 0f, 0f)]
    public void Factories_SetFields(string factory, float a, float b, ProcessorKind kind, float x, float y)
    {
        // Invert's rows pass its two flags as 1 (true) and 0 (false).
        InputProcessor processor = factory switch
        {
            nameof(InputProcessor.Deadzone) => InputProcessor.Deadzone(a, b),
            nameof(InputProcessor.Scale) => InputProcessor.Scale(a, b),
            nameof(InputProcessor.Invert) => InputProcessor.Invert(a != 0f, b != 0f),
            nameof(InputProcessor.Normalize) => InputProcessor.Normalize(),
            _ => throw new ArgumentOutOfRangeException(nameof(factory)),
        };

        Assert.Equal(kind, processor.Kind);
        Assert.Equal(x, processor.X);
        Assert.Equal(y, processor.Y);
    }

    [Fact]
    public void Default_IsNone()
    {
        InputProcessor none = default;

        Assert.Equal(ProcessorKind.None, none.Kind);
        Assert.Equal(0f, none.X);
        Assert.Equal(0f, none.Y);
        Assert.NotEqual(InputProcessor.Normalize(), none);
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(0.999f, 1f)]
    [InlineData(0f, 0.001f)]
    [InlineData(0.5f, 0.5001f)]
    public void Deadzone_Edges_Accepted(float lower, float upper)
    {
        var processor = InputProcessor.Deadzone(lower, upper);

        Assert.Equal(ProcessorKind.Deadzone, processor.Kind);
        Assert.Equal(lower, processor.X);
        Assert.Equal(upper, processor.Y);
    }

    [Theory]
    [InlineData(0.5f, 0.5f, "upper")]
    [InlineData(0f, 0f, "upper")]
    [InlineData(0.6f, 0.4f, "upper")]
    [InlineData(0f, 1.001f, "upper")]
    [InlineData(0f, float.PositiveInfinity, "upper")]
    [InlineData(0.5f, float.NaN, "upper")]
    [InlineData(-0.001f, 0.5f, "lower")]
    [InlineData(float.NegativeInfinity, 0.5f, "lower")]
    [InlineData(float.NaN, 0.5f, "lower")]
    [InlineData(1f, 1f, "lower")]
    [InlineData(1.5f, 2f, "lower")]
    [InlineData(-0.001f, 1.001f, "lower")]
    [InlineData(float.NaN, float.NaN, "lower")]
    public void Deadzone_Invalid_Throws(float lower, float upper, string parameter)
    {
        // The last two rows break both arguments: the lower bound is checked first.
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(() => InputProcessor.Deadzone(lower, upper));

        Assert.Equal(parameter, exception.ParamName);
        Assert.Contains(parameter == "lower" ? "at least 0 and below 1" : "above the lower bound and at most 1", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(float.NaN, 1f, "x")]
    [InlineData(float.PositiveInfinity, 1f, "x")]
    [InlineData(float.NegativeInfinity, 1f, "x")]
    [InlineData(1f, float.NaN, "y")]
    [InlineData(1f, float.PositiveInfinity, "y")]
    [InlineData(1f, float.NegativeInfinity, "y")]
    [InlineData(float.NaN, float.PositiveInfinity, "x")]
    public void Scale_NonFinite_Throws(float x, float y, string parameter)
    {
        // The last row breaks both factors: x is checked first.
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => InputProcessor.Scale(x, y));

        Assert.Equal(parameter, exception.ParamName);
        Assert.Contains("must be finite", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_ComparesKindAndArguments()
    {
        var scale = InputProcessor.Scale(1f, 0f);

        Assert.Equal(InputProcessor.Scale(1f, 0f), scale);
        Assert.True(scale == InputProcessor.Scale(1f, 0f));
        Assert.Equal(scale.GetHashCode(), InputProcessor.Scale(1f, 0f).GetHashCode());

        // Invert(true, false) has the same arguments, 1 and 0, and another kind.
        Assert.NotEqual(InputProcessor.Invert(true, false), scale);
        Assert.NotEqual(InputProcessor.Scale(2f, 0f), scale);
        Assert.NotEqual(InputProcessor.Scale(1f, 2f), scale);
        Assert.True(scale != InputProcessor.Scale(1f, 2f));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = InputProcessor.Scale(3f, 0.5f);
        _ = Exercise(boxed, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxed, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every member except ToString, each factory with arguments that change per round, folding each result into
    // the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            int step = i % 100;
            float fraction = step / 200f;
            var deadzone = InputProcessor.Deadzone(fraction, fraction + 0.25f);
            var scale = InputProcessor.Scale(fraction, -fraction);
            var invert = InputProcessor.Invert((i & 1) != 0, (i & 2) != 0);
            var normalize = InputProcessor.Normalize();
            InputProcessor copy = scale with { };

            checksum += (long)deadzone.Kind + (long)(deadzone.X * 100f) + (long)(deadzone.Y * 100f);
            checksum += (long)scale.Kind + (long)(scale.X * 100f) + (long)(scale.Y * 100f);
            checksum += (long)invert.Kind + (long)invert.X + (long)invert.Y;
            checksum += (long)normalize.Kind;
            checksum += scale.GetHashCode();
            checksum += scale.Equals(copy) ? 1 : 0;
            checksum += scale.Equals(deadzone) ? 1 : 0;
            checksum += scale.Equals(boxed) ? 1 : 0;
            checksum += scale == copy ? 1 : 0;
            checksum += invert != normalize ? 1 : 0;
        }

        return checksum;
    }
}
