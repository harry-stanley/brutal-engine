using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using BrutalEngine.Graphics;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// What a tileset knows about single tiles, its own copies of the lists it is made from, and the options it refuses
/// (docs/design/tilemaps.md section 2).
/// </summary>
public sealed class TilesetDefinitionTests
{
    // Room for 4 x 3 tiles.
    private static readonly TilesetOptions _sheet = TilesetTests.Sheet(100, 90, 16, 24, 3, 5);

    // One for each kind of check; TilesetGridTests has every range and the order.
    private static readonly Mistake[] _mistakes =
    [
        new("no name", static o => o with { Name = null! }, "TilesetOptions.Name is null or empty, expected 1 to 256 characters"),
        new("no texture", static o => o with { Texture = null! }, "tileset 'ground': TilesetOptions.Texture is null"),
        new(
            "another format",
            static o => o with { Texture = TestTextures.Create(100, 90, TextureFormat.Rgba8Unorm) },
            "tileset 'ground': TilesetOptions.Texture has the format Rgba8Unorm, expected Rgba8UnormSrgb"),
        new("a number", static o => o with { Margin = -1 }, "tileset 'ground': TilesetOptions.Margin is -1, expected 0 to 4096", OutOfRange: true),
        new(
            "no tile fits",
            static o => o with { TileWidth = 98 },
            "tileset 'ground': TilesetOptions.TileWidth and TileHeight are 98 x 24 texels, but no tile of that size fits the texture of 100 x 90 texels with a margin of 3"),
        new(
            "a column too many",
            static o => o with { Columns = 5 },
            "tileset 'ground': TilesetOptions.Columns is 5, so the last column ends at texel 103, but the texture is 100 texels wide"),
        new(
            "a tile too many",
            static o => o with { TileCount = 13 },
            "tileset 'ground': TilesetOptions.TileCount is 13, so the last of 4 rows ends at texel 114, but the texture is 90 texels high"),
        new("no list", static o => o with { Tiles = null! }, "tileset 'ground': TilesetOptions.Tiles is null, expected a list, empty for no definitions"),
        new("no definition", static o => Second(o, null!), "tileset 'ground': TilesetOptions.Tiles[1] is null"),
        new(
            "no such tile",
            static o => Second(o, new TileDefinition { Tile = 12 }),
            "tileset 'ground': TilesetOptions.Tiles[1].Tile is 12, expected 0 to 11",
            OutOfRange: true),
        new(
            "tile described twice",
            static o => Second(o, new TileDefinition { Tile = 4 }),
            "tileset 'ground': TilesetOptions.Tiles[1].Tile is 4, which Tiles[0] describes already"),
        new(
            "no class",
            static o => Second(o, new TileDefinition { Tile = 2, Class = null! }),
            "tileset 'ground': TilesetOptions.Tiles[1].Class is null, expected a text, empty for no class"),
        new(
            "no frame list",
            static o => Second(o, new TileDefinition { Tile = 2, Frames = null!, Collision = null! }), // the frames come first
            "tileset 'ground': TilesetOptions.Tiles[1].Frames is null, expected a list, empty for a tile that isn't animated"),
        new(
            "too many frames",
            static o => Second(o, new TileDefinition { Tile = 2, Frames = [.. Enumerable.Repeat(new TileFrame(1, 1), 1_025)] }),
            "tileset 'ground': TilesetOptions.Tiles[1].Frames has 1025 frames, expected at most 1024",
            OutOfRange: true),
        new(
            "a frame",
            static o => Second(o, new TileDefinition { Tile = 2, Frames = [new TileFrame(12, 1)], Collision = null! }),
            "tileset 'ground': TilesetOptions.Tiles[1].Frames[0].Tile is 12, expected 0 to 11",
            OutOfRange: true),
        new(
            "no list of shapes",
            static o => o with { Tiles = [o.Tiles[0], new TileDefinition { Tile = 2, Collision = null! }, null!] }, // before the next definition
            "tileset 'ground': TilesetOptions.Tiles[1].Collision is null, expected a list, empty for a tile without shapes"),
    ];

    public static TheoryData<string> Mistakes => new(_mistakes.Select(static mistake => mistake.Name));

