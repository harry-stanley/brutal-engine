using System.Threading;
using CsCheck;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileRectTests
{
    // One axis of a rectangle and a cell: the rectangle's origin and size, and the cell's position on that axis.
    // Origins and sizes over-sample the ends of the int range and the sizes around zero; cells over-sample the
    // rectangle's two edges (one before, on, and one after each), computed with wraparound so they stay ints.
    private static readonly Gen<int> _origin =
        Gen.OneOf(Gen.Int, Gen.Int[-4, 4], Gen.Int[int.MinValue, int.MinValue + 4], Gen.Int[int.MaxValue - 4, int.MaxValue]);

    private static readonly Gen<int> _size =
        Gen.OneOf(Gen.Int, Gen.Int[-2, 4], Gen.Int[int.MinValue, int.MinValue + 2], Gen.Int[int.MaxValue - 4, int.MaxValue]);

    private static readonly Gen<(int Origin, int Size, int Cell)> _axis =
        Gen.Select(_origin, _size, Gen.Int[-2, 2], Gen.Int, Gen.Int[0, 2], static (origin, size, near, any, edge) =>
            (origin, size, edge switch
            {
                0 => unchecked(origin + near),
                1 => unchecked((int)((long)origin + size + near)),
                _ => any,
            }));

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(0, 0)]
    [InlineData(-1, 1)]
    [InlineData(1, -1)]
    [InlineData(int.MinValue, 5)]
    [InlineData(5, int.MinValue)]
    [InlineData(-3, -3)]
    public void IsEmpty_ZeroOrNegative_True(int width, int height)
    {
        Assert.True(new TileRect(7, -2, width, height).IsEmpty);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 2)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void IsEmpty_PositiveSize_False(int width, int height)
    {
        Assert.False(new TileRect(7, -2, width, height).IsEmpty);
    }

    [Fact]
    public void IsEmpty_Default_True()
    {
        Assert.True(default(TileRect).IsEmpty);
    }

    // The rectangle covers columns -3..0 and rows 5..6: every edge is a distinct, non-zero value.
    [Theory]
    [InlineData(-3, 5, true)] // the top-left cell: both min edges are inside
    [InlineData(0, 6, true)] // the bottom-right cell
    [InlineData(-3, 6, true)] // min x, last row
    [InlineData(0, 5, true)] // last column, min y
    [InlineData(1, 5, false)] // the max x edge
    [InlineData(-3, 7, false)] // the max y edge
    [InlineData(1, 7, false)] // both max edges
    [InlineData(-4, 5, false)] // one before min x
    [InlineData(-3, 4, false)] // one before min y
    [InlineData(-1, 4, false)] // inside on x, one before min y
    [InlineData(-1, 7, false)] // inside on x, on the max y edge
    [InlineData(1, 6, false)] // inside on y, on the max x edge
    [InlineData(-4, 6, false)] // inside on y, one before min x
    public void Contains_Edges(int x, int y, bool expected)
    {
        TileRect rect = new(-3, 5, 4, 2);

        Assert.Equal(expected, rect.Contains(new TileCoord(x, y)));
    }

    [Theory]
    [InlineData(0, 2, 0, 0)] // zero width, the cell at the origin
    [InlineData(2, 0, 0, 0)] // zero height, the cell at the origin
    [InlineData(-3, 2, -2, 0)] // negative width, a cell between X + Width and X
    [InlineData(2, -3, 0, -2)] // negative height, a cell between Y + Height and Y
    [InlineData(-3, 2, 1, 0)] // negative width, a cell after X
    [InlineData(2, -3, 0, 1)] // negative height, a cell after Y
    [InlineData(int.MinValue, 2, 0, 0)]
    [InlineData(2, int.MinValue, 0, 0)]
    public void Contains_EmptyRect_False(int width, int height, int dx, int dy)
    {
        TileRect rect = new(10, 20, width, height);

        Assert.False(rect.Contains(new TileCoord(10 + dx, 20 + dy)));
    }

    [Fact]
    public void Contains_EmptyRectAtCellWithPositiveOtherSize_False()
    {
        // A cell that every positive-size check would accept, so only the empty axis can reject it.
        Assert.False(new TileRect(0, 0, 0, int.MaxValue).Contains(new TileCoord(0, 5)));
        Assert.False(new TileRect(0, 0, int.MaxValue, 0).Contains(new TileCoord(5, 0)));
    }

    [Theory]
    [InlineData(int.MaxValue - 1, 2, int.MaxValue - 1, true)] // the max edge is int.MaxValue + 1
    [InlineData(int.MaxValue - 1, 2, int.MaxValue, true)]
    [InlineData(int.MaxValue - 1, 2, int.MinValue, false)] // where the max edge wraps to in int
    [InlineData(int.MaxValue, 2, int.MinValue, false)] // cell - X wraps to 1 in int
    [InlineData(int.MaxValue - 1, int.MaxValue, int.MaxValue, true)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, true)]
    [InlineData(int.MaxValue, int.MaxValue, int.MinValue, false)]
    [InlineData(int.MaxValue, int.MaxValue, 0, false)]
    [InlineData(int.MaxValue, 1, int.MaxValue - 1, false)]
    [InlineData(2, int.MaxValue, int.MinValue, false)] // cell - X wraps to int.MaxValue - 1 in int
    [InlineData(2, int.MaxValue, int.MaxValue, true)]
    public void Contains_NearIntMax_NoOverflow(int origin, int size, int cell, bool expected)
    {
        Assert.Equal(expected, new TileRect(origin, 0, size, 1).Contains(new TileCoord(cell, 0)));
        Assert.Equal(expected, new TileRect(0, origin, 1, size).Contains(new TileCoord(0, cell)));
    }

    [Theory]
    [InlineData(int.MinValue, 2, int.MinValue, true)]
    [InlineData(int.MinValue, 2, int.MinValue + 1, true)]
    [InlineData(int.MinValue, 2, int.MinValue + 2, false)]
    [InlineData(int.MinValue, 2, int.MaxValue, false)] // cell - X wraps to -1 in int
    [InlineData(int.MinValue, int.MaxValue, -2, true)] // the last cell: the max edge is -1
    [InlineData(int.MinValue, int.MaxValue, -1, false)]
    [InlineData(int.MinValue, int.MaxValue, int.MaxValue, false)]
    [InlineData(int.MinValue + 1, 3, int.MinValue, false)] // one before min
    [InlineData(-2, int.MaxValue, int.MinValue, false)] // far below the min edge
    public void Contains_NearIntMin_NoOverflow(int origin, int size, int cell, bool expected)
    {
        Assert.Equal(expected, new TileRect(origin, 0, size, 1).Contains(new TileCoord(cell, 0)));
        Assert.Equal(expected, new TileRect(0, origin, 1, size).Contains(new TileCoord(0, cell)));
    }

    [Fact]
    public void Contains_MatchesNaiveLongModel()
    {
        int inside = 0;
        int outside = 0;
        Gen.Select(_axis, _axis).Sample((x, y) =>
        {
            TileRect rect = new(x.Origin, y.Origin, x.Size, y.Size);
            bool expected = InsideOnAxis(x) && InsideOnAxis(y);
            Interlocked.Increment(ref expected ? ref inside : ref outside);
            return rect.Contains(new TileCoord(x.Cell, y.Cell)) == expected;
        }, iter: 20_000);

        // Both answers are reached, so the property can't pass on a constant.
        Assert.True(inside > 100, $"Only {inside} samples were inside.");
        Assert.True(outside > 100, $"Only {outside} samples were outside.");
    }

    // The model: the edges in long, which holds every int sum exactly.
    private static bool InsideOnAxis((int Origin, int Size, int Cell) axis) =>
        axis.Cell >= (long)axis.Origin && axis.Cell < (long)axis.Origin + axis.Size;
}
