using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class RenderLayerTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(62)]
    [InlineData(63)]
    public void Constructor_Edges_Accepted(int value)
    {
        RenderLayer layer = new(value);

        Assert.Equal(value, layer.Value);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(64)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Constructor_OutOfRange_Throws(int value)
    {
        // 255 and 256 also fit a byte or wrap to layer 0 when the check is skipped and the value truncated.
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() => new RenderLayer(value));

        Assert.Equal("value", exception.ParamName);
        Assert.Equal(value, exception.ActualValue);
        Assert.Contains("0 to 63", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_IsLayerZero()
    {
        RenderLayer layer = default;

        Assert.Equal(0, layer.Value);
        Assert.Equal(new RenderLayer(0), layer);
    }

    [Fact]
    public void Layout_OneByte()
    {
        FieldInfo[] fields = typeof(RenderLayer).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] actual = [.. fields.Select(f => f.FieldType.Name + " " + f.Name)];

        Assert.Equal(["Byte _value"], actual);
        Assert.Equal(1, Unsafe.SizeOf<RenderLayer>());
    }

    [Fact]
    public void Equality_AgreesWithOperatorsAndHash()
    {
        // A small domain, so equal pairs come up often, and the two ends of the range.
        Gen<RenderLayer> genLayer = Gen.OneOf(Gen.Int[0, 3], Gen.Int[60, 63]).Select(v => new RenderLayer(v));

        Gen.Select(genLayer, genLayer).Sample((a, b) =>
        {
            bool expected = a.Value == b.Value;
            Assert.Equal(expected, a.Equals(b));
            Assert.Equal(expected, a.Equals((object)b));
            Assert.Equal(expected, a == b);
            Assert.Equal(!expected, a != b);
            if (expected)
            {
                Assert.Equal(a.GetHashCode(), b.GetHashCode());
            }
        });
    }

    [Fact]
    public void Equality_DistinctValues_HashesDiffer()
    {
        // The hash is the value itself, so all 64 layers hash apart: a constant hash would still agree with Equals.
        int[] hashes = [.. Enumerable.Range(0, RenderLayer.Count).Select(v => new RenderLayer(v).GetHashCode())];

        Assert.Equal(RenderLayer.Count, hashes.Distinct().Count());
    }

    [Fact]
    public void Equals_OtherTypeOrNull_False()
    {
        RenderLayer layer = new(3);

        Assert.False(layer.Equals(null));
        Assert.False(layer.Equals((object)3));
        Assert.False(layer.Equals((object)(byte)3));
    }

    [Theory]
    [InlineData(0, "RenderLayer(0)")]
    [InlineData(3, "RenderLayer(3)")]
    [InlineData(63, "RenderLayer(63)")]
    public void ToString_Format(int value, string expected)
    {
        Assert.Equal(expected, new RenderLayer(value).ToString());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxedLayer = new RenderLayer(5);
        object boxedMaterial = new MaterialHandle(5, 2);

        // Warm-up: every measured call once, so first-use runtime work stays outside the window. A collection
        // between warm-up and the window rebuilds any cache that only a weak handle keeps.
        _ = Exercise(boxedLayer, boxedMaterial, 1);
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxedLayer, boxedMaterial, 1_000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every RenderLayer and MaterialHandle member except ToString, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxedLayer, object boxedMaterial, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            RenderLayer layer = new(i % RenderLayer.Count);
            RenderLayer other = new(5);
            checksum += layer.Value + layer.GetHashCode();
            checksum += (layer.Equals(other) ? 1 : 0) + (layer == other ? 1 : 0) + (layer != other ? 1 : 0);
            checksum += layer.Equals(boxedLayer) ? 1 : 0;

            MaterialHandle material = new((ushort)i, (ushort)(i >> 3));
            MaterialHandle otherMaterial = new(5, 2);
            checksum += material.Index + material.Generation + material.GetHashCode() + (material.IsDefault ? 1 : 0);
            checksum += (material.Equals(otherMaterial) ? 1 : 0) + (material == otherMaterial ? 1 : 0);
            checksum += (material != otherMaterial ? 1 : 0) + (material.Equals(boxedMaterial) ? 1 : 0);
        }

        return checksum;
    }
}
