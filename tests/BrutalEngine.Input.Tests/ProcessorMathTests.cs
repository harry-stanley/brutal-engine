using System;
using System.Numerics;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.ProcessorKind;

namespace BrutalEngine.Input.Tests;

public sealed class ProcessorMathTests
{
    // The expected values come from a script outside the engine that rounds every operation to single precision. Around
    // the bounds the inputs are the floats next to them: 0.19999999, 0.2 and 0.20000002; 0.79999995, 0.8 and 0.8000001.
    [Theory]
    [InlineData(Deadzone, 0.2f, 0.8f, 0f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.19999999f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.2f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.20000002f, 2.4835268E-08f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.35f, 0.24999997f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.5f, 0.5f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.79999995f, 0.9999999f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.8f, 1f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.8000001f, 1f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 1f, 1f)]
    [InlineData(Deadzone, 0.2f, 0.8f, -0.19999999f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, -0.5f, -0.5f)]
    [InlineData(Deadzone, 0.2f, 0.8f, -0.8f, -1f)]
    [InlineData(Deadzone, 0.2f, 0.8f, -3f, -1f)]
    [InlineData(Deadzone, 0f, 1f, 0f, 0f)]
    [InlineData(Deadzone, 0f, 1f, -0.25f, -0.25f)]
    [InlineData(Scale, 0.5f, 100f, -3f, -1.5f)]
    [InlineData(Scale, -2f, 100f, 3f, -6f)]
    [InlineData(Invert, 1f, 0f, 0.75f, -0.75f)]
    [InlineData(Invert, 1f, 1f, -3f, 3f)]
    [InlineData(Invert, 0f, 1f, 0.75f, 0.75f)]
    [InlineData(Normalize, 0f, 0f, 0.75f, 0.75f)]
    [InlineData(Normalize, 0f, 0f, 1f, 1f)]
    [InlineData(Normalize, 0f, 0f, 1.0000001f, 1f)]
    [InlineData(Normalize, 0f, 0f, -0.75f, -0.75f)]
    [InlineData(Normalize, 0f, 0f, -1f, -1f)]
    [InlineData(Normalize, 0f, 0f, -3f, -1f)]
    public void Scalar_MatchesTable(ProcessorKind kind, float x, float y, float value, float expected) =>
        Assert.Equal(expected, ProcessorMath.Run([InputProcessor.Unchecked(kind, x, y)], value));

    [Theory]
    [InlineData(Deadzone, 0.2f, 0.8f, 0f, 0f, 0f, 0f)]
    [InlineData(Deadzone, 0f, 1f, 0f, 0f, 0f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.1f, 0.1f, 0f, 0f)] // 0.14 long
    [InlineData(Deadzone, 0.2f, 0.8f, 0.12f, 0.16f, 0f, 0f)] // 0.2 long
    [InlineData(Deadzone, 0.2f, 0.8f, 0.19999999f, 0f, 0f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0f, 0.20000002f, 0f, 2.4835268E-08f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.3f, 0.4f, 0.3f, 0.4f)] // 0.5 long, and so is the result
    [InlineData(Deadzone, 0.2f, 0.8f, -0.3f, 0.4f, -0.3f, 0.4f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0f, -0.5f, 0f, -0.5f)]
    [InlineData(Deadzone, 0.2f, 0.8f, -0.79999995f, 0f, -0.9999999f, 0f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.48f, 0.64f, 0.59999996f, 0.79999995f)] // 0.8 long
    [InlineData(Deadzone, 0.2f, 0.8f, 0f, 0.8000001f, 0f, 1f)]
    [InlineData(Deadzone, 0.2f, 0.8f, 0.6f, 0.8f, 0.6f, 0.8f)] // 1 long
    [InlineData(Deadzone, 0.2f, 0.8f, 3f, -4f, 0.6f, -0.8f)]
    [InlineData(Scale, 0.5f, -2f, 3f, 5f, 1.5f, -10f)]
    [InlineData(Invert, 1f, 0f, 0.25f, 0.5f, -0.25f, 0.5f)]
    [InlineData(Invert, 0f, 1f, 0.25f, 0.5f, 0.25f, -0.5f)]
    [InlineData(Invert, 1f, 1f, 0.25f, -0.5f, -0.25f, 0.5f)]
    [InlineData(Invert, 0f, 0f, 0.25f, 0.5f, 0.25f, 0.5f)]
    [InlineData(Normalize, 0f, 0f, 0f, 0f, 0f, 0f)]
    [InlineData(Normalize, 0f, 0f, 0.3f, 0.4f, 0.3f, 0.4f)]
    [InlineData(Normalize, 0f, 0f, 0.6f, 0.8f, 0.6f, 0.8f)]
    [InlineData(Normalize, 0f, 0f, 1f, 0f, 1f, 0f)]
    [InlineData(Normalize, 0f, 0f, 1.0000001f, 0f, 1f, 0f)]
    [InlineData(Normalize, 0f, 0f, 0.75f, 0.75f, 0.7071068f, 0.7071068f)] // each part inside [-1, 1], but 1.06 long
    [InlineData(Normalize, 0f, 0f, -1f, 1f, -0.70710677f, 0.70710677f)]
    [InlineData(Normalize, 0f, 0f, 3f, 4f, 0.6f, 0.8f)]
    public void Vector_MatchesTable(ProcessorKind kind, float x, float y, float valueX, float valueY, float expectedX, float expectedY) =>
        Assert.Equal(new Vector2(expectedX, expectedY), ProcessorMath.Run([InputProcessor.Unchecked(kind, x, y)], new Vector2(valueX, valueY)));

