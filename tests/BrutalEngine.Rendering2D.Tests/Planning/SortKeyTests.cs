using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Planning;

public sealed class SortKeyTests
{
    // The floats of the order rows, ascending, with the two zeros side by side.
    private static readonly float[] _ascending =
    [
        float.NegativeInfinity, float.MinValue, -1f, -float.Epsilon, -0f, 0f, float.Epsilon, 1f, float.MaxValue, float.PositiveInfinity,
    ];

    [Theory]
    // Keys worked out by hand from the key table: layer << 58 | (order + 32768) << 42 | third << 10.
    // The layer alone (order -32768 has bias 0):
    [InlineData(0, -32_768, LayerSortMode.Batched, 0f, 0, 0, 0x0000_0000_0000_0000ul)]
    [InlineData(1, -32_768, LayerSortMode.Batched, 0f, 0, 0, 0x0400_0000_0000_0000ul)]
    [InlineData(63, -32_768, LayerSortMode.Batched, 0f, 0, 0, 0xFC00_0000_0000_0000ul)]
    // The order alone: 0 is 0x8000 << 42, 32767 is 0xFFFF << 42.
    [InlineData(0, 0, LayerSortMode.Batched, 0f, 0, 0, 0x0200_0000_0000_0000ul)]
    [InlineData(0, 32_767, LayerSortMode.Batched, 0f, 0, 0, 0x03FF_FC00_0000_0000ul)]
    // Batched: the texture slot from bit 10, the material slot from bit 26; y isn't used.
    [InlineData(0, -32_768, LayerSortMode.Batched, 5f, 1, 0, 0x0000_0000_0000_0400ul)]
    [InlineData(0, -32_768, LayerSortMode.Batched, 5f, 65_535, 0, 0x0000_0000_03FF_FC00ul)]
    [InlineData(0, -32_768, LayerSortMode.Batched, 5f, 0, 1, 0x0000_0000_0400_0000ul)]
    [InlineData(0, -32_768, LayerSortMode.Batched, 5f, 0, 65_535, 0x0000_03FF_FC00_0000ul)]
    // YSort: 0f is 0x8000_0000, 1f is 0x3F80_0000 ^ 0x8000_0000, -1f is ~0xBF80_0000; the slots aren't used.
    [InlineData(0, -32_768, LayerSortMode.YSort, 0f, 3, 2, 0x0000_0200_0000_0000ul)]
    [InlineData(0, -32_768, LayerSortMode.YSort, 1f, 3, 2, 0x0000_02FE_0000_0000ul)]
    [InlineData(0, -32_768, LayerSortMode.YSort, -1f, 3, 2, 0x0000_0101_FFFF_FC00ul)]
    // Submission: neither.
    [InlineData(2, -1, LayerSortMode.Submission, 5f, 3, 2, 0x09FF_FC00_0000_0000ul)]
    // Every field at once, and every field at its largest: bits 9-0 stay 0.
    [InlineData(5, 1, LayerSortMode.Batched, 5f, 3, 2, 0x1600_0400_0800_0C00ul)]
    [InlineData(63, 32_767, LayerSortMode.Batched, 5f, 65_535, 65_535, 0xFFFF_FFFF_FFFF_FC00ul)]
    public void Build_FieldLayout(int layer, short order, LayerSortMode mode, float y, int textureSlot, int materialSlot, ulong expected)
    {
        ulong key = SortKeys.Build(Sprite(layer, order, y), mode, (ushort)textureSlot, (ushort)materialSlot);

        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void Build_UndefinedMode_Throws(int mode)
    {
        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(
            () => SortKeys.Build(Sprite(0, 0, 0f), (LayerSortMode)mode, 0, 0));

        Assert.Equal("mode", e.ParamName);
    }

    [Theory]
    // The float's own bits (which tell the two zeros apart), and the expected ones by hand: a positive float's with the
    // sign bit set, a negative float's inverted.
    [InlineData(0xFF80_0000u, 0x007F_FFFFu)] // -infinity
    [InlineData(0xFF7F_FFFFu, 0x0080_0000u)] // the most negative finite value
    [InlineData(0xBF80_0000u, 0x407F_FFFFu)] // -1
    [InlineData(0x8000_0001u, 0x7FFF_FFFEu)] // the negative subnormal closest to 0
    [InlineData(0x8000_0000u, 0x8000_0000u)] // -0.0, as +0.0
    [InlineData(0x0000_0000u, 0x8000_0000u)] // +0.0
    [InlineData(0x0000_0001u, 0x8000_0001u)] // the smallest positive subnormal
    [InlineData(0x3F80_0000u, 0xBF80_0000u)] // 1
    [InlineData(0x7F7F_FFFFu, 0xFF7F_FFFFu)] // the largest finite value
    [InlineData(0x7F80_0000u, 0xFF80_0000u)] // +infinity
    public void YBits_OrderMatchesFloatOrder(uint floatBits, uint expected)
    {
        float y = BitConverter.UInt32BitsToSingle(floatBits);
        uint bits = SortKeys.YBits(y);

        Assert.Equal(expected, bits);
        foreach (float other in _ascending)
        {
            uint otherBits = SortKeys.YBits(other);
            Assert.Equal((y < other, y > other), (bits < otherBits, bits > otherBits));
        }
    }

    [Fact]
    public void YBits_SignedZerosEqual()
    {
        // Compared as bits: -0f == 0f is true, so a float comparison couldn't tell which zero this is.
        float negativeZero = BitConverter.UInt32BitsToSingle(0x8000_0000);

        Assert.Equal(0x8000_0000u, SortKeys.YBits(negativeZero));
        Assert.Equal(0x8000_0000u, SortKeys.YBits(0f));
    }

    // Every other field has low bits set, both as a number and as raw bits, so a key that read one of them would show, in
    // bits 9-0 too.
    private static Sprite2D Sprite(int layer, short order, float y) => new()
    {
        Transform = new Matrix3x2(3.3f, 5.3f, 7.3f, 9.3f, 11.3f, y),
        Texture = Unsafe.BitCast<ulong, TextureViewHandle>(ulong.MaxValue),
        Uv = new Rect2D(13.3f, 15.3f, 17.3f, 19.3f),
        Quad = new Rect2D(21.3f, 23.3f, 25.3f, 27.3f),
        Color = 0xFFFF_FFFF,
        Flags = SpriteFlags.FlipX | SpriteFlags.FlipY,
        Layer = new RenderLayer(layer),
        Order = order,
        Material = new MaterialHandle(ushort.MaxValue, ushort.MaxValue),
        MaterialData = 0xFFFF_FFFF,
        PickId = ulong.MaxValue,
    };
}
