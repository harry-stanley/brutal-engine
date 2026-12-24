using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Graphics;
using BrutalEngine.Tilemaps.Internal;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The grid that a tileset's options give, and the options it refuses (docs/design/tilemaps.md section 2).</summary>
public sealed class TilesetGridTests
{
    // Tiled's own example, 8 x 4 tiles. The definitions hold the lowest and the highest tile and duration.
    private static readonly TilesetOptions _sheet = Sheet(137, 69, 16, 16, 1, 1) with
    {
        Tiles =
        [
            new TileDefinition { Tile = 0 },
            new TileDefinition { Tile = 31, Class = "Lava" },
            new TileDefinition { Tile = 5, Frames = [new TileFrame(31, 1), new TileFrame(0, 86_400_000), new TileFrame(5, 100)] },
            new TileDefinition { Tile = 7 },
        ],
    };

    // One mistake each, in the order in which they are looked for.
    private static readonly Mistake[] _mistakes =
    [
        new("no texture", static o => o with { Texture = null! }, "Texture is null"),
        new(
            "another format",
            static o => o with { Texture = TestTextures.Create(137, 69, TextureFormat.Rgba8Unorm) },
            "Texture has the format Rgba8Unorm, expected Rgba8UnormSrgb"),
        new("tile width", static o => o with { TileWidth = 0 }, "TileWidth is 0, expected 1 to 4096", OutOfRange: true),
        new("tile height", static o => o with { TileHeight = 0 }, "TileHeight is 0, expected 1 to 4096", OutOfRange: true),
        new("margin", static o => o with { Margin = -1 }, "Margin is -1, expected 0 to 4096", OutOfRange: true),
        new("spacing", static o => o with { Spacing = -1 }, "Spacing is -1, expected 0 to 4096", OutOfRange: true),
        new(
            "no tile fits",
            static o => o with { TileWidth = 137 },
            "TileWidth and TileHeight are 137 x 16 texels, but no tile of that size fits the texture of 137 x 69 texels with a margin of 1"),
        new("negative columns", static o => o with { Columns = -1 }, "Columns is -1, expected 1 or more, or 0 for as many as fit", OutOfRange: true),
        new(
            "a column too many",
            static o => o with { Columns = 9 },
            "Columns is 9, so the last column ends at texel 153, but the texture is 137 texels wide"),
        new("negative count", static o => o with { TileCount = -1 }, "TileCount is -1, expected 1 to 65536, or 0 for every tile that fits", OutOfRange: true),
        new("count", static o => o with { TileCount = 65_537 }, "TileCount is 65537, expected 1 to 65536, or 0 for every tile that fits", OutOfRange: true),
        new(
            "a tile too many",
            static o => o with { TileCount = 33 },
            "TileCount is 33, so the last of 5 rows ends at texel 85, but the texture is 69 texels high"),
        new("offset x", static o => o with { OffsetX = 65_537 }, "OffsetX is 65537, expected -65536 to 65536", OutOfRange: true),
        new("offset y", static o => o with { OffsetY = 65_537 }, "OffsetY is 65537, expected -65536 to 65536", OutOfRange: true),
        new("no list", static o => o with { Tiles = null! }, "Tiles is null, expected a list, empty for no definitions"),
        new("no definition", static o => Define(o, 2, static _ => null!), "Tiles[2] is null"),
        new("tile below", static o => Define(o, 2, static d => d with { Tile = -1 }), "Tiles[2].Tile is -1, expected 0 to 31", OutOfRange: true),
        new("tile above", static o => Define(o, 2, static d => d with { Tile = 32 }), "Tiles[2].Tile is 32, expected 0 to 31", OutOfRange: true),
        new("tile described twice", static o => Define(o, 2, static d => d with { Tile = 31 }), "Tiles[2].Tile is 31, which Tiles[1] describes already"),
        new("no class", static o => Define(o, 2, static d => d with { Class = null! }), "Tiles[2].Class is null, expected a text, empty for no class"),
        new(
            "no frame list",
            static o => Define(o, 2, static d => d with { Frames = null! }),
            "Tiles[2].Frames is null, expected a list, empty for a tile that isn't animated"),
        new(
            "a frame too many",
            static o => Define(o, 2, static d => d with { Frames = [.. Enumerable.Repeat(new TileFrame(32, 0), 1_025)] }),
            "Tiles[2].Frames has 1025 frames, expected at most 1024",
            OutOfRange: true),
        new("frame tile below", static o => Frame(o, 1, static f => f with { Tile = -1 }), "Tiles[2].Frames[1].Tile is -1, expected 0 to 31", OutOfRange: true),
        new("frame tile above", static o => Frame(o, 1, static f => f with { Tile = 32 }), "Tiles[2].Frames[1].Tile is 32, expected 0 to 31", OutOfRange: true),
        new("frame too short", static o => Frame(o, 1, static f => f with { DurationMs = 0 }), "Tiles[2].Frames[1].DurationMs is 0, expected 1 to 86400000", OutOfRange: true),
        new(
            "frame too long",
            static o => Frame(o, 1, static f => f with { DurationMs = 86_400_001 }),
            "Tiles[2].Frames[1].DurationMs is 86400001, expected 1 to 86400000",
            OutOfRange: true),
        new("later frame", static o => Frame(o, 2, static f => f with { Tile = 40 }), "Tiles[2].Frames[2].Tile is 40, expected 0 to 31", OutOfRange: true),
        new("later definition of a described tile", static o => Define(o, 3, static d => d with { Tile = 31 }), "Tiles[3].Tile is 31, which Tiles[1] describes already"),
        new("later definition", static o => Define(o, 3, static d => d with { Tile = 40 }), "Tiles[3].Tile is 40, expected 0 to 31", OutOfRange: true),
    ];

