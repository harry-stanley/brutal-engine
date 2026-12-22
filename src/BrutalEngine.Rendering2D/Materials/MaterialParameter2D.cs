using System;
using System.Numerics;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// A named value of a 2D material, with its type and the range it stays in (docs/design/rendering2d-materials.md,
/// section 1, "Parameters").
/// </summary>
/// <remarks>
/// <para>
/// This type checks nothing and stores every value as given. What the properties say a value must be is a rule for the
/// code that makes a material from it; nothing makes materials yet.
/// </para>
/// <para>
/// <c>default(MaterialParameter2D)</c> is a <see cref="MaterialParameterType.Float"/> of 0 in the range 0 to 0, with an
/// empty <see cref="Name"/>, so it isn't a valid parameter.
/// </para>
/// <para>
/// Equality compares every property: the name case-sensitively, and the numbers as <see cref="float.Equals(float)"/>
/// does, so 0 equals -0 and NaN equals NaN. An immutable value: every member is safe to call from any thread. No member
/// allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct MaterialParameter2D
{
    private readonly string? _name;

    /// <summary>Gets the name code and tools find the parameter by.</summary>
    /// <value>
    /// Must be 1 to 64 characters, each an ASCII letter, a digit or an underscore. Empty for
    /// <c>default(MaterialParameter2D)</c>, never <see langword="null"/>.
    /// </value>
    public string Name
    {
        get => _name ?? string.Empty;
        init => _name = value;
    }

    /// <summary>Gets the parameter's type, which says how <see cref="Value"/> is read.</summary>
    /// <value><see cref="MaterialParameterType.Float"/> by default.</value>
    public MaterialParameterType Type { get; init; }

    /// <summary>Gets the parameter's value, in the components its <see cref="Type"/> uses.</summary>
    /// <value>
    /// <para>
    /// <see cref="MaterialParameterType.Float"/>: a number in x. <see cref="MaterialParameterType.Float2"/>: two numbers
    /// in x and y. <see cref="MaterialParameterType.Float4"/>: four numbers.
    /// <see cref="MaterialParameterType.Color"/>: red, green, blue and alpha in x, y, z and w, as an sRGB colour with
    /// straight alpha. <see cref="MaterialParameterType.Int"/>: a whole number in x.
    /// </para>
    /// <para>
    /// Each used component must be finite and from <see cref="Min"/> to <see cref="Max"/>, both included. The other
    /// components must be 0, so that equal parameters compare equal.
    /// </para>
    /// </value>
    public Vector4 Value { get; init; }

    /// <summary>Gets the smallest number each used component of <see cref="Value"/> may be.</summary>
    /// <value>
    /// Must be finite and at most <see cref="Max"/>; when both are the same, the value is fixed. 0 for a
    /// <see cref="MaterialParameterType.Color"/>. For an <see cref="MaterialParameterType.Int"/>, a whole number from
    /// -16,777,216, the range in which a <see langword="float"/> holds every whole number.
    /// </value>
    public float Min { get; init; }

    /// <summary>Gets the largest number each used component of <see cref="Value"/> may be.</summary>
    /// <value>
    /// Must be finite and at least <see cref="Min"/>. 1 for a <see cref="MaterialParameterType.Color"/>. For an
    /// <see cref="MaterialParameterType.Int"/>, a whole number up to 16,777,216.
    /// </value>
    public float Max { get; init; }

    /// <summary>Compares two parameters by every property.</summary>
    /// <param name="other">The parameter to compare with.</param>
    /// <returns><see langword="true"/> when every property is equal; an unset name equals an empty one.</returns>
    public bool Equals(MaterialParameter2D other) =>
        string.Equals(Name, other.Name, StringComparison.Ordinal)
        && Type == other.Type
        && Value.Equals(other.Value)
        && Min.Equals(other.Min)
        && Max.Equals(other.Max);

    /// <summary>Returns a hash code that agrees with <see cref="Equals(MaterialParameter2D)"/>.</summary>
    /// <returns>The hash code. It can differ between runs of the program.</returns>
    public override int GetHashCode() => HashCode.Combine(Name, (int)Type, Value, Min, Max);
}
