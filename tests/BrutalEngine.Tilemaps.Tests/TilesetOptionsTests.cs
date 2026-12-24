using BrutalEngine.Assets.Loaders;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The options of a tileset (docs/design/tilemaps.md section 2); <c>TilesetGridTests</c> has their checks.</summary>
public sealed class TilesetOptionsTests
{
    [Fact]
    public void DefaultsAndEquality()
    {
        TextureAsset texture = TestTextures.Create(64, 32);
        TilesetOptions options = new() { Name = "ground", Texture = texture, TileWidth = 16, TileHeight = 8 };

        Assert.True(options.TextureHandle.IsNull);
        Assert.Equal((0, 0, 0, 0), (options.Margin, options.Spacing, options.Columns, options.TileCount));
        Assert.Equal((0, 0), (options.OffsetX, options.OffsetY));
        Assert.NotNull(options.Tiles);
        Assert.Empty(options.Tiles);

        TilesetOptions[] others =
        [
            options with { Name = "Ground" },
            options with { Texture = TestTextures.Create(64, 32) },
            options with { TileWidth = 8 },
            options with { TileHeight = 16 },
            options with { Margin = 1 },
            options with { Spacing = 1 },
            options with { Columns = 4 },
            options with { TileCount = 16 },
            options with { OffsetX = 1 },
            options with { OffsetY = 1 },
            options with { Tiles = [new TileDefinition { Tile = 1 }] },
        ];

        Assert.Equal(new TilesetOptions { Name = "ground", Texture = texture, TileWidth = 16, TileHeight = 8 }, options);
        foreach (TilesetOptions other in others)
        {
            Assert.NotEqual(options, other);
            Assert.Equal(other, other with { });
        }

        // Two lists with the same definition in them.
        Assert.NotEqual(others[^1], others[^1] with { Tiles = [others[^1].Tiles[0]] });
    }
}
