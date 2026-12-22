using System.Diagnostics.CodeAnalysis;

namespace BrutalEngine.Rendering2D.Materials;

/// <summary>
/// The type of a 2D material's parameter: how many components of the parameter's value it uses, and what they mean
/// (docs/design/rendering2d-materials.md, section 1, "Parameters").
/// </summary>
/// <remarks>
/// <see cref="Float"/> is <c>default(MaterialParameterType)</c>. The values are part of the cooked material format: new
/// members are only ever added, never renumbered.
/// </remarks>
public enum MaterialParameterType
{
    /// <summary>The default (value 0): one number, in x.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "The design note's name, which is the shader's: it names the value's type.")]
    Float = 0,

    /// <summary>Two numbers, in x and y.</summary>
    Float2 = 1,

    /// <summary>Four numbers.</summary>
    Float4 = 2,

    /// <summary>A colour: red, green, blue and alpha in x, y, z and w, each from 0 to 1.</summary>
    Color = 3,

    /// <summary>One whole number from -16,777,216 to 16,777,216, in x.</summary>
    [SuppressMessage(
        "Naming",
        "CA1720:Identifier contains type name",
        Justification = "The design note's name, which is the shader's: it names the value's type.")]
    Int = 4,
}
