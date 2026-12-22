using System;

namespace BrutalEngine.Input;

/// <summary>
/// One processor in a binding's or an action's processor list: its <see cref="Kind"/> and its two arguments,
/// <see cref="X"/> and <see cref="Y"/>.
/// </summary>
/// <remarks>
/// <para>What the arguments mean depends on the kind:</para>
/// <list type="bullet">
/// <item><description><see cref="ProcessorKind.Deadzone"/>: <see cref="X"/> is the lower bound, <see cref="Y"/> the upper bound.</description></item>
/// <item><description><see cref="ProcessorKind.Scale"/>: <see cref="X"/> is the factor for a scalar and for a 2D value's X, <see cref="Y"/> the factor for a 2D value's Y.</description></item>
/// <item><description>
/// <see cref="ProcessorKind.Invert"/>: <see cref="X"/> is 1 to negate a scalar or a 2D value's X and 0 to keep it;
/// <see cref="Y"/> is the same for a 2D value's Y.
/// </description></item>
/// <item><description><see cref="ProcessorKind.Normalize"/>: no arguments; both are 0.</description></item>
/// </list>
/// <para>
/// Only the factories (<see cref="Deadzone"/>, <see cref="Scale"/>, <see cref="Invert"/> and <see cref="Normalize"/>)
/// make a processor other than <c>default(InputProcessor)</c>, whose kind is <see cref="ProcessorKind.None"/> and whose
/// arguments are 0. That processor does nothing, and an input map created with it fails, so a processor list never
/// holds one by accident.
/// </para>
/// <para>
/// Equality compares the kind and both arguments. Immutable and safe to use from any thread. No member allocates, except
/// <c>ToString</c>; a factory that throws allocates its exception.
/// </para>
/// </remarks>
public readonly record struct InputProcessor
{
    private readonly float _x;
    private readonly float _y;
    private readonly ProcessorKind _kind;

    private InputProcessor(ProcessorKind kind, float x, float y)
    {
        _kind = kind;
        _x = x;
        _y = y;
    }

    /// <summary>The kind of processor. <see cref="ProcessorKind.None"/> for <c>default(InputProcessor)</c>.</summary>
    public ProcessorKind Kind => _kind;

    /// <summary>
    /// The first argument: a dead zone's lower bound, the scale factor for a scalar and for X, or 1 when an invert
    /// negates a scalar and X (0 when it doesn't). <c>0</c> for <see cref="ProcessorKind.Normalize"/> and the default.
    /// </summary>
    public float X => _x;

    /// <summary>
    /// The second argument: a dead zone's upper bound, the scale factor for Y, or 1 when an invert negates Y (0 when it
    /// doesn't). <c>0</c> for <see cref="ProcessorKind.Normalize"/> and the default.
    /// </summary>
    public float Y => _y;

    /// <summary>
    /// Returns a dead zone: magnitudes below <paramref name="lower"/> read 0, and the rest is rescaled so that
    /// <paramref name="upper"/> and above read 1.
    /// </summary>
    /// <param name="lower">The lower bound, stored as <see cref="X"/>: at least 0 and below 1.</param>
    /// <param name="upper">The upper bound, stored as <see cref="Y"/>: above <paramref name="lower"/> and at most 1.</param>
    /// <returns>A <see cref="ProcessorKind.Deadzone"/> processor.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="lower"/> is NaN, below 0 or at least 1 (checked first); or <paramref name="upper"/> is NaN, at most
    /// <paramref name="lower"/> or above 1.
    /// </exception>
    public static InputProcessor Deadzone(float lower, float upper)
    {
        // Written so that NaN fails each check: every comparison with NaN is false.
        if (!(lower >= 0f && lower < 1f))
        {
            throw new ArgumentOutOfRangeException(nameof(lower), lower, "The lower bound must be at least 0 and below 1.");
        }

        if (!(upper > lower && upper <= 1f))
        {
            throw new ArgumentOutOfRangeException(
                nameof(upper), upper, "The upper bound must be above the lower bound and at most 1.");
        }

        return new(ProcessorKind.Deadzone, lower, upper);
    }

    /// <summary>Returns a processor that multiplies a scalar by <paramref name="x"/>, and a 2D value by both factors.</summary>
    /// <param name="x">The factor for a scalar and for a 2D value's X, stored as <see cref="X"/>. Any finite value.</param>
    /// <param name="y">The factor for a 2D value's Y, stored as <see cref="Y"/>. Any finite value.</param>
    /// <returns>A <see cref="ProcessorKind.Scale"/> processor.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="x"/> is NaN or infinite (checked first), or <paramref name="y"/> is.
    /// </exception>
    public static InputProcessor Scale(float x, float y)
    {
        if (!float.IsFinite(x))
        {
            throw new ArgumentOutOfRangeException(nameof(x), x, "The x factor must be finite.");
        }

        if (!float.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(y), y, "The y factor must be finite.");
        }

        return new(ProcessorKind.Scale, x, y);
    }

    /// <summary>Returns a processor that negates the chosen parts of a value.</summary>
    /// <param name="x">
    /// <see langword="true"/> to negate a scalar and a 2D value's X: stored as <see cref="X"/>, 1 for
    /// <see langword="true"/> and 0 for <see langword="false"/>.
    /// </param>
    /// <param name="y">
    /// <see langword="true"/> to negate a 2D value's Y: stored as <see cref="Y"/>, 1 or 0 in the same way.
    /// </param>
    /// <returns>A <see cref="ProcessorKind.Invert"/> processor.</returns>
    public static InputProcessor Invert(bool x, bool y) => new(ProcessorKind.Invert, x ? 1f : 0f, y ? 1f : 0f);

    /// <summary>
    /// Returns a processor that clamps a scalar to [-1, 1] and scales a 2D value longer than 1 to length 1.
    /// </summary>
    /// <returns>A <see cref="ProcessorKind.Normalize"/> processor, with both arguments 0.</returns>
    public static InputProcessor Normalize() => new(ProcessorKind.Normalize, 0f, 0f);

    /// <summary>
    /// Returns a processor with arguments no factory has checked, as a file holds them. Only for a definition on its way
    /// into <see cref="InputMap.Create"/>, whose rules refuse what no factory makes.
    /// </summary>
    /// <param name="kind">The kind of processor.</param>
    /// <param name="x">The first argument, stored as <see cref="X"/>.</param>
    /// <param name="y">The second argument, stored as <see cref="Y"/>.</param>
    /// <returns>The processor.</returns>
    internal static InputProcessor Unchecked(ProcessorKind kind, float x, float y) => new(kind, x, y);
}