    public static TheoryData<string> Mistakes => new(_mistakes.Select(static mistake => mistake.Name));

    // Worked out by hand: a run of n tiles ends at margin + n * tile + (n - 1) * spacing.
    [Theory]
    [InlineData(137, 69, 16, 16, 1, 1, 8, 32)] // Tiled's own example
    [InlineData(136, 68, 16, 16, 1, 1, 8, 32)] // the last tile ends at the edge, on both axes
    [InlineData(135, 68, 16, 16, 1, 1, 7, 28)] // one texel less
    [InlineData(136, 67, 16, 16, 1, 1, 8, 24)]
    [InlineData(128, 64, 16, 16, 0, 0, 8, 32)] // the same without margin and spacing
    [InlineData(127, 64, 16, 16, 0, 0, 7, 28)]
    [InlineData(128, 63, 16, 16, 0, 0, 8, 24)]
    [InlineData(143, 79, 16, 16, 0, 0, 8, 32)] // a partly covered column and row
    [InlineData(36, 20, 16, 16, 4, 0, 2, 2)] // a margin only
    [InlineData(34, 52, 16, 16, 0, 2, 2, 6)] // spacing only
    [InlineData(100, 90, 16, 24, 3, 5, 4, 12)] // 4 columns end at 82, 5 at 103; 3 rows at 85, 4 at 114
    [InlineData(1, 1, 1, 1, 0, 0, 1, 1)]
    [InlineData(17, 17, 16, 16, 1, 4_096, 1, 1)] // one tile needs no spacing
    [InlineData(16_384, 16_384, 4_096, 4_096, 0, 0, 4, 16)]
    [InlineData(16_384, 16_384, 4_096, 4_096, 4_096, 4_096, 2, 4)] // every range at its end: 2 tiles end at 16,384
    [InlineData(16_383, 16_384, 4_096, 4_096, 4_096, 4_096, 1, 2)]
    public void Resolve_CountsWholeTiles(int width, int height, int tileWidth, int tileHeight, int margin, int spacing, int columns, int tileCount)
    {
        TilesetOptions options = Sheet(width, height, tileWidth, tileHeight, margin, spacing);

        Assert.Equal(new TilesetGrid(columns, tileCount), TilesetGrid.Resolve(options));
    }

    [Theory]
    [InlineData(137, 16, 1)] // one texel too wide behind the margin
    [InlineData(16, 69, 1)]
    [InlineData(16, 16, 122)]
    [InlineData(1, 1, 4_096)]
    public void Resolve_NoTileFits_Throws(int tileWidth, int tileHeight, int margin)
    {
        AssertThrows<ArgumentException>(
            Sheet(137, 69, tileWidth, tileHeight, margin, 1),
            Invariant($"TileWidth and TileHeight are {tileWidth} x {tileHeight} texels, but no tile of that size fits the texture of 137 x 69 texels with a margin of {margin}"));
    }

