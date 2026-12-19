using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class RenderEnumTests
{
    [Fact]
    public void LayerSortMode_Values_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 1: enum LayerSortMode { Batched = 0, Submission, YSort }.
        AssertMembers<LayerSortMode>(typeof(int), [("Batched", 0), ("Submission", 1), ("YSort", 2)]);
        Assert.False(Attribute.IsDefined(typeof(LayerSortMode), typeof(FlagsAttribute)));
    }

    [Fact]
    public void SpriteFlags_Values_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 1:
        // [Flags] enum SpriteFlags : byte { None = 0, FlipX = 1, FlipY = 2 }.
        AssertMembers<SpriteFlags>(typeof(byte), [("None", 0), ("FlipX", 1), ("FlipY", 2)]);
        Assert.True(Attribute.IsDefined(typeof(SpriteFlags), typeof(FlagsAttribute)));
        Assert.Equal(1, Unsafe.SizeOf<SpriteFlags>());
    }

    [Fact]
    public void CameraScaling_Values_MatchTheNote()
    {
        // Written from docs/design/rendering2d.md section 2:
        // enum CameraScaling { Screen = 0, HdLetterbox, HdCrop, HdExpand, PixelPerfect }.
        AssertMembers<CameraScaling>(
            typeof(int),
            [("Screen", 0), ("HdLetterbox", 1), ("HdCrop", 2), ("HdExpand", 3), ("PixelPerfect", 4)]);
        Assert.False(Attribute.IsDefined(typeof(CameraScaling), typeof(FlagsAttribute)));
        Assert.Equal(CameraScaling.Screen, default);
    }

    private static void AssertMembers<T>(Type underlying, (string Name, int Value)[] expected)
        where T : struct, Enum
    {
        Assert.Equal(underlying, Enum.GetUnderlyingType(typeof(T)));
        T[] values = Enum.GetValues<T>();
        var actual = new (string, int)[values.Length];
        for (int i = 0; i < values.Length; i++)
        {
            actual[i] = (values[i].ToString(), Convert.ToInt32(values[i], CultureInfo.InvariantCulture));
        }

        Assert.Equal(expected, actual);
    }
}
