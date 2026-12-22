using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Materials;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Materials;

public sealed class MaterialValueTests
{
    [Fact]
    public void Defaults_AndEquality()
    {
        MaterialParameter2D noParameter = default;
        Assert.Equal(string.Empty, noParameter.Name);
        Assert.Equal((MaterialParameterType.Float, Vector4.Zero, 0f, 0f), (noParameter.Type, noParameter.Value, noParameter.Min, noParameter.Max));
        AssertSame(noParameter, new MaterialParameter2D { Name = string.Empty });

        // 0 and -0 are equal, and so are two NaNs.
        AssertSame(Parameter() with { Value = Vector4.Zero, Min = 0f }, Parameter() with { Value = -Vector4.Zero, Min = -0f });
        MaterialParameter2D notNumbers = Parameter() with { Value = new Vector4(float.NaN), Min = float.NaN, Max = float.NaN };
        AssertSame(notNumbers, notNumbers);

        MaterialParameter2D parameter = Parameter();
        AssertSame(parameter, Parameter());
        MaterialParameter2D[] changedParameters =
        [
            parameter with { Name = "Tint" },
            parameter with { Type = MaterialParameterType.Color },
            parameter with { Value = parameter.Value with { W = 9f } },
            parameter with { Min = 9f },
            parameter with { Max = 9f },
        ];
        Assert.All(changedParameters, other => Assert.True(parameter != other));

        MaterialTextureEntry noTexture = default;
        Assert.Equal((string.Empty, string.Empty), (noTexture.Name, noTexture.Path));
        Assert.True(noTexture.Id.IsNone);
        Assert.True(noTexture.View.IsNull);
        AssertSame(noTexture, new MaterialTextureEntry { Name = string.Empty, Path = string.Empty });

        MaterialTextureEntry texture = Texture();
        AssertSame(texture, Texture());
        MaterialTextureEntry[] changedTextures =
        [
            texture with { Name = "Noise" },
            texture with { Path = "textures/Noise.png" },
            texture with { Id = default },
            texture with { View = default },
        ];
        Assert.All(changedTextures, other => Assert.True(texture != other));
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxedParameter = Parameter();
        object boxedTexture = Texture();

        // Warm-up: every measured call once, so first-use runtime work stays outside the window.
        _ = Exercise(boxedParameter, boxedTexture, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        float checksum = Exercise(boxedParameter, boxedTexture, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0f, checksum);
    }

    private static MaterialParameter2D Parameter() => new()
    {
        Name = "tint",
        Type = MaterialParameterType.Float4,
        Value = new Vector4(0.25f, 0.5f, 0.75f, 1f),
        Min = -1f,
        Max = 2f,
    };

    private static MaterialTextureEntry Texture() => new()
    {
        Name = "noise",
        Path = "textures/noise.png",
        Id = AssetId.FromGuid(new Guid("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d")),
        View = Unsafe.BitCast<ulong, TextureViewHandle>(0x0000_0007_0000_0009ul),
    };

    private static void AssertSame<T>(T left, T right)
        where T : struct, IEquatable<T>
    {
        Assert.True(left.Equals(right));
        Assert.True(left.Equals((object)right));
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
    }

    // Builds each value, then calls every getter and equality member, folding each result into the checksum. ToString
    // is the one member here documented as allocating.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(object boxedParameter, object boxedTexture, int rounds)
    {
        float checksum = 0f;
        for (int i = 0; i < rounds; i++)
        {
            MaterialParameter2D parameter = Parameter() with { Min = -i };
            MaterialParameter2D none = default;
            checksum += parameter.Name.Length + none.Name.Length + (int)parameter.Type + parameter.Value.X + parameter.Min + parameter.Max;
            checksum += (parameter.Equals(Parameter()) ? 1 : 0) + (parameter == none ? 1 : 0) + (parameter != none ? 1 : 0);
            checksum += (parameter.Equals(boxedParameter) ? 1 : 0) + (parameter.GetHashCode() & 0xFF);

            MaterialTextureEntry texture = Texture() with { View = default };
            MaterialTextureEntry noTexture = default;
            checksum += texture.Name.Length + texture.Path.Length + noTexture.Name.Length + noTexture.Path.Length;
            checksum += (texture.Id.IsNone ? 1 : 0) + (texture.View.IsNull ? 1 : 0) + (texture.Equals(Texture()) ? 1 : 0);
            checksum += (texture == noTexture ? 1 : 0) + (texture != noTexture ? 1 : 0);
            checksum += (texture.Equals(boxedTexture) ? 1 : 0) + (texture.GetHashCode() & 0xFF);
        }

        return checksum;
    }
}