    // The sheet has room for 8 x 4 tiles.
    [Theory]
    [InlineData(8, 0, 8, 32)]
    [InlineData(7, 0, 7, 28)]
    [InlineData(1, 0, 1, 4)]
    [InlineData(0, 32, 8, 32)]
    [InlineData(0, 25, 8, 25)] // the last row has one tile
    [InlineData(0, 1, 8, 1)]
    [InlineData(8, 32, 8, 32)]
    [InlineData(3, 12, 3, 12)]
    [InlineData(3, 10, 3, 10)]
    public void Resolve_GivenNumbers(int givenColumns, int givenCount, int columns, int tileCount)
    {
        TilesetOptions options = _sheet with { Columns = givenColumns, TileCount = givenCount, Tiles = [] };

        Assert.Equal(new TilesetGrid(columns, tileCount), TilesetGrid.Resolve(options));
    }

    [Theory]
    [InlineData(9, 1, "Columns is 9, so the last column ends at texel 153, but the texture is 137 texels wide")]
    [InlineData(0, 33, "TileCount is 33, so the last of 5 rows ends at texel 85, but the texture is 69 texels high")]
    [InlineData(3, 13, "TileCount is 13, so the last of 5 rows ends at texel 85, but the texture is 69 texels high")]
    [InlineData(1, 32, "TileCount is 32, so the last of 32 rows ends at texel 544, but the texture is 69 texels high")]
    public void Resolve_GivenNumbersDoNotFit_Throws(int columns, int tileCount, string problem)
    {
        AssertThrows<ArgumentException>(_sheet with { Columns = columns, TileCount = tileCount }, problem);
    }

    [Fact]
    public void TilesNotSquare_EachEdgeFromItsOwnSize()
    {
        // Room for 4 x 3 tiles: 4 columns end at 82, 5 at 103; 3 rows end at 85, 4 at 114.
        TilesetOptions options = Sheet(100, 90, 16, 24, 3, 5);

        AssertThrows<ArgumentException>(options with { Columns = 5 }, "Columns is 5, so the last column ends at texel 103, but the texture is 100 texels wide");
        AssertThrows<ArgumentException>(options with { TileCount = 13 }, "TileCount is 13, so the last of 4 rows ends at texel 114, but the texture is 90 texels high");
    }

    [Fact]
    public void LastRowNotFull_OnlyItsTilesCanBeNamed()
    {
        // The texture has room for tile 31, but the tileset ends before it.
        AssertThrows<ArgumentOutOfRangeException>(_sheet with { TileCount = 31 }, "Tiles[1].Tile is 31, expected 0 to 30");
        AssertThrows<ArgumentOutOfRangeException>(
            _sheet with { TileCount = 31, Tiles = [new TileDefinition { Tile = 30, Frames = [new TileFrame(30, 1), new TileFrame(31, 1)] }] },
            "Tiles[0].Frames[1].Tile is 31, expected 0 to 30");
    }

    [Fact]
    public void EveryOtherFormat_Throws()
    {
        foreach (TextureFormat format in Enum.GetValues<TextureFormat>())
        {
            // A texture as an asset never has the format Undefined.
            if (format is not (TextureFormat.Undefined or TextureFormat.Rgba8UnormSrgb))
            {
                AssertThrows<ArgumentException>(
                    _sheet with { Texture = TestTextures.Create(137, 69, format) },
                    Invariant($"Texture has the format {format}, expected Rgba8UnormSrgb"));
            }
        }
    }

    [Fact]
    public void TooManyTiles_NeedACount()
    {
        // 256 x 256 = 65,536 tiles of one texel, and a column more.
        TilesetOptions tooMany = Sheet(257, 256, 1, 1, 0, 0);

        Assert.Equal(new TilesetGrid(256, 65_536), TilesetGrid.Resolve(Sheet(256, 256, 1, 1, 0, 0)));
        AssertThrows<ArgumentException>(tooMany, "TileCount is 0 for every tile that fits, but 65792 fit; give a count of 1 to 65536");
        Assert.Equal(new TilesetGrid(257, 65_536), TilesetGrid.Resolve(tooMany with { TileCount = 65_536 }));
        Assert.Equal(new TilesetGrid(255, 65_280), TilesetGrid.Resolve(tooMany with { Columns = 255 }));

        // Looked for after the columns and before the offsets.
        AssertThrows<ArgumentException>(tooMany with { Columns = 258 }, "Columns is 258, so the last column ends at texel 258, but the texture is 257 texels wide");
        AssertThrows<ArgumentException>(tooMany with { OffsetX = 65_537 }, "TileCount is 0 for every tile that fits, but 65792 fit; give a count of 1 to 65536");
    }