    [Theory]
    [InlineData(1)]
    [InlineData(65_535)] // the most that an index of 16 bits can tell apart
    [InlineData(65_536)]
    public void GetDefinition_FindsItsTile(int definitions)
    {
        // From the last tile down, so that a definition's place isn't its tile; a gap in the middle, unless every tile has
        // one. A third of them is animated.
        int[] described = [.. Enumerable.Range(0, 65_536).Reverse().Where(tile => tile != 32_768 || definitions == 65_536).Take(definitions)];
        var tileset = Tileset.Create(TilesetTests.Sheet(256, 256, 1, 1, 0, 0) with
        {
            Tiles = [.. described.Select(static tile => new TileDefinition { Tile = tile, Frames = tile % 3 == 0 ? [new TileFrame(tile, 1)] : [] })],
        });

        HashSet<int> expected = [.. described];
        for (int tile = 0; tile < tileset.TileCount; tile++)
        {
            Assert.Equal(expected.Contains(tile) ? (int?)tile : null, tileset.GetDefinition(tile)?.Tile);
            Assert.Equal(expected.Contains(tile) && tile % 3 == 0, tileset.IsAnimated(tile));
        }
    }

    [Fact]
    public void GetDefinition_HasEveryValue()
    {
        TileProperty[] properties = [TileProperty.FromInt("damage", 3), TileProperty.FromInt("slip", 1)];
        TileDefinition given = new()
        {
            Tile = 5,
            Class = "Lava",
            Frames = [new TileFrame(5, 100), new TileFrame(6, 250)],
            Collision = [Shape(1), Shape(2)],
            Properties = new TileProperties(properties, 1, 1),
        };

        var tileset = Tileset.Create(_sheet with { Tiles = [new TileDefinition { Tile = 7 }, given] });
        TileDefinition? kept = tileset.GetDefinition(5);

        Assert.NotNull(kept);
        Assert.Same(kept, tileset.GetDefinition(5));
        Assert.Equal((5, "Lava"), (kept.Tile, kept.Class));
        Assert.Equal(given.Frames, kept.Frames);
        Assert.Equal([1, 2], kept.Collision.Select(static shape => shape.Id));
        Assert.Equal(given.Properties, kept.Properties);

        // Tile 6 is only a frame of tile 5, and tile 7 has a definition without frames.
        Assert.Null(tileset.GetDefinition(6));
        Assert.Equal((true, false, false), (tileset.IsAnimated(5), tileset.IsAnimated(6), tileset.IsAnimated(7)));
    }

    [Fact]
    public void LaterChanges_DoNotReachIt()
    {
        TileFrame[] frames = [new TileFrame(1, 100)];
        TileObject[] shapes = [Shape(1)];
        TileDefinition[] definitions = [new TileDefinition { Tile = 3, Frames = frames, Collision = shapes }];
        var tileset = Tileset.Create(_sheet with { Tiles = definitions });

        frames[0] = new TileFrame(40, 0);
        shapes[0] = Shape(9);
        definitions[0] = new TileDefinition { Tile = 40 };
        AssertFirst(tileset);

        // Its own lists refuse to be written to, whatever they are cast to.
        IList<TileFrame> ownFrames = Assert.IsType<IList<TileFrame>>(tileset.GetDefinition(3)!.Frames, exactMatch: false);
        IList<TileObject> ownShapes = Assert.IsType<IList<TileObject>>(tileset.GetDefinition(3)!.Collision, exactMatch: false);
        _ = Assert.Throws<NotSupportedException>(() => ownFrames[0] = new TileFrame(40, 0));
        _ = Assert.Throws<NotSupportedException>(() => ownShapes[0] = Shape(9));
        AssertFirst(tileset);
    }

    [Fact]
    public void ListsThatChange_AreReadOnce()
    {
        // Read a second time, each gives an item that would be refused, or another shape.
        FakeList<TileFrame> frames = new(new TileFrame(1, 100), new TileFrame(40, 0));
        FakeList<TileObject> shapes = new(Shape(1), Shape(9));
        FakeList<TileDefinition> definitions = new(new TileDefinition { Tile = 3, Frames = frames, Collision = shapes }, null!);

        AssertFirst(Tileset.Create(_sheet with { Tiles = definitions }));

        Assert.Equal(["Count", "0"], definitions.Reads);
        Assert.Equal(["Count", "0"], frames.Reads);
        Assert.Equal(["Count", "0"], shapes.Reads);
    }

    [Fact]
    public void ListThatThrows_ComesOutAsItIs()
    {
        InvalidOperationException error = new("The list is gone.");
        TilesetOptions[] lists =
        [
            _sheet with { Tiles = new FakeList<TileDefinition>(error) },
            _sheet with { Tiles = [new TileDefinition { Tile = 3, Frames = new FakeList<TileFrame>(error) }] },
            _sheet with { Tiles = [new TileDefinition { Tile = 3, Collision = new FakeList<TileObject>(error) }] },
        ];

        foreach (TilesetOptions options in lists)
        {
            Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Tileset.Create(options)));

