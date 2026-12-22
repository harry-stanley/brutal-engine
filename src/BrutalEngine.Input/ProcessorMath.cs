using System;
using System.Numerics;

namespace BrutalEngine.Input;

/// <summary>What an input map's processors do to a value: a scalar, or a 2D value.</summary>
/// <remarks>
/// <para>
/// The arithmetic is IEEE single precision in the order written here, with <see cref="MathF.Sqrt"/> for a length, so equal
/// input gives equal bits everywhere. An overflow gives infinity, and the length of a very long 2D value is infinite too.
/// Only what is not a number, such as infinity times 0, is replaced: after each processor it becomes 0, so in a 2D value
/// it doesn't reach the other component.
/// </para>
/// <para>Safe to use from any thread. Allocates nothing.</para>
/// </remarks>
internal static class ProcessorMath
{
    /// <summary>Runs processors on a scalar.</summary>
    /// <param name="processors">The processors, first to last: ones a valid map has.</param>
    /// <param name="value">The value.</param>
    /// <returns>The processed value, never NaN.</returns>
    public static float Run(ReadOnlySpan<InputProcessor> processors, float value)
    {
        foreach (InputProcessor processor in processors)
        {
            value = ZeroIfNaN(processor.Kind switch
            {
                ProcessorKind.Deadzone => MathF.CopySign(PastDeadzone(MathF.Abs(value), processor), value),
                ProcessorKind.Scale => value * processor.X,
                ProcessorKind.Invert => Invert(value, processor.X),
                ProcessorKind.Normalize => Math.Clamp(value, -1f, 1f),
                _ => value,
            });
        }

        return value;
    }

    /// <summary>Runs processors on a 2D value.</summary>
    /// <param name="processors">The processors, first to last: ones a valid map has.</param>
    /// <param name="value">The value.</param>
    /// <returns>The processed value, in which no component is NaN.</returns>
    public static Vector2 Run(ReadOnlySpan<InputProcessor> processors, Vector2 value)
    {
        foreach (InputProcessor processor in processors)
        {
            float length = Length(value);
            Vector2 processed = processor.Kind switch
            {
                // Without a direction there is nothing to rescale.
                ProcessorKind.Deadzone => length == 0f ? Vector2.Zero : value / length * PastDeadzone(length, processor),
                ProcessorKind.Scale => new(value.X * processor.X, value.Y * processor.Y),
                ProcessorKind.Invert => new(Invert(value.X, processor.X), Invert(value.Y, processor.Y)),
                ProcessorKind.Normalize => length > 1f ? value / length : value,
                _ => value,
            };
            value = new(ZeroIfNaN(processed.X), ZeroIfNaN(processed.Y));
        }

        return value;
    }

    /// <summary>The length of a 2D value: its magnitude.</summary>
    /// <param name="value">The value.</param>
    /// <returns>
    /// The length, which is infinite when the square of a component overflows, and 0 when both are too small for a float.
    /// </returns>
    public static float Length(Vector2 value) => MathF.Sqrt((value.X * value.X) + (value.Y * value.Y));

    // The new magnitude, 0 to 1.
    private static float PastDeadzone(float magnitude, InputProcessor deadzone)
    {
        (float lower, float upper) = (deadzone.X, deadzone.Y);
        return magnitude < lower ? 0f : MathF.Min(1f, (magnitude - lower) / (upper - lower));
    }

    private static float Invert(float value, float argument) => argument == 1f ? -value : value;

    private static float ZeroIfNaN(float value) => float.IsNaN(value) ? 0f : value;
}
