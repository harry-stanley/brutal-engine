using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TilePropertyTypeTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // docs/design/tilemaps.md section 1: enum TilePropertyType { Bool = 0, Int, Float, String, Color, File, Object,
        // Point, Tile }; section 8's property table stores it as the type byte 0..8.
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(TilePropertyType)));
        Assert.False(typeof(TilePropertyType).IsDefined(typeof(FlagsAttribute), inherit: false));
        string[] names = ["Bool", "Int", "Float", "String", "Color", "File", "Object", "Point", "Tile"];
        int[] values = [0, 1, 2, 3, 4, 5, 6, 7, 8];
        Assert.Equal(names, Enum.GetNames<TilePropertyType>());
        Assert.Equal(values, Array.ConvertAll(Enum.GetValues<TilePropertyType>(), static value => (int)value));
    }
}
