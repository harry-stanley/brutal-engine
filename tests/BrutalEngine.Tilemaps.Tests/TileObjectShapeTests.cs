using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileObjectShapeTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // docs/design/tilemaps.md section 1: enum TileObjectShape { Rectangle = 0, Point, Ellipse, Polygon, Polyline,
        // Tile }; section 8's object table stores it as the shape byte 0..5.
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(TileObjectShape)));
        Assert.False(typeof(TileObjectShape).IsDefined(typeof(FlagsAttribute), inherit: false));
        string[] names = ["Rectangle", "Point", "Ellipse", "Polygon", "Polyline", "Tile"];
        int[] values = [0, 1, 2, 3, 4, 5];
        Assert.Equal(names, Enum.GetNames<TileObjectShape>());
        Assert.Equal(values, Array.ConvertAll(Enum.GetValues<TileObjectShape>(), static value => (int)value));
    }
}
