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

        ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture<ArgumentOutOfRangeException>(() => _ = map.GetTileset(index));

        Assert.Equal("index", thrown.ParamName);
        Assert.Equal(message, thrown.Message);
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
