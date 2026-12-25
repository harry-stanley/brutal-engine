using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The options of a tile map, and the ones that a map refuses (docs/design/tilemaps.md section 3).</summary>
public sealed class TilemapOptionsTests
{
    private const string Prefix = "tilemap 'ground': ";

    private static readonly Tileset _tileset = Tileset.Create(TilesetTests.Sheet(64, 32, 16, 16, 0, 0));

    private static readonly TilemapOptions _options = new()
    {
        TileWidth = 16,
        TileHeight = 8,
        Tilesets = [_tileset, _tileset, _tileset],
        Storage = new TilemapStorage { ChunkSize = 16, PixelsPerUnit = 2, Name = "ground" },
    };

    // One mistake each, in the order in which they are looked for.
    private static readonly Mistake[] _mistakes =
    [
        new("no width", static o => o with { TileWidth = 0 }, "TilemapOptions.TileWidth is 0, expected 1 to 4096"),
        new("too wide", static o => o with { TileWidth = 4_097 }, "TilemapOptions.TileWidth is 4097, expected 1 to 4096"),
        new("no height", static o => o with { TileHeight = -1 }, "TilemapOptions.TileHeight is -1, expected 1 to 4096"),
        new("too high", static o => o with { TileHeight = 4_097 }, "TilemapOptions.TileHeight is 4097, expected 1 to 4096"),
        new("no list", static o => o with { Tilesets = null! }, "TilemapOptions.Tilesets is null, expected a list, empty for no tilesets", OutOfRange: false),
        new(
            "too many tilesets",
            static o => o with { Tilesets = [null!, .. Enumerable.Repeat(_tileset, 256)] }, // the number comes before the entries
            "TilemapOptions.Tilesets has 257 tilesets, expected 0 to 256"),
        new("a tileset is null", static o => o with { Tilesets = [_tileset, null!, null!] }, "TilemapOptions.Tilesets[1] is null", OutOfRange: false),
        new("no storage", static o => o with { Storage = null! }, "TilemapOptions.Storage is null", OutOfRange: false, Prefix: ""),
        new("chunk size", static o => Store(o, static s => s with { ChunkSize = 24 }), "TilemapStorage.ChunkSize is 24, expected 8, 16, 32 or 64"),
        new("no pixels", static o => Store(o, static s => s with { PixelsPerUnit = 0 }), "TilemapStorage.PixelsPerUnit is 0, expected a finite number above 0"),
        new(
            "too few pixels",
            static o => Store(o, static s => s with { PixelsPerUnit = float.Epsilon }),
            "TilemapStorage.PixelsPerUnit is 1E-45, too small for cells of 16 x 8 texels: their size in world units isn't finite"),
        new(
            "no name",
            static o => Store(o, static s => s with { Name = null! }),
            "TilemapStorage.Name is null or empty, expected 1 to 64 characters",
            OutOfRange: false,
            Prefix: ""),
        new(
            "an empty name",
            static o => Store(o, static s => s with { Name = "" }),
            "TilemapStorage.Name is null or empty, expected 1 to 64 characters",
            OutOfRange: false,
            Prefix: ""),
        new(
            "a long name",
            static o => Store(o, static s => s with { Name = "a\n" + new string('g', 62) + "z" }),
            "TilemapStorage.Name has 65 characters, expected 1 to 64",
            OutOfRange: false,
            Prefix: "tilemap 'a\\u000A" + new string('g', 62) + "...': "),
    ];

    public static TheoryData<string> Mistakes => new(_mistakes.Select(static mistake => mistake.Name));

