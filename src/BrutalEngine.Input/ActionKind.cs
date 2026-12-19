namespace BrutalEngine.Input;

/// <summary>The kind of value an action produces: a button, a 1D axis or a 2D axis.</summary>
/// <remarks>
/// <para>
/// Every action id (<c>ActionId</c>) carries its action's kind. Backed by a <see langword="byte"/>, so an id stays 8 bytes.
/// <see cref="Button"/> is <c>default(ActionKind)</c>.
/// </para>
/// <para>The values are fixed: new members are only ever added, never renumbered.</para>
/// </remarks>
public enum ActionKind : byte
{
    /// <summary>A button (value 0), the default: pressed or not.</summary>
    Button = 0,

    /// <summary>A one-dimensional axis: one value along a line.</summary>
    Axis1D = 1,

    /// <summary>A two-dimensional axis: a value in the plane.</summary>
    Axis2D = 2,
}
