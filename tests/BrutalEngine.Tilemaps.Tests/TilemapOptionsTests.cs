using System.Linq;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The options of a tile map (docs/design/tilemaps.md section 3).</summary>
public sealed class TilemapOptionsTests
{
    private static readonly Tileset _tileset = Tileset.Create(TilesetTests.Sheet(64, 32, 16, 16, 0, 0));

    [Fact]
    public void DefaultsAndEquality()
    {
        TilemapOptions options = new() { TileWidth = 16, TileHeight = 8 };

        Assert.NotNull(options.Tilesets);
        Assert.Empty(options.Tilesets);
        Assert.Equal(new TilemapStorage { ChunkSize = 32, PixelsPerUnit = 1, Name = "Tilemap" }, options.Storage);

        // Each of these differs in one member; the last two are lists with the same tileset in them.
        TilemapOptions[] all =
        [
            options,
            options with { TileWidth = 8 },
            options with { TileHeight = 16 },
            options with { Storage = new TilemapStorage { ChunkSize = 8 } },
            options with { Storage = new TilemapStorage { PixelsPerUnit = 16 } },
            options with { Storage = new TilemapStorage { Name = "tilemap" } },
            options with { Tilesets = [_tileset] },
            options with { Tilesets = [_tileset] },
        ];
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.All(all, static one => Assert.Equal(one, one with { }));
    }
}
