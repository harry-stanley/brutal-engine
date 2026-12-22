using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;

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
/// does, so 0 equals -0 and NaN equals NaN. An immutable value: every member is safe to call from any thread. No public
/// member allocates except the compiler-generated <c>ToString</c>.
/// </para>
/// </remarks>
public readonly record struct MaterialParameter2D
{
    private const int MaxNameLength = 64;

    // 2^24. Past it, a float no longer holds every whole number.
    private const float MaxInt = 16_777_216f;

    private const string ComponentNames = "xyzw";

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

    /// <summary>Returns how many components of a <see cref="Value"/> a type uses, counted from x.</summary>
    /// <param name="type">The type.</param>
    /// <returns>1, 2 or 4. Allocates nothing.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> isn't a defined type.</exception>
    internal static int ComponentCount(MaterialParameterType type) => type switch
    {
        MaterialParameterType.Float or MaterialParameterType.Int => 1,
        MaterialParameterType.Float2 => 2,
        MaterialParameterType.Float4 or MaterialParameterType.Color => 4,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "The type isn't a defined MaterialParameterType."),
    };

    /// <summary>
    /// Checks the rules the properties give, in this order: the name; the type; the limits, which must be finite, in
    /// order and what the type allows; and the components of the value from x to w, the used ones before the others.
    /// </summary>
    /// <param name="problem">
    /// The first broken rule, or <see langword="null"/> when there is none: a sentence that starts with the parameter's
    /// name and doesn't depend on the culture. A name that breaks its own rule can come from a file, so only its first 64
    /// characters are shown, with everything but printable ASCII written as <c>\uXXXX</c>.
    /// </param>
    /// <returns><see langword="true"/> when the parameter breaks no rule.</returns>
    /// <remarks>Allocates nothing when it returns <see langword="true"/>. Safe to call from any thread.</remarks>
    internal bool TryValidate([NotNullWhen(false)] out string? problem)
    {
        problem = NameProblem() ?? TypeProblem() ?? LimitsProblem() ?? ValueProblem();
        return problem is null;
    }

    private static bool IsInt(float value) => float.IsInteger(value) && MathF.Abs(value) <= MaxInt;

    private string? NameProblem()
    {
        bool valid = Name.Length is > 0 and <= MaxNameLength;
        for (int i = 0; valid && i < Name.Length; i++)
        {
            valid = char.IsAsciiLetterOrDigit(Name[i]) || Name[i] == '_';
        }

        return valid ? null : $"{PrintableName()}: the name must be 1 to 64 ASCII letters, digits or underscores.";
    }

    private string? TypeProblem() => Type is >= MaterialParameterType.Float and <= MaterialParameterType.Int
        ? null
        : string.Create(CultureInfo.InvariantCulture, $"{Name}: {(int)Type} is not a defined MaterialParameterType.");

    private string? LimitsProblem()
    {
        string? rule = null;
        if (!float.IsFinite(Min) || !float.IsFinite(Max))
        {
            rule = "both must be finite";
        }
        else if (Min > Max)
        {
            rule = "Min must not be above Max";
        }
        else if (Type == MaterialParameterType.Color && (Min != 0f || Max != 1f))
        {
            rule = "a Color's are 0 and 1";
        }
        else if (Type == MaterialParameterType.Int && !(IsInt(Min) && IsInt(Max)))
        {
            rule = "an Int's must be whole numbers from -16777216 to 16777216";
        }

        return rule is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{Name}: Min is {Min} and Max is {Max}, but {rule}.");
    }

    // Needs a defined type and valid limits.
    private string? ValueProblem()
    {
        int used = ComponentCount(Type);
        for (int i = 0; i < ComponentNames.Length; i++)
        {
            float component = Value[i];
            string? rule = null;
            if (i >= used)
            {
                rule = component == 0f ? null : $"must be 0, because the type {Type} doesn't use it";
            }
            else if (!(component >= Min && component <= Max))
            {
                // NaN and the infinities end here too: the limits are finite.
                rule = string.Create(CultureInfo.InvariantCulture, $"must be from {Min} to {Max}");
            }
            else if (Type == MaterialParameterType.Int && !float.IsInteger(component))
            {
                rule = "must be a whole number";
            }

            if (rule is not null)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{Name}: {ComponentNames[i]} is {component}, but {rule}.");
            }
        }

        return null;
    }

    private string PrintableName()
    {
        if (Name.Length == 0)
        {
            return "(no name)";
        }

        StringBuilder printable = new();
        foreach (char c in Name.AsSpan(0, Math.Min(Name.Length, MaxNameLength)))
        {
            _ = c is >= ' ' and <= '~'
                ? printable.Append(c)
                : printable.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
        }

        return Name.Length > MaxNameLength ? printable.Append("...").ToString() : printable.ToString();
    }
}
