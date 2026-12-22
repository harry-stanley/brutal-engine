using System;

namespace BrutalEngine.Input;

/// <summary>
/// The level of one button action and its edges since the last <see cref="ClearEdges"/>. <c>default</c> is an action that
/// was never pressed. A mutable struct for an array: change it in place, not a copy. Not thread-safe. Allocates nothing.
/// </summary>
internal struct ButtonState
{
    /// <summary>The value last given to <see cref="Update"/>.</summary>
    public float Magnitude { get; private set; }

    /// <summary>Whether <see cref="Magnitude"/> reached the threshold.</summary>
    public bool IsPressed { get; private set; }

    /// <summary>Whether there was a change from pressed to not pressed.</summary>
    public bool WasReleased { get; private set; }

    /// <summary>
    /// The number of changes from not pressed to pressed, and of the presses added to them. Stops at
    /// <see cref="int.MaxValue"/>.
    /// </summary>
    public int PressCount { get; set; }

    /// <summary>Takes the action's new value, and notes the edge when that presses or releases it.</summary>
    /// <param name="magnitude">The value.</param>
    /// <param name="threshold">The smallest value that counts as pressed.</param>
    public void Update(float magnitude, float threshold)
    {
        bool isPressed = magnitude >= threshold;
        if (isPressed && !IsPressed)
        {
            AddPresses(1);
        }

        WasReleased |= IsPressed && !isPressed;
        IsPressed = isPressed;
        Magnitude = magnitude;
    }

    /// <summary>
    /// Notes the edges of a value that comes and goes at once, any number of times. The level stays as it is, and there is no
    /// edge when the action is pressed already or the value doesn't press it.
    /// </summary>
    /// <param name="magnitude">The action's value while it is there.</param>
    /// <param name="threshold">The smallest value that counts as pressed.</param>
    /// <param name="count">How often it comes and goes.</param>
    public void Pulse(float magnitude, float threshold, int count)
    {
        if (!IsPressed && magnitude >= threshold)
        {
            AddPresses(count);
            WasReleased = true;
        }
    }

    /// <summary>Adds presses without a change of the level.</summary>
    /// <param name="count">The number of presses.</param>
    public void AddPresses(int count) => PressCount = (int)Math.Min((long)PressCount + count, int.MaxValue);

    /// <summary>Adds the edges of another state to this one's, and keeps the level.</summary>
    /// <param name="other">The other state. Not changed.</param>
    public void AddEdgesOf(in ButtonState other)
    {
        AddPresses(other.PressCount);
        WasReleased |= other.WasReleased;
    }

    /// <summary>Forgets the edges and keeps the level.</summary>
    public void ClearEdges()
    {
        PressCount = 0;
        WasReleased = false;
    }
}
