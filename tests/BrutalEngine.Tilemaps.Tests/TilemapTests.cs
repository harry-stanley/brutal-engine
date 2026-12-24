using System;
using System.Globalization;
using System.Linq;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// A tile map: what it keeps of its options, and its tilesets (docs/design/tilemaps.md section 3).
/// <c>TilemapOptionsTests</c> has the options that it refuses.
/// </summary>
public sealed class TilemapTests
{
    // 4 x 2 tiles.
    private static readonly TilesetOptions _sheet = TilesetTests.Sheet(64, 48, 16, 24, 0, 0);

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(256)]
    public void Constructor_KeepsItsOptions(int tilesets)
    {
        // The tiles needn't have the size of a cell.
        Tileset[] given = [.. Enumerable.Range(0, tilesets).Select(static _ => Tileset.Create(_sheet))];
        TilemapStorage storage = new() { ChunkSize = 64, PixelsPerUnit = 0.5f, Name = "cave" };
        Tilemap map = new(new TilemapOptions { TileWidth = 8, TileHeight = 4, Tilesets = given, Storage = storage });

        Assert.Equal(("cave", 8, 4), (map.Name, map.TileWidth, map.TileHeight));
        Assert.Equal((64, 0.5f, tilesets), (map.ChunkSize, map.PixelsPerUnit, map.TilesetCount));
    }

    [Fact]
    public void Constructor_Defaults()
    {
        Tilemap map = new(new TilemapOptions { TileWidth = 16, TileHeight = 16 });

        Assert.Equal((32, 1f, "Tilemap", 0), (map.ChunkSize, map.PixelsPerUnit, map.Name, map.TilesetCount));
    }

    [Fact]
    public void Constructor_NullOptions_Throws()
    {
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => new Tilemap(null!)).ParamName);
    }

    [Fact]
    public void GetTileset_ByIndex()
    {
        Tileset[] given = [Tileset.Create(_sheet), Tileset.Create(_sheet), Tileset.Create(_sheet)];
        Tileset[] list = [.. given];
        Tilemap map = Map(list);

        // The map has a list of its own.
        Array.Clear(list);

        for (int i = 0; i < given.Length; i++)
        {
            Assert.Same(given[i], map.GetTileset(i));
        }
    }

    [Theory]
    [InlineData(3, -1)]
    [InlineData(3, 3)]
    [InlineData(3, int.MinValue)]
    [InlineData(3, int.MaxValue)]
    [InlineData(0, 0)]
    public void IndexOutOfRange_Throws(int count, int index)
    {
        Tilemap map = Map([.. Enumerable.Range(0, count).Select(static _ => Tileset.Create(_sheet))]);
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"tilemap 'a\\u000Ab': index is {index}, expected at least 0 and below TilesetCount, which is {count} (Parameter 'index')");

        // The index is checked before the tileset.
        foreach (Action call in (Action[])[() => _ = map.GetTileset(index), () => map.ReplaceTileset(index, null!)])
        {
            ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture<ArgumentOutOfRangeException>(call);

            Assert.Equal("index", thrown.ParamName);
            Assert.Equal(message, thrown.Message);
        }
    }

    // Tiles of 16 x 24 texels, 8 of them, and another tileset with one, two or three differences.
    [Theory]
    [InlineData(7, 16, 24, "TileCount 7", 8)]
    [InlineData(8, 15, 24, "TileWidth 15", 16)]
    [InlineData(8, 16, 23, "TileHeight 23", 24)]
    [InlineData(7, 15, 23, "TileCount 7", 8)]
    [InlineData(8, 15, 23, "TileWidth 15", 16)]
    public void ReplaceTileset_NeedsTheSameShape(int count, int width, int height, string difference, int expected)
    {
        Tileset[] given = [Tileset.Create(_sheet), Tileset.Create(_sheet with { Name = "old\n" }), Tileset.Create(_sheet)];
        Tilemap map = Map(given);
        var other = Tileset.Create(_sheet with { Name = "new" + new string('g', 62), TileCount = count, TileWidth = width, TileHeight = height });

        ArgumentException thrown = ThrowsInAnotherCulture<ArgumentException>(() => map.ReplaceTileset(1, other));

        Assert.Equal("tileset", thrown.ParamName);
        Assert.Equal(
            string.Create(
                CultureInfo.InvariantCulture,
                $"tilemap 'a\\u000Ab': tileset 'new{new string('g', 61)}...' has the {difference}, but tileset 1, 'old\\u000A', has {expected}; both have to be equal to replace it (Parameter 'tileset')"),
            thrown.Message);
        Assert.Equal(given, Enumerable.Range(0, 3).Select(map.GetTileset));
    }

    [Fact]
    public void ReplaceTileset_PutsItInPlace()
    {
        Tileset[] given = [Tileset.Create(_sheet), Tileset.Create(_sheet), Tileset.Create(_sheet)];
        Tilemap map = Map(given);

        // As many tiles of the same size, and everything else is another.
        var other = Tileset.Create(TilesetTests.Sheet(200, 100, 16, 24, 1, 2) with
        {
            Name = "snow",
            Columns = 3,
            TileCount = 8,
            OffsetX = 1,
            OffsetY = 2,
            Tiles = [new TileDefinition { Tile = 1 }],
        });
        map.ReplaceTileset(1, other);
        map.ReplaceTileset(2, given[2]);

        Assert.Equal([given[0], other, given[2]], Enumerable.Range(0, 3).Select(map.GetTileset));

        // Null isn't a tileset, and changes nothing.
        Assert.Equal("tileset", Assert.Throws<ArgumentNullException>(() => map.ReplaceTileset(1, null!)).ParamName);
        Assert.Same(other, map.GetTileset(1));
    }

    // The name breaks a line, which a message must not.
    private static Tilemap Map(Tileset[] tilesets) => new(new TilemapOptions
    {
        TileWidth = 16,
        TileHeight = 16,
        Tilesets = tilesets,
        Storage = new TilemapStorage { Name = "a\nb" },
    });

    // A culture that writes numbers its own way: a message must not depend on it.
    private static T ThrowsInAnotherCulture<T>(Action call)
        where T : Exception
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = changed;
            return Assert.Throws<T>(call);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }
}
