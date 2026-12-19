namespace BrutalEngine.Input;

/// <summary>One component of a two-dimensional mouse value: its X or its Y.</summary>
/// <remarks>
/// Backed by a <see langword="byte"/>. <see cref="X"/> is <c>default(AxisComponent)</c>. The value is the code of the
/// mouse movement, wheel and position controls. The values are fixed.
/// </remarks>
public enum AxisComponent : byte
{
    /// <summary>The horizontal component (value 0), the default.</summary>
    X = 0,

    /// <summary>The vertical component (value 1).</summary>
    Y = 1,
}
