namespace BrutalEngine.Input;

/// <summary>The part of a composite binding that a control drives (<c>CompositeControl</c>).</summary>
/// <remarks>
/// <para>
/// Backed by a <see langword="byte"/>. <see cref="None"/> is <c>default(CompositePart)</c>. Each
/// <see cref="CompositeKind"/> names the parts it uses. The values are fixed: new members are only ever added, never
/// renumbered.
/// </para>
/// </remarks>
public enum CompositePart : byte
{
    /// <summary>No part (value 0), the default.</summary>
    None = 0,

    /// <summary>The negative side of a <see cref="CompositeKind.Axis1D"/> composite: its value is subtracted.</summary>
    Negative = 1,

    /// <summary>The positive side of a <see cref="CompositeKind.Axis1D"/> composite: its value is added.</summary>
    Positive = 2,

    /// <summary>Up in a <see cref="CompositeKind.Axis2D"/> composite: it moves the value towards -Y.</summary>
    Up = 3,

    /// <summary>Down in a <see cref="CompositeKind.Axis2D"/> composite: it moves the value towards +Y.</summary>
    Down = 4,

    /// <summary>Left in a <see cref="CompositeKind.Axis2D"/> composite: it moves the value towards -X.</summary>
    Left = 5,

    /// <summary>Right in a <see cref="CompositeKind.Axis2D"/> composite: it moves the value towards +X.</summary>
    Right = 6,

    /// <summary>The X component of a <see cref="CompositeKind.Vector2"/> composite.</summary>
    X = 7,

    /// <summary>The Y component of a <see cref="CompositeKind.Vector2"/> composite.</summary>
    Y = 8,
}
