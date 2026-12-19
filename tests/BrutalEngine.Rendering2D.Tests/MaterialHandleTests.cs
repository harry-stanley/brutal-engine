using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using CsCheck;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests;

public sealed class MaterialHandleTests
{
    [Fact]
    public void Layout_FourBytesOneField()
    {
        FieldInfo[] fields = typeof(MaterialHandle).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] actual = [.. fields.Select(f => f.FieldType.Name + " " + f.Name)];

        Assert.Equal(["UInt32 _value"], actual);
        Assert.Equal(4, Unsafe.SizeOf<MaterialHandle>());
    }

    [Theory]
    // Raw values written by hand from the layout (generation in bits 16-31, index in bits 0-15):
    //   index 0x1234, generation 0xABCD -> 0xABCD_1234
    //   index 0x0001, generation 0x0000 -> 0x0000_0001
    //   index 0x0000, generation 0x0001 -> 0x0001_0000
    //   index 0xFFFF, generation 0x8000 -> 0x8000_FFFF
    //   index 0x8000, generation 0xFFFF -> 0xFFFF_8000
    [InlineData((ushort)0x1234, (ushort)0xABCD, 0xABCD_1234u)]
    [InlineData((ushort)0x0001, (ushort)0x0000, 0x0000_0001u)]
    [InlineData((ushort)0x0000, (ushort)0x0001, 0x0001_0000u)]
    [InlineData((ushort)0xFFFF, (ushort)0x8000, 0x8000_FFFFu)]
    [InlineData((ushort)0x8000, (ushort)0xFFFF, 0xFFFF_8000u)]
    public void IndexAndGeneration_BitPositions(ushort index, ushort generation, uint raw)
    {
        MaterialHandle handle = new(index, generation);

        // Constructor to raw value, and raw value back to the getters.
        Assert.Equal(raw, Unsafe.BitCast<MaterialHandle, uint>(handle));
        MaterialHandle fromRaw = Unsafe.BitCast<uint, MaterialHandle>(raw);
        Assert.Equal(index, fromRaw.Index);
        Assert.Equal(generation, fromRaw.Generation);
    }

    [Theory]
    [InlineData((ushort)0, (ushort)0, true)]
    [InlineData((ushort)0, (ushort)1, false)]
    [InlineData((ushort)1, (ushort)0, false)]
    [InlineData((ushort)0, (ushort)0x8000, false)]
    [InlineData((ushort)0x8000, (ushort)0, false)]
    [InlineData((ushort)65535, (ushort)65535, false)]
    public void IsDefault_OnlyForDefault(ushort index, ushort generation, bool expected)
    {
        MaterialHandle handle = new(index, generation);

        Assert.Equal(expected, handle.IsDefault);
        Assert.Equal(expected, handle == default);
    }

    [Fact]
    public void Default_IsDefault_IndexAndGenerationZero()
    {
        MaterialHandle handle = default;

        Assert.True(handle.IsDefault);
        Assert.Equal(0, handle.Index);
        Assert.Equal(0, handle.Generation);
    }

    [Fact]
    public void Equality_AgreesWithOperatorsAndHash()
    {
        // Small domains, so equal pairs and pairs differing in one half both come up often, plus the top values.
        var part = Gen.OneOf(Gen.UShort[0, 2], Gen.UShort[65534, 65535]);
        Gen<MaterialHandle> genHandle = Gen.Select(part, part).Select((index, generation) => new MaterialHandle(index, generation));

        Gen.Select(genHandle, genHandle).Sample((a, b) =>
        {
            bool expected = a.Index == b.Index && a.Generation == b.Generation;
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
    public void Equality_SwappedHalves_NotEqual()
    {
        // Index and generation swapped: the same two numbers in the other halves are a different handle.
        MaterialHandle handle = new(3, 1);
        MaterialHandle swapped = new(1, 3);

        Assert.False(handle.Equals(swapped));
        Assert.True(handle != swapped);
        Assert.NotEqual(handle.GetHashCode(), swapped.GetHashCode());
    }

    [Fact]
    public void Equals_OtherTypeOrNull_False()
    {
        MaterialHandle handle = new(3, 1);

        Assert.False(handle.Equals(null));
        Assert.False(handle.Equals((object)0x0001_0003u));
        Assert.False(handle.Equals((object)(ushort)3));
    }

    [Theory]
    [InlineData((ushort)0, (ushort)0, "MaterialHandle(default)")]
    [InlineData((ushort)3, (ushort)1, "MaterialHandle(3:1)")]
    [InlineData((ushort)0, (ushort)7, "MaterialHandle(0:7)")]
    [InlineData((ushort)9, (ushort)0, "MaterialHandle(9:0)")]
    [InlineData((ushort)65535, (ushort)65535, "MaterialHandle(65535:65535)")]
    public void ToString_DefaultAndSlot(ushort index, ushort generation, string expected)
    {
        Assert.Equal(expected, new MaterialHandle(index, generation).ToString());
    }
}
