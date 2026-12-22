using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class MaterialEnumTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // Written from docs/design/rendering2d-materials.md section 1:
        // enum MaterialKind { Custom = 0, BitmapText, SdfText },
        // enum MaterialBlend { PremultipliedAlpha = 0, Additive, Opaque } and
        // enum MaterialParameterType { Float = 0, Float2, Float4, Color, Int }.
        AssertMembers<MaterialKind>([("Custom", 0), ("BitmapText", 1), ("SdfText", 2)]);
        AssertMembers<MaterialBlend>([("PremultipliedAlpha", 0), ("Additive", 1), ("Opaque", 2)]);
        AssertMembers<MaterialParameterType>([("Float", 0), ("Float2", 1), ("Float4", 2), ("Color", 3), ("Int", 4)]);
    }

    private static void AssertMembers<T>((string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(T)));
        Assert.Equal(expected, Enum.GetValues<T>().Select(v => (v.ToString(), Convert.ToInt32(v, CultureInfo.InvariantCulture))));
    }
}
