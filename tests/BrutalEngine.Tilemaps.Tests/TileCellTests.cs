using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using CsCheck;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileCellTests
{
    private const int Iterations = 1_000;

    // Valid fields, over-sampling each range's two ends: tileset 0..255, tile 0..65,535, transform 0..7.
    private static readonly Gen<int> _tileset = Gen.OneOf(Gen.Int[0, 255], Gen.Int[0, 2], Gen.Int[253, 255]);
    private static readonly Gen<int> _tile = Gen.OneOf(Gen.Int[0, 65_535], Gen.Int[0, 2], Gen.Int[65_533, 65_535]);
    private static readonly Gen<int> _transform = Gen.Int[0, 7];

    [Fact]
    public void Layout_FourBytesOneField()
    {
        const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        FieldInfo[] fields = typeof(TileCell).GetFields(Instance);

        FieldInfo field = Assert.Single(fields);
        Assert.Equal(typeof(uint), field.FieldType);
        Assert.Equal(4, Unsafe.SizeOf<TileCell>());
    }

    [Fact]
    public void Default_IsEmpty()
    {
        TileCell cell = default;

        Assert.True(cell.IsEmpty);
        Assert.Equal(0u, cell.RawValue);
        Assert.Equal(-1, cell.Tileset);
        Assert.Equal(-1, cell.Tile);
        Assert.Equal(TileTransform.None, cell.Transform);
    }

    [Fact]
    public void Empty_EqualsDefault()
    {
        Assert.Equal(default, TileCell.Empty);
        Assert.True(TileCell.Empty.IsEmpty);
        Assert.Equal(0u, TileCell.Empty.RawValue);
        Assert.Equal(-1, TileCell.Empty.Tileset);
        Assert.Equal(-1, TileCell.Empty.Tile);
        Assert.Equal(TileTransform.None, TileCell.Empty.Transform);
    }

    // Raw values worked by hand from docs/design/tilemaps.md section 7: bits 0-15 the tile, bits 16-24 the tileset
    // plus 1, bit 25 FlipX (0x0200_0000), bit 26 FlipY (0x0400_0000), bit 27 Diagonal (0x0800_0000).
    [Theory]
    [InlineData(0, 0, 0, 0x0001_0000u)] // tileset 0 is stored as 1, so the first tile isn't the empty cell
    [InlineData(255, 0, 0, 0x0100_0000u)] // tileset 255 is stored as 256: bit 24
    [InlineData(0, 65_535, 0, 0x0001_FFFFu)]
    [InlineData(255, 65_535, 0, 0x0100_FFFFu)]
    [InlineData(0, 0, 1, 0x0201_0000u)] // FlipX alone
    [InlineData(0, 0, 2, 0x0401_0000u)] // FlipY alone
    [InlineData(0, 0, 4, 0x0801_0000u)] // Diagonal alone
    [InlineData(0, 0, 7, 0x0E01_0000u)] // all three
    [InlineData(2, 17, 5, 0x0A03_0011u)] // tileset 2 (stored 3), tile 17, FlipX | Diagonal
    [InlineData(254, 0x1234, 2, 0x04FF_1234u)] // tileset 254 (stored 255), FlipY
    [InlineData(255, 65_535, 7, 0x0F00_FFFFu)] // every field at its maximum
    public void Constructor_EncodesFields(int tileset, int tile, int transform, uint expected)
    {
        TileCell cell = new(tileset, tile, (TileTransform)transform);

        Assert.Equal(expected, cell.RawValue);
        Assert.False(cell.IsEmpty);
        Assert.Equal(tileset, cell.Tileset);
        Assert.Equal(tile, cell.Tile);
        Assert.Equal((TileTransform)transform, cell.Transform);
    }

    [Fact]
    public void Constructor_DefaultTransform_IsNone()
    {
        TileCell cell = new(3, 9);

        Assert.Equal(TileTransform.None, cell.Transform);
        Assert.Equal(0x0004_0009u, cell.RawValue);
    }

    [Theory]
    [InlineData(-1, 0, 0, "tileset")]
    [InlineData(256, 0, 0, "tileset")]
    [InlineData(int.MinValue, 0, 0, "tileset")]
    [InlineData(int.MaxValue, 0, 0, "tileset")]
    [InlineData(0, -1, 0, "tile")]
    [InlineData(0, 65_536, 0, "tile")]
    [InlineData(0, int.MinValue, 0, "tile")]
    [InlineData(0, int.MaxValue, 0, "tile")]
    [InlineData(0, 0, 8, "transform")]
    [InlineData(0, 0, 9, "transform")]
    [InlineData(0, 0, 255, "transform")]
    public void Constructor_OutOfRange_Throws(int tileset, int tile, int transform, string parameter)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => new TileCell(tileset, tile, (TileTransform)transform));

        Assert.Equal(parameter, ex.ParamName);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(255, 0, 0)]
    [InlineData(0, 65_535, 0)]
    [InlineData(255, 65_535, 0)]
    [InlineData(0, 0, 7)]
    [InlineData(255, 65_535, 7)]
    public void Constructor_RangeEdges_Accepted(int tileset, int tile, int transform)
    {
        TileCell cell = new(tileset, tile, (TileTransform)transform);

        Assert.Equal(tileset, cell.Tileset);
        Assert.Equal(tile, cell.Tile);
        Assert.Equal((TileTransform)transform, cell.Transform);
    }

    [Fact]
    public void FromRawValue_RoundTrip()
    {
        int reached = 0;
        Gen.Select(_tileset, _tile, _transform).Sample((tileset, tile, transform) =>
        {
            TileCell cell = new(tileset, tile, (TileTransform)transform);
            var restored = TileCell.FromRawValue(cell.RawValue);
            Interlocked.Increment(ref reached);
            return restored == cell
                && restored.RawValue == cell.RawValue
                && restored.Tileset == tileset
                && restored.Tile == tile
                && restored.Transform == (TileTransform)transform;
        }, iter: 10_000);

        Assert.True(reached >= 10_000, $"Only {reached} samples reached the check.");
    }

    // Decoding pinned on its own, from hand-written raw values rather than the constructor's output.
    [Theory]
    [InlineData(0x0001_0000u, 0, 0, 0)]
    [InlineData(0x0100_FFFFu, 255, 65_535, 0)] // tileset field 256, the largest valid one
    [InlineData(0x0A03_0011u, 2, 17, 5)]
    [InlineData(0x0F00_FFFFu, 255, 65_535, 7)]
    public void FromRawValue_HandWrittenValue_Decodes(uint value, int tileset, int tile, int transform)
    {
        var cell = TileCell.FromRawValue(value);

        Assert.Equal(value, cell.RawValue);
        Assert.False(cell.IsEmpty);
        Assert.Equal(tileset, cell.Tileset);
        Assert.Equal(tile, cell.Tile);
        Assert.Equal((TileTransform)transform, cell.Transform);
    }

    [Fact]
    public void FromRawValue_Zero_IsEmpty()
    {
        var cell = TileCell.FromRawValue(0);

        Assert.True(cell.IsEmpty);
        Assert.Equal(TileCell.Empty, cell);
    }

    [Theory]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void FromRawValue_ReservedBit_Throws(int bit)
    {
        // Otherwise a valid cell (tileset 0, tile 5), so only the reserved bit can be the reason.
        uint value = (1u << bit) | 0x0001_0005u;

        ArgumentException ex = Assert.Throws<ArgumentException>(() => TileCell.FromRawValue(value));

        Assert.Equal("value", ex.ParamName);
        Assert.Contains("reserved", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x0101_0000u)] // tileset field 257
    [InlineData(0x01FF_0000u)] // tileset field 511
    [InlineData(0x0F01_FFFFu)] // tileset field 257 with every tile and transform bit set
    public void FromRawValue_TilesetField257And511_Throws(uint value)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => TileCell.FromRawValue(value));

        Assert.Equal("value", ex.ParamName);
        Assert.Contains("at most 256", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x0000_0001u)] // a tile id alone
    [InlineData(0x0000_FFFFu)]
    [InlineData(0x0200_0000u)] // a flip bit alone
    [InlineData(0x0E00_FFFFu)] // every tile and transform bit, no tileset
    public void FromRawValue_ZeroTilesetNonZero_Throws(uint value)
    {
        ArgumentException ex = Assert.Throws<ArgumentException>(() => TileCell.FromRawValue(value));

        Assert.Equal("value", ex.ParamName);
        Assert.Contains("only 0 means empty", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Equality_AgreesWithOperatorsAndHash()
    {
        TileCell cell = new(2, 17, TileTransform.FlipX);
        var same = TileCell.FromRawValue(0x0203_0011);
        TileCell[] different =
        [
            new(3, 17, TileTransform.FlipX), // another tileset
            new(2, 18, TileTransform.FlipX), // another tile
            new(2, 17, TileTransform.FlipY), // another transform
            new(2, 17),
            TileCell.Empty,
        ];

        Assert.True(cell.Equals(same));
        Assert.True(cell == same);
        Assert.False(cell != same);
        Assert.True(cell.Equals((object)same));
        Assert.Equal(cell.GetHashCode(), same.GetHashCode());
        Assert.Equal(0x0203_0011, cell.GetHashCode());
        foreach (TileCell other in different)
        {
            Assert.False(cell.Equals(other));
            Assert.False(cell == other);
            Assert.True(cell != other);
            Assert.False(cell.Equals((object)other));
            Assert.NotEqual(cell.GetHashCode(), other.GetHashCode());
        }

        Assert.False(cell.Equals((object)0x0203_0011u));
        Assert.False(cell.Equals(null));
    }

    [Fact]
    public void Equality_FirstTileAndEmpty_Differ()
    {
        // Tileset 0, tile 0 with no flip would be raw value 0 without the plus-one bias.
        TileCell first = new(0, 0);

        Assert.False(first.IsEmpty);
        Assert.NotEqual(TileCell.Empty, first);
        Assert.True(first != default);
    }

    [Theory]
    [InlineData(2, 17, 5, "TileCell(tileset 2, tile 17, FlipX, Diagonal)")]
    [InlineData(0, 0, 0, "TileCell(tileset 0, tile 0, None)")]
    [InlineData(1, 2, 1, "TileCell(tileset 1, tile 2, FlipX)")]
    [InlineData(1, 2, 2, "TileCell(tileset 1, tile 2, FlipY)")]
    [InlineData(1, 2, 3, "TileCell(tileset 1, tile 2, FlipX, FlipY)")]
    [InlineData(1, 2, 4, "TileCell(tileset 1, tile 2, Diagonal)")]
    [InlineData(1, 2, 6, "TileCell(tileset 1, tile 2, FlipY, Diagonal)")]
    [InlineData(255, 65_535, 7, "TileCell(tileset 255, tile 65535, FlipX, FlipY, Diagonal)")]
    public void ToString_EmptyAndFull(int tileset, int tile, int transform, string expected)
    {
        Assert.Equal(expected, new TileCell(tileset, tile, (TileTransform)transform).ToString());
        Assert.Equal("TileCell(empty)", TileCell.Empty.ToString());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        // Every member but ToString (documented as allocating): the constructor, Empty, the getters, FromRawValue,
        // the equality members and the hash. The boxed operand for Equals(object) is made outside the window, since
        // boxing is the caller's allocation. Warmed up first, so first-use runtime work stays out of the window.
        object boxed = new TileCell(1, 2);
        _ = Exercise(4, boxed);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(Iterations, boxed);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long Exercise(int iterations, object boxed)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            TileCell cell = new(i & 255, i, (TileTransform)(i & 7));
            var restored = TileCell.FromRawValue(cell.RawValue);
            TileCell empty = TileCell.Empty;

            checksum += cell.Tileset + cell.Tile + (int)cell.Transform + cell.RawValue + cell.GetHashCode();
            checksum += empty.Tileset + empty.Tile + (empty.IsEmpty ? 1 : 0) + (cell.IsEmpty ? 2 : 0);
            checksum += (cell == restored ? 4 : 0) + (cell != empty ? 8 : 0) + (cell.Equals(restored) ? 16 : 0);
            checksum += cell.Equals(boxed) ? 32 : 0;
        }

        return checksum;
    }
}