    [Fact]
    public void LargestNumbers_DoNotOverflow()
    {
        TilesetOptions ends = Sheet(16_384, 16_384, 4_096, 4_096, 4_096, 4_096);
        AssertThrows<ArgumentException>(
            ends with { Columns = int.MaxValue },
            "Columns is 2147483647, so the last column ends at texel 17592186036224, but the texture is 16384 texels wide");
        AssertThrows<ArgumentException>(
            ends with { Columns = 1, TileCount = 65_536 },
            "TileCount is 65536, so the last of 65536 rows ends at texel 536870912, but the texture is 16384 texels high");

        // A texture as an asset can have any size.
        TilesetOptions huge = Sheet(int.MaxValue, int.MaxValue, 1, 1, 0, 0);
        AssertThrows<ArgumentException>(huge, "TileCount is 0 for every tile that fits, but 4611686014132420609 fit; give a count of 1 to 65536");
        Assert.Equal(new TilesetGrid(int.MaxValue, 65_536), TilesetGrid.Resolve(huge with { TileCount = 65_536 }));
        Assert.Equal(
            new TilesetGrid(262_144, 65_536),
            TilesetGrid.Resolve(huge with { TileWidth = 4_096, TileHeight = 4_096, Spacing = 4_096, TileCount = 65_536 }));
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void InvalidOptions_Throw(string mistake)
    {
        Assert.Equal(new TilesetGrid(8, 32), TilesetGrid.Resolve(_sheet));

        Mistake made = _mistakes.Single(candidate => candidate.Name == mistake);
        AssertThrows(made.Make(_sheet), made);
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void SeveralMistakes_TheFirstIsThrown(string first)
    {
        // The last one is made first, so that one that replaces a whole list, or a value, comes on top of the later ones.
        TilesetOptions options = _sheet;
        int index = Array.FindIndex(_mistakes, candidate => candidate.Name == first);
        for (int i = _mistakes.Length - 1; i >= index; i--)
        {
            options = _mistakes[i].Make(options);
        }

        AssertThrows(options, _mistakes[index]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoName_Throws(string? name)
    {
        // There is no texture either: the name is checked first.
        ArgumentException thrown = Assert.Throws<ArgumentException>(
            () => TilesetGrid.Resolve(_sheet with { Name = name!, Texture = null! }));

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal("TilesetOptions.Name is null or empty, expected 1 to 256 characters (Parameter 'options')", thrown.Message);
    }

    [Fact]
    public void Name_1To256Characters_CutInMessages()
    {
        string name = "a\n" + new string('g', 254);
        string shown = "a\\u000A" + new string('g', 62) + "...";

        Assert.Equal(new TilesetGrid(8, 32), TilesetGrid.Resolve(_sheet with { Name = "g" }));
        Assert.Equal(new TilesetGrid(8, 32), TilesetGrid.Resolve(_sheet with { Name = name }));
        AssertThrows<ArgumentOutOfRangeException>(_sheet with { Name = name, OffsetX = 65_537 }, "OffsetX is 65537, expected -65536 to 65536", shown);
        AssertThrows<ArgumentException>(_sheet with { Name = name + "g", Texture = null! }, "Name has 257 characters, expected 1 to 256", shown);
    }

    [Theory]
    [InlineData(nameof(TilesetOptions.TileWidth), 1, 4_096)]
    [InlineData(nameof(TilesetOptions.TileHeight), 1, 4_096)]
    [InlineData(nameof(TilesetOptions.Margin), 0, 4_096)]
    [InlineData(nameof(TilesetOptions.Spacing), 0, 4_096)]
    [InlineData(nameof(TilesetOptions.OffsetX), -65_536, 65_536)]
    [InlineData(nameof(TilesetOptions.OffsetY), -65_536, 65_536)]
    public void Ranges_BothEnds(string member, int lowest, int highest)
    {
        // One tile, in a texture with room for the largest size, margin and spacing.
        TilesetOptions options = Sheet(16_384, 16_384, 1, 1, 0, 0) with { TileCount = 1 };

        foreach (int value in (int[])[lowest, highest])
        {
            Assert.Equal(1, TilesetGrid.Resolve(With(options, member, value)).TileCount);
        }

        foreach (int value in (int[])[lowest - 1, highest + 1, int.MinValue, int.MaxValue])
        {
            AssertThrows<ArgumentOutOfRangeException>(
                With(options, member, value),
                Invariant($"{member} is {value}, expected {lowest} to {highest}"));
        }
    }

    [Fact]
    public void Frames_AtMost1024()
    {
        TilesetOptions options = Define(_sheet, 2, static d => d with { Frames = [.. Enumerable.Repeat(new TileFrame(5, 1), 1_024)] });

        Assert.Equal(new TilesetGrid(8, 32), TilesetGrid.Resolve(options));
    }

    [Fact]
    public void Lists_AreReadOnce()
    {
        ReadList<TileFrame> frames = new([new TileFrame(1, 100), new TileFrame(2, 100)]);
        ReadList<TileDefinition> tiles = new([new TileDefinition { Tile = 3, Frames = frames }, new TileDefinition { Tile = 4 }]);

        Assert.Equal(new TilesetGrid(8, 32), TilesetGrid.Resolve(_sheet with { Tiles = tiles }));
        Assert.Equal(["Count", "0", "1"], frames.Reads);
        Assert.Equal(["Count", "0", "1"], tiles.Reads);
    }

    [Fact]
    public void ListThatThrows_ComesOutAsItIs()
    {
        // Both lists say that they have an item more than they do, as one that shrinks in between.
        ReadList<TileFrame> frames = new([new TileFrame(1, 100)], extra: 1);
        ReadList<TileDefinition> tiles = new([new TileDefinition { Tile = 3 }], extra: 1);

        _ = Assert.Throws<IndexOutOfRangeException>(() => TilesetGrid.Resolve(_sheet with { Tiles = [new TileDefinition { Tile = 3, Frames = frames }] }));
        _ = Assert.Throws<IndexOutOfRangeException>(() => TilesetGrid.Resolve(_sheet with { Tiles = tiles }));
    }

    private static TilesetOptions Sheet(int width, int height, int tileWidth, int tileHeight, int margin, int spacing) => new()
    {
        Name = "ground",
        Texture = TestTextures.Create(width, height),
        TileWidth = tileWidth,
        TileHeight = tileHeight,
        Margin = margin,
        Spacing = spacing,
    };

    private static TilesetOptions With(TilesetOptions options, string member, int value) => member switch
    {
        nameof(TilesetOptions.TileWidth) => options with { TileWidth = value },
        nameof(TilesetOptions.TileHeight) => options with { TileHeight = value },
        nameof(TilesetOptions.Margin) => options with { Margin = value },
        nameof(TilesetOptions.Spacing) => options with { Spacing = value },
        nameof(TilesetOptions.OffsetX) => options with { OffsetX = value },
        nameof(TilesetOptions.OffsetY) => options with { OffsetY = value },
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, "Not a member with a range."),
    };

    // The options with one definition changed.
    private static TilesetOptions Define(TilesetOptions options, int index, Func<TileDefinition, TileDefinition> change) =>
        options with { Tiles = [.. options.Tiles.Select((definition, i) => i == index ? change(definition) : definition)] };

    // The options with one frame of the third definition changed.
    private static TilesetOptions Frame(TilesetOptions options, int index, Func<TileFrame, TileFrame> change) =>
        Define(options, 2, definition => definition with { Frames = [.. definition.Frames.Select((frame, i) => i == index ? change(frame) : frame)] });

    private static void AssertThrows(TilesetOptions options, Mistake mistake)
    {
        if (mistake.OutOfRange)
        {
            AssertThrows<ArgumentOutOfRangeException>(options, mistake.Problem);
        }
        else
        {
            AssertThrows<ArgumentException>(options, mistake.Problem);
        }
    }

    private static void AssertThrows<T>(TilesetOptions options, string problem, string shownName = "ground")
        where T : ArgumentException
    {
        // A culture that writes numbers its own way: a message must not depend on it.
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        T thrown;
        try
        {
            CultureInfo.CurrentCulture = changed;
            thrown = Assert.Throws<T>(() => TilesetGrid.Resolve(options));
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal($"tileset '{shownName}': TilesetOptions.{problem} (Parameter 'options')", thrown.Message);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // A mistake to make in the sheet's options, and what is said about it. OutOfRange: it's a number outside its range.
    private sealed record Mistake(string Name, Func<TilesetOptions, TilesetOptions> Make, string Problem, bool OutOfRange = false);

    // Notes what is read of it.
    private sealed class ReadList<T>(T[] items, int extra = 0) : IReadOnlyList<T>
    {
        public List<string> Reads { get; } = [];

        public int Count
        {
            get
            {
                Reads.Add("Count");
                return items.Length + extra;
            }
        }

        public T this[int index]
        {
            get
            {
                Reads.Add(index.ToString(CultureInfo.InvariantCulture));
                return items[index];
            }
        }

        public IEnumerator<T> GetEnumerator() => throw new NotSupportedException("Read by index.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
