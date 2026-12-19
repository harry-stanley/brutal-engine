namespace BrutalEngine.Input;

/// <summary>
/// The kind of composite a binding is: how the values of its parts (<c>CompositeControl</c>) combine into one
/// value, or <see cref="None"/> for a simple binding of one control.
/// </summary>
/// <remarks>
/// <para>
/// Backed by a <see langword="byte"/>. <see cref="None"/> is <c>default(CompositeKind)</c>. Every 2D value uses window
/// coordinates' directions, +X right and +Y down. The values are fixed: new members are only ever added, never
/// renumbered.
/// </para>
/// </remarks>
public enum CompositeKind : byte
{
    /// <summary>No composite (value 0), the default: a simple binding, whose value is its one control's.</summary>
    None = 0,

    /// <summary>
    /// A 1D axis made of two button-like parts, <see cref="CompositePart.Negative"/> and
    /// <see cref="CompositePart.Positive"/>. Its value is <c>Positive - Negative</c>, a scalar.
    /// </summary>
    Axis1D = 1,

    /// <summary>
    /// A 2D axis made of four button-like parts, <see cref="CompositePart.Up"/>, <see cref="CompositePart.Down"/>,
    /// <see cref="CompositePart.Left"/> and <see cref="CompositePart.Right"/>. Its value is
    /// <c>(Right - Left, Down - Up)</c>: +Y is down, as in window coordinates.
    /// </summary>
    Axis2D = 2,

    /// <summary>
    /// A 2D value made of two parts, <see cref="CompositePart.X"/> and <see cref="CompositePart.Y"/>, both analog or
    /// both delta controls, not mixed. Its value is <c>(X, Y)</c>.
    /// </summary>
    Vector2 = 3,
}
