using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileCoordTests
{
    [Fact]
    public void Constructor_NegativeAndExtremeValues_AreKept()
    {
        TileCoord coord = new(int.MinValue, -7);

        Assert.Equal(int.MinValue, coord.X);
        Assert.Equal(-7, coord.Y);
    }

    [Fact]
    public void Default_IsCellZeroZero()
    {
        Assert.Equal(new TileCoord(0, 0), default);
    }

    [Fact]
    public void Equality_IsByBothAxes()
    {
        TileCoord coord = new(3, -4);

        Assert.True(coord == new TileCoord(3, -4));
        Assert.Equal(coord.GetHashCode(), new TileCoord(3, -4).GetHashCode());
        Assert.True(coord != new TileCoord(-4, 3));
        Assert.True(coord != new TileCoord(3, 4));
    }
}