    [Fact]
    public void Normalize_NeverLongerThanOne() =>
        Gen.Select(Gen.Float[-1.5f, 1.5f], Gen.Float[-1.5f, 1.5f], Gen.Int[-10, 60]).Sample((x, y, exponent) =>
        {
            Vector2 value = new(MathF.ScaleB(x, exponent), MathF.ScaleB(y, exponent / 2));

            Vector2 result = ProcessorMath.Run([InputProcessor.Normalize()], value);

            double length = Math.Sqrt(((double)value.X * value.X) + ((double)value.Y * value.Y));
            double resultLength = Math.Sqrt(((double)result.X * result.X) + ((double)result.Y * result.Y));
            Assert.True(resultLength <= 1 + Math.ScaleB(1, -22), $"{value} -> {result}");
            Assert.True(length > 0.999 ? resultLength >= Math.Min(length, 1) - Math.ScaleB(1, -22) : result == value, $"{value} -> {result}");
        });

    // Infinity times 0, and infinity over infinity in a vector.
    [Fact]
    public void NotANumber_ReadsZero()
    {
        InputProcessor[] overflow = [InputProcessor.Scale(float.MaxValue, float.MaxValue), InputProcessor.Scale(2f, 2f)];
        var zero = InputProcessor.Scale(0f, 1f);

        Assert.Equal(float.NegativeInfinity, ProcessorMath.Run(overflow, -1f));
        Assert.Equal(0f, ProcessorMath.Run([.. overflow, zero], -1f));
        Assert.Equal(0f, ProcessorMath.Run([.. overflow, zero, InputProcessor.Deadzone(0f, 1f), InputProcessor.Normalize()], -1f));
        Assert.Equal(1f, ProcessorMath.Run([.. overflow, InputProcessor.Deadzone(0f, 1f)], 1f));
        Assert.Equal(-1f, ProcessorMath.Run([.. overflow, InputProcessor.Normalize()], -1f));
        Assert.Equal(new(float.NegativeInfinity, float.PositiveInfinity), ProcessorMath.Run(overflow, new Vector2(-1f, 1f)));
        Assert.Equal(new(0f, float.PositiveInfinity), ProcessorMath.Run([.. overflow, zero], new Vector2(1f, 1f)));
        Assert.Equal(new(float.PositiveInfinity, 0f), ProcessorMath.Run([.. overflow, InputProcessor.Scale(1f, 0f)], new Vector2(1f, 1f)));
        Assert.Equal(Vector2.Zero, ProcessorMath.Run([.. overflow, InputProcessor.Normalize()], new Vector2(1f, 0f)));
        Assert.Equal(Vector2.Zero, ProcessorMath.Run([.. overflow, InputProcessor.Deadzone(0f, 1f)], new Vector2(0f, 1f)));
    }
}
