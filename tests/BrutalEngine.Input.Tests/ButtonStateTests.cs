using System;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ButtonStateTests
{
    [Fact]
    public void Update_PressedFromTheThresholdOn()
    {
        ButtonState state = default;

        state.Update(MathF.BitDecrement(0.75f), 0.75f);
        Assert.Equal((false, 0, false), (state.IsPressed, state.PressCount, state.WasReleased));
        Assert.Equal(MathF.BitDecrement(0.75f), state.Magnitude);

        state.Update(0.75f, 0.75f);
        Assert.Equal((true, 1, false, 0.75f), (state.IsPressed, state.PressCount, state.WasReleased, state.Magnitude));

        state.Update(1f, 0.75f);
        Assert.Equal((true, 1, false, 1f), (state.IsPressed, state.PressCount, state.WasReleased, state.Magnitude));

        state.Update(0.5f, 0.75f);
        Assert.Equal((false, 1, true, 0.5f), (state.IsPressed, state.PressCount, state.WasReleased, state.Magnitude));
    }

    [Fact]
    public void ClearEdges_KeepsTheLevel()
    {
        ButtonState state = default;
        state.Update(1f, 0.5f);
        state.Update(0f, 0.5f);
        state.Update(0.6f, 0.5f);

        state.ClearEdges();

        Assert.Equal((true, 0, false, 0.6f), (state.IsPressed, state.PressCount, state.WasReleased, state.Magnitude));
    }

    [Fact]
    public void PressCount_StopsAtItsMaximum()
    {
        ButtonState state = new() { PressCount = int.MaxValue - 1 };

        for (int i = 0; i < 3; i++)
        {
            state.Update(1f, 0.5f);
            state.Update(0f, 0.5f);
            Assert.Equal(int.MaxValue, state.PressCount);
        }
    }
}
