using System;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileTransformTests
{
    [Fact]
    public void Values_MatchTheNote()
    {
        // docs/design/tilemaps.md section 1: [Flags] enum TileTransform : byte { None = 0, FlipX = 1, FlipY = 2, Diagonal = 4 }.
        Assert.Equal(typeof(byte), Enum.GetUnderlyingType(typeof(TileTransform)));
        Assert.True(typeof(TileTransform).IsDefined(typeof(FlagsAttribute), inherit: false));
        string[] names = ["None", "FlipX", "FlipY", "Diagonal"];
        int[] values = [0, 1, 2, 4];
        Assert.Equal(names, Enum.GetNames<TileTransform>());
        Assert.Equal(values, Array.ConvertAll(Enum.GetValues<TileTransform>(), static value => (int)value));
    }
}
