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

    /// <summary>The number of changes from not pressed to pressed. Stops at <see cref="int.MaxValue"/>.</summary>
    public int PressCount { get; set; }

    /// <summary>Takes the action's new value, and notes the edge when that presses or releases it.</summary>
    /// <param name="magnitude">The value.</param>
    /// <param name="threshold">The smallest value that counts as pressed.</param>
    public void Update(float magnitude, float threshold)
    {
        bool isPressed = magnitude >= threshold;
        if (isPressed && !IsPressed && PressCount < int.MaxValue)
        {
            PressCount++;
        }

        WasReleased |= IsPressed && !isPressed;
        IsPressed = isPressed;
        Magnitude = magnitude;
    }

    /// <summary>Forgets the edges and keeps the level: the start of a frame.</summary>
    public void ClearEdges()
    {
        PressCount = 0;
        WasReleased = false;
    }
}
