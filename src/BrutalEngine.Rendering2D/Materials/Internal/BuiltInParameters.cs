using System;

namespace BrutalEngine.Rendering2D.Materials.Internal;

/// <summary>
/// The parameters of the built-in text materials (docs/design/rendering2d-materials.md, section 1, "Typed parameter
/// blocks").
/// </summary>
internal static class BuiltInParameters
{
    private static readonly MaterialParameter2D[] _bitmapText =
    [
        Declare("shadowOffset", MaterialParameterType.Float2, -64f, 64f),
        Declare("shadowColor", MaterialParameterType.Color, 0f, 1f),
    ];

    private static readonly MaterialParameter2D[] _sdfText =
    [
        Declare("softness", MaterialParameterType.Float, 0f, 0.25f),
        Declare("dilate", MaterialParameterType.Float, -0.1f, 0.1f),
        Declare("outlineWidth", MaterialParameterType.Float, 0f, 0.25f),
        Declare("outlineColor", MaterialParameterType.Color, 0f, 1f),
        Declare("shadowOffset", MaterialParameterType.Float2, -1f, 1f),
        Declare("shadowSoftness", MaterialParameterType.Float, 0f, 0.25f),
        Declare("shadowColor", MaterialParameterType.Color, 0f, 1f),
    ];

    /// <summary>The parameters a kind has, in the order of their slots.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>Each with its type, its range and its default value, 0. Empty for a custom material, which has its own.</returns>
    internal static ReadOnlySpan<MaterialParameter2D> Of(MaterialKind kind) => kind switch
    {
        MaterialKind.BitmapText => _bitmapText,
        MaterialKind.SdfText => _sdfText,
        _ => default,
    };

    private static MaterialParameter2D Declare(string name, MaterialParameterType type, float min, float max) =>
        new() { Name = name, Type = type, Min = min, Max = max };
}