    [Fact]
    public void DefaultsAndEquality()
    {
        TilemapOptions options = new() { TileWidth = 16, TileHeight = 8 };

        Assert.NotNull(options.Tilesets);
        Assert.Empty(options.Tilesets);
        Assert.Equal(new TilemapStorage { ChunkSize = 32, PixelsPerUnit = 1, Allocator = null, Name = "Tilemap" }, options.Storage);

        // Each of these differs in one member; the last two are lists with the same tileset in them.
        TilemapOptions[] all =
        [
            options,
            options with { TileWidth = 8 },
            options with { TileHeight = 16 },
            options with { Storage = new TilemapStorage { ChunkSize = 8 } },
            options with { Storage = new TilemapStorage { PixelsPerUnit = 16 } },
            options with { Storage = new TilemapStorage { Name = "tilemap" } },
            options with { Storage = new TilemapStorage { Allocator = new HeapAllocator() } },
            options with { Tilesets = [_tileset] },
            options with { Tilesets = [_tileset] },
        ];
        Assert.Equal(all.Length, all.Distinct().Count());
        Assert.All(all, static one => Assert.Equal(one, one with { }));
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void InvalidOptions_Throw(string mistake)
    {
        Assert.Equal("ground", Make(_options).Name);

        Mistake made = _mistakes.Single(candidate => candidate.Name == mistake);
        AssertThrows(made.Make(_options), made.OutOfRange, made.Prefix + made.Problem);
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void SeveralMistakes_TheFirstIsThrown(string first)
    {
        // The last one is made first, so that one that replaces a value comes on top of the later ones. The name is wrong in
        // each, and mostly missing.
        TilemapOptions options = _options;
        int index = Array.FindIndex(_mistakes, candidate => candidate.Name == first);
        for (int i = _mistakes.Length - 1; i >= index; i--)
        {
            options = _mistakes[i].Make(options);
        }

        AssertThrows(options, _mistakes[index].OutOfRange, (first == "a long name" ? _mistakes[index].Prefix : "") + _mistakes[index].Problem);
    }

    [Fact]
    public void EarlierMistake_SaysTheNameAsItIs()
    {
        // A name that is wrong itself is cut, as in its own message.
        string name = new string('g', 64) + "z";

        AssertThrows(
            Store(_options, s => s with { Name = name }) with { TileWidth = 0 },
            outOfRange: true,
            $"tilemap '{new string('g', 64)}...': TilemapOptions.TileWidth is 0, expected 1 to 4096");
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(16, true)]
    [InlineData(32, true)]
    [InlineData(64, true)]
    [InlineData(-8, false)]
    [InlineData(0, false)]
    [InlineData(4, false)]
    [InlineData(24, false)]
    [InlineData(128, false)]
    [InlineData(int.MinValue, false)]
    public void ChunkSize_8To64ByDoubling(int size, bool allowed)
    {
        TilemapOptions options = Store(_options, s => s with { ChunkSize = size });
        if (allowed)
        {
            Assert.Equal(size, Make(options).ChunkSize);
        }
        else
        {
            AssertThrows(options, outOfRange: true, Invariant($"{Prefix}TilemapStorage.ChunkSize is {size}, expected 8, 16, 32 or 64"));
        }
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-1f)]
    [InlineData(-float.Epsilon)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void PixelsPerUnit_NotAFiniteNumberAbove0_Throws(float pixels)
    {
        AssertThrows(
            Store(_options, s => s with { PixelsPerUnit = pixels }),
            outOfRange: true,
            Invariant($"{Prefix}TilemapStorage.PixelsPerUnit is {pixels}, expected a finite number above 0"));
    }

    // 4,096 divided by the first number below is finite, and by the float before it infinite.
    [Theory]
    [InlineData(1.2037064E-35f, 4_096, 4_096, true)]
    [InlineData(1.2037062E-35f, 4_096, 1, false)] // only the width
    [InlineData(1.2037062E-35f, 1, 4_096, false)] // only the height
    [InlineData(1.2037062E-35f, 1, 1, true)]
    [InlineData(2.938737E-39f, 1, 1, true)]
    [InlineData(2.938736E-39f, 1, 1, false)]
    [InlineData(float.Epsilon, 1, 1, false)]
    [InlineData(0.1f, 16, 16, true)]
    [InlineData(float.MaxValue, 1, 1, true)]
    public void PixelsPerUnit_GivesACellAFiniteSize(float pixels, int tileWidth, int tileHeight, bool allowed)
    {
        TilemapOptions options = Store(_options, s => s with { PixelsPerUnit = pixels }) with { TileWidth = tileWidth, TileHeight = tileHeight };
        if (allowed)
        {
            Assert.Equal(pixels, Make(options).PixelsPerUnit);
            Assert.InRange(tileWidth / pixels, float.Epsilon, float.MaxValue);
        }
        else
        {
            AssertThrows(
                options,
                outOfRange: true,
                Invariant($"{Prefix}TilemapStorage.PixelsPerUnit is {pixels}, too small for cells of {tileWidth} x {tileHeight} texels: their size in world units isn't finite"));
        }
    }

    [Fact]
    public void LargestAndSmallest_AreAccepted()
    {
        Tilemap smallest = Make(new TilemapOptions { TileWidth = 1, TileHeight = 1, Storage = new TilemapStorage { Name = " " } });
        Assert.Equal((1, 1, " "), (smallest.TileWidth, smallest.TileHeight, smallest.Name));

        string name = "a\n" + new string('g', 62);
        Tilemap largest = Make(new TilemapOptions { TileWidth = 4_096, TileHeight = 4_096, Storage = new TilemapStorage { Name = name } });
        Assert.Equal((4_096, 4_096, name), (largest.TileWidth, largest.TileHeight, largest.Name));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(3, 0)]
    [InlineData(3, 1)]
    [InlineData(256, 255)]
    public void NullEntries_Throw(int count, int index)
    {
        Tileset[] tilesets = [.. Enumerable.Repeat(_tileset, count)];
        tilesets[index] = null!;

        AssertThrows(_options with { Tilesets = tilesets }, outOfRange: false, Invariant($"{Prefix}TilemapOptions.Tilesets[{index}] is null"));
    }

    [Fact]
    public void Tilesets_AreReadOnceInTheirTurn()
    {
        // Read a second time, the list has nothing but nulls.
        FakeList tilesets = new(2, _tileset, _tileset);
        Assert.Equal(2, Make(_options with { Tilesets = tilesets }).TilesetCount);
        Assert.Equal(["Count", "0", "1"], tilesets.Reads);

        // Neither a cell that is too wide nor too many tilesets need the tilesets themselves.
        FakeList unread = new(257);
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => Make(_options with { Tilesets = unread, TileWidth = 0 }));
        Assert.Empty(unread.Reads);
        AssertThrows(_options with { Tilesets = unread }, outOfRange: true, $"{Prefix}TilemapOptions.Tilesets has 257 tilesets, expected 0 to 256");
        Assert.Equal(["Count"], unread.Reads);
        AssertThrows(_options with { Tilesets = new FakeList(-1) }, outOfRange: true, $"{Prefix}TilemapOptions.Tilesets has -1 tilesets, expected 0 to 256");
    }

    [Fact]
    public void ListThatThrows_ComesOutAsItIs()
    {
        // It says that it has a tileset more than it does. The storage would be the next mistake.
        FakeList tilesets = new(2, _tileset);

        _ = Assert.Throws<IndexOutOfRangeException>(() => Make(_options with { Tilesets = tilesets, Storage = null! }));
    }

    private static Tilemap Make(TilemapOptions options) => new(options);

    private static TilemapOptions Store(TilemapOptions options, Func<TilemapStorage, TilemapStorage> change) =>
        options.Storage is null ? options : options with { Storage = change(options.Storage) };

    private static void AssertThrows(TilemapOptions options, bool outOfRange, string message)
    {
        // A culture that writes numbers its own way: a message must not depend on it.
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        changed.NumberFormat.NumberDecimalSeparator = ",";
        ArgumentException thrown;
        try
        {
            CultureInfo.CurrentCulture = changed;
            thrown = outOfRange
                ? Assert.Throws<ArgumentOutOfRangeException>(() => Make(options))
                : Assert.Throws<ArgumentException>(() => Make(options));
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal($"{message} (Parameter 'options')", thrown.Message);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // A mistake to make in the options, and what is said about it. OutOfRange: it's a number outside what is allowed.
    private sealed record Mistake(
        string Name,
        Func<TilemapOptions, TilemapOptions> Make,
        string Problem,
        bool OutOfRange = true,
        string Prefix = TilemapOptionsTests.Prefix);

    // A list that says how many items it has, notes what is read of it, and gives each of its items once.
    private sealed class FakeList(int count, params Tileset[] items) : IReadOnlyList<Tileset>
    {
        public List<string> Reads { get; } = [];

        public int Count
        {
            get
            {
                Reads.Add("Count");
                return count;
            }
        }

        public Tileset this[int index]
        {
            get
            {
                Reads.Add(index.ToString(CultureInfo.InvariantCulture));
                Tileset item = items[index];
                items[index] = null!;
                return item;
            }
        }

        public IEnumerator<Tileset> GetEnumerator() => throw new NotSupportedException("Read by index.");

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