            // The lists are read before anything is checked.
            Assert.Same(error, Assert.Throws<InvalidOperationException>(() => Tileset.Create(options with { Name = null! })));
        }
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void Create_InvalidOptions_Throws(string mistake)
    {
        TilesetOptions valid = _sheet with { Tiles = [new TileDefinition { Tile = 4 }, new TileDefinition { Tile = 2 }] };
        Mistake made = _mistakes.Single(candidate => candidate.Name == mistake);
        Assert.Equal(12, Tileset.Create(valid).TileCount);

        ArgumentException thrown = made.OutOfRange
            ? Assert.Throws<ArgumentOutOfRangeException>(() => Tileset.Create(made.Make(valid)))
            : Assert.Throws<ArgumentException>(() => Tileset.Create(made.Make(valid)));

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal($"{made.Message} (Parameter 'options')", thrown.Message);
    }

    [Fact]
    public void Create_Index_TwoBytesForEachTile()
    {
        // 65,536 tiles, so an index is by far the largest thing that is made.
        TilesetOptions none = TilesetTests.Sheet(256, 256, 1, 1, 0, 0);
        TilesetOptions one = none with { Tiles = [new TileDefinition { Tile = 9 }] };
        _ = Allocated(none) + Allocated(one);

        Assert.InRange(Allocated(none), 1, 10_000);
        Assert.InRange(Allocated(one), 131_072, 141_072);
    }

    [Fact]
    public void Create_Index_FourBytesOnlyAbove65535Definitions()
    {
        TileDefinition[] definitions = [.. Enumerable.Range(0, 65_536).Select(static tile => new TileDefinition { Tile = tile })];
        TilesetOptions all = TilesetTests.Sheet(256, 256, 1, 1, 0, 0) with { Tiles = definitions };
        TilesetOptions allButOne = all with { Tiles = definitions[..65_535] };
        _ = Allocated(all) + Allocated(allButOne);

        // The last definition brings its own copy, and two more bytes for each of the 65,536 tiles.
        Assert.InRange(Allocated(all) - Allocated(allButOne), 131_072, 141_072);
    }

    private static long Allocated(TilesetOptions options)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var tileset = Tileset.Create(options);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.KeepAlive(tileset);
        return allocated;
    }

    // Tile 3 with one frame and one shape, as the lists were when they were read first.
    private static void AssertFirst(Tileset tileset)
    {
        TileDefinition? definition = tileset.GetDefinition(3);
        Assert.NotNull(definition);
        Assert.Equal(new TileFrame(1, 100), Assert.Single(definition.Frames));
        Assert.Equal(1, Assert.Single(definition.Collision).Id);
        Assert.True(tileset.IsAnimated(3));
    }

    // The options with another second definition.
    private static TilesetOptions Second(TilesetOptions options, TileDefinition definition) => options with { Tiles = [options.Tiles[0], definition] };

    private static TileObject Shape(int id) => new(
        id: id,
        layer: -1,
        name: string.Empty,
        className: string.Empty,
        shape: TileObjectShape.Rectangle,
        position: Vector2.Zero,
        size: new Vector2(16, 8),
        rotation: 0,
        visible: true,
        tile: default,
        points: [],
        firstPoint: 0,
        pointCount: 0,
        properties: default);

    // A mistake to make in the options, and what is said about it. OutOfRange: it's a number outside its range.
    private sealed record Mistake(string Name, Func<TilesetOptions, TilesetOptions> Make, string Message, bool OutOfRange = false);

    // A list of one item that notes what is read of it. It gives another item each time it's read, or throws.
    private sealed class FakeList<T>(params T[] items) : IReadOnlyList<T>
    {
        private readonly Exception? _error;

        public FakeList(Exception error)
            : this() => _error = error;

        public List<string> Reads { get; } = [];

        public int Count
        {
            get
            {
                Reads.Add("Count");
                return 1;
            }
        }

        public T this[int index]
        {
            get
            {
                Reads.Add(index.ToString(CultureInfo.InvariantCulture));
                return _error is null ? items[Reads.Count(static read => read != "Count") - 1] : throw _error;
            }
        }

        public IEnumerator<T> GetEnumerator() => throw new NotSupportedException("Read by index.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
