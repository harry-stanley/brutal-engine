namespace BrutalEngine.Input;

/// <summary>The kind of processor that changes a binding's or an action's value after it is read.</summary>
/// <remarks>
/// <para>
/// Backed by a <see langword="byte"/>. <see cref="None"/> is <c>default(ProcessorKind)</c>. The values are fixed: new
/// members are only ever added, never renumbered.
/// </para>
/// </remarks>
public enum ProcessorKind : byte
{
    /// <summary>No processor (value 0), the default.</summary>
    None = 0,

    /// <summary>
    /// A dead zone between a lower and an upper bound: magnitudes below the lower bound read 0, and the rest is
    /// rescaled so the upper bound reads 1. On a 2D value it is radial: the length is rescaled and the direction kept.
    /// </summary>
    Deadzone = 1,

    /// <summary>Multiplies a value by a factor, or each component of a 2D value by its own factor.</summary>
    Scale = 2,

    /// <summary>
    /// Negates a scalar when the processor's <see cref="InputProcessor.X"/> argument is 1, and each component of a 2D
    /// value whose argument (<see cref="InputProcessor.X"/> or <see cref="InputProcessor.Y"/>) is 1; an argument of 0
    /// keeps its part unchanged.
    /// </summary>
    Invert = 3,

    /// <summary>
    /// Clamps a value to [-1, 1]; scales a 2D value longer than 1 to length 1 and keeps a shorter one unchanged.
    /// </summary>
    Normalize = 4,
}
