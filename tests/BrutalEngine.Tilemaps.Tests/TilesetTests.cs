using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Core;
using BrutalEngine.Rendering2D;
using CsCheck;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// A tileset's numbers and where its tiles lie (docs/design/tilemaps.md section 2). <c>TilesetGridTests</c> has the grid,
/// <c>TilesetDefinitionTests</c> what a tileset knows about single tiles.
/// </summary>
public sealed class TilesetTests
{
    private const int ThreadCount = 8;
    private const int Rounds = 1_000;

    // Room for 4 x 3 tiles: 4 columns end at texel 82 of 100, 3 rows at 85 of 90.
    private static readonly TilesetOptions _sheet = Sheet(100, 90, 16, 24, 3, 5) with { OffsetX = -7, OffsetY = 9 };

    // Bounds every wait, so a hang fails its row.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    // One axis of a random grid: a tile's size, the tiles there is room for, texels behind them, and whether the texture's
    // size is rounded up to a power of two, which can make room for more tiles.
    private static readonly Gen<(int Tile, int Tiles, int Behind, bool PowerOfTwo)> _axis =
        Gen.Select(Gen.Int[1, 12], Gen.Int[1, 8], Gen.Int[0, 15], Gen.Bool);

    [Theory]
    [InlineData(0, 0, false, 4, 12)]
    [InlineData(3, 7, true, 3, 7)]
    public void Create_ResolvesEveryProperty(int givenColumns, int givenCount, bool byHandle, int columns, int tileCount)
    {
        // Only a database gives out handles that aren't null.
        AssetHandle<TextureAsset> handle = byHandle ? Unsafe.BitCast<Handle, AssetHandle<TextureAsset>>(new Handle(3, 1)) : default;

        var tileset = Tileset.Create(_sheet with { Columns = givenColumns, TileCount = givenCount, TextureHandle = handle });

        Assert.Equal("ground", tileset.Name);
        Assert.Equal(handle, tileset.TextureHandle);
        Assert.Same(byHandle ? null : _sheet.Texture, tileset.Texture);
        Assert.Equal((100, 90), (tileset.TextureWidth, tileset.TextureHeight));
        Assert.Equal((16, 24), (tileset.TileWidth, tileset.TileHeight));
        Assert.Equal((columns, tileCount), (tileset.Columns, tileset.TileCount));
        Assert.Equal((3, 5), (tileset.Margin, tileset.Spacing));
        Assert.Equal((-7, 9), (tileset.OffsetX, tileset.OffsetY));
    }

    [Fact]
    public void Create_NullOptions_Throws()
    {
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => Tileset.Create(null!)).ParamName);
    }

    // A tile and the gap behind it are 21 x 29 texels.
    [Theory]
    [InlineData(0, 3, 3)]
    [InlineData(1, 24, 3)]
    [InlineData(3, 66, 3)] // the end of the first row
    [InlineData(4, 3, 32)] // the start of the second
    [InlineData(11, 66, 61)]
    public void GetTexels_MatchesTheTable(int tile, int x, int y)
    {
        Assert.Equal(new TexelRect(x, y, 16, 24), Tileset.Create(_sheet).GetTexels(tile));
    }

    // Worked out with fractions: the start and the end divided by the size, each rounded to a float, and their difference.
    [Theory]
    [InlineData(100, 16, 3, 5, 1, 0.24f, 0.16000001f)] // 24 to 40
    [InlineData(100, 16, 3, 5, 3, 0.66f, 0.15999997f)] // 66 to 82
    [InlineData(44, 8, 1, 0, 0, 0.022727273f, 0.18181819f)] // 1 to 9
    [InlineData(44, 8, 1, 0, 1, 0.20454545f, 0.18181817f)] // 9 to 17
    [InlineData(16_777_219, 4_093, 0, 0, 1, 0.00024396177f, 0.00024396177f)] // a size that a float doesn't hold
    [InlineData(16_777_219, 4_093, 0, 0, 3, 0.0007318853f, 0.00024396175f)]
    public void GetUv_RoundsEachEdgeOnce(int size, int tileSize, int margin, int spacing, int tile, float start, float length)
    {
        // One row of tiles and one column.
        Rect2D across = Tileset.Create(Sheet(size, margin + tileSize, tileSize, tileSize, margin, spacing)).GetUv(tile);
        Rect2D down = Tileset.Create(Sheet(margin + tileSize, size, tileSize, tileSize, margin, spacing)).GetUv(tile);

        Assert.Equal((start, length), (across.X, across.Width));
        Assert.Equal((start, length), (down.Y, down.Height));
    }

    [Fact]
    public void GetUv_FarEdge_CanBeOneStepBesideTheNeighbour()
    {
        // The two tiles touch at texel 9 of 44.
        var tileset = Tileset.Create(Sheet(44, 44, 8, 8, 1, 0));

        Assert.Equal((0.20454547f, 0.20454545f), (tileset.GetUv(0).MaxX, tileset.GetUv(1).X));
        Assert.Equal((0.20454547f, 0.20454545f), (tileset.GetUv(0).MaxY, tileset.GetUv(tileset.Columns).Y));
    }

    [Fact]
    public void RandomGrids_CoverWithoutOverlap()
    {
        Gen.Select(_axis, _axis, Gen.Int[0, 6], Gen.OneOf(Gen.Const(0), Gen.Int[1, 4]), Gen.Int[0, 5]).Sample((across, down, margin, spacing, fewer) =>
        {
            int width = Texels(across, margin, spacing);
            int height = Texels(down, margin, spacing);
            TilesetOptions options = Sheet(width, height, across.Tile, down.Tile, margin, spacing);

            // A last row that isn't full, too.
            var tileset = Tileset.Create(options with { TileCount = Math.Max(1, Tileset.Create(options).TileCount - fewer) });
            bool[] covered = new bool[width * height];
            for (int tile = 0; tile < tileset.TileCount; tile++)
            {
                TexelRect texels = tileset.GetTexels(tile);
                Assert.Equal((across.Tile, down.Tile), (texels.Width, texels.Height));
                Assert.InRange(texels.X, 0, width - texels.Width);
                Assert.InRange(texels.Y, 0, height - texels.Height);
                for (int i = 0; i < texels.Width * texels.Height; i++)
                {
                    int texel = ((texels.Y + (i / texels.Width)) * width) + texels.X + (i % texels.Width);
                    Assert.False(covered[texel], "Two tiles share a texel.");
                    covered[texel] = true;
                }

                AssertUv(tileset, tile, texels);
            }
        });
    }

    [Fact]
    public void ExactFit_EndsAtOne()
    {
        for (int tile = 1; tile <= 24; tile++)
        {
            for (int tiles = 1; tiles <= 24; tiles++)
            {
                for (int gap = 0; gap <= 1; gap++)
                {
                    // As a margin and as spacing. The tiles are one texel higher than wide.
                    var tileset = Tileset.Create(Sheet(tiles * (tile + gap), tiles * (tile + 1 + gap), tile, tile + 1, gap, gap));
                    Rect2D last = tileset.GetUv(tileset.TileCount - 1);

                    Assert.Equal(tiles * tiles, tileset.TileCount);
                    Assert.Equal((1f, 1f), (last.MaxX, last.MaxY));
                }
            }
        }
    }

    // The texture has room for tile 11, but the tileset ends before it.
    [Theory]
    [InlineData(-1)]
    [InlineData(11)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void Lookups_OutOfRange_Throw(int tile)
    {
        TilesetOptions options = _sheet with { Name = "a\n" + new string('g', 254), TileCount = 11 };
        string message = string.Create(
            CultureInfo.InvariantCulture,
            $"tileset 'a\\u000A{new string('g', 62)}...': tile is {tile}, expected 0 to 10 (the tileset has 11 tiles) (Parameter 'tile')");

        foreach (Tileset tileset in (Tileset[])[Tileset.Create(options), Tileset.Create(options with { Tiles = [new TileDefinition { Tile = 1 }] })])
        {
            Action[] lookups =
            [
                () => _ = tileset.GetTexels(tile),
                () => _ = tileset.GetUv(tile),
                () => _ = tileset.GetDefinition(tile),
                () => _ = tileset.IsAnimated(tile),
            ];
            foreach (Action lookup in lookups)
            {
                ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture(lookup);

                Assert.Equal("tile", thrown.ParamName);
                Assert.Equal(message, thrown.Message);
            }
        }
    }

    // This many definitions have an index of their own kind.
    [Theory]
    [InlineData(-1)]
    [InlineData(65_536)]
    public void GetDefinition_OutOfRange_ADefinitionForEachTile_Throws(int tile)
    {
        var tileset = Tileset.Create(Sheet(256, 256, 1, 1, 0, 0) with { Tiles = [.. Enumerable.Range(0, 65_536).Select(static id => new TileDefinition { Tile = id })] });

        ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture(() => _ = tileset.GetDefinition(tile));

        Assert.Equal("tile", thrown.ParamName);
    }

    [Fact]
    public void Lookups_DoNotAllocate()
    {
        // No definition, some, and one for each of 65,536 tiles: each of the three finds a definition in another way.
        Tileset[] tilesets =
        [
            Tileset.Create(_sheet),
            Tileset.Create(_sheet with { Tiles = [new TileDefinition { Tile = 1 }, new TileDefinition { Tile = 2, Frames = [new TileFrame(3, 100)] }] }),
            Tileset.Create(Sheet(256, 256, 1, 1, 0, 0) with { Tiles = [.. Enumerable.Range(0, 65_536).Select(static tile => new TileDefinition { Tile = tile })] }),
        ];

        // Warmed up first, so first-use runtime work stays out of the window.
        _ = Exercise(tilesets, 4);
        long before = GC.GetAllocatedBytesForCurrentThread();
        float checksum = Exercise(tilesets, Rounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Lookups_FromSeveralThreads()
    {
        // The threads read tilesets that nobody has read before, and know from another one what to expect.
        TilesetOptions options = _sheet with { Tiles = [new TileDefinition { Tile = 7, Frames = [new TileFrame(3, 100)] }, new TileDefinition { Tile = 2 }] };
        Reading[] expected = ReadAll(Tileset.Create(options));
        Assert.Equal((7, true), (expected[7].Defined, expected[7].Animated));
        Tileset[] tilesets = [.. Enumerable.Range(0, 200).Select(_ => Tileset.Create(options))];
        using Barrier start = new(ThreadCount);
        ConcurrentQueue<string> failures = [];
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        Thread[] readers =
        [
            .. Enumerable.Range(0, ThreadCount).Select(_ => new Thread(() =>
            {
                try
                {
                    Assert.True(start.SignalAndWait(_timeout, cancellation));
                    foreach (Tileset tileset in tilesets)
                    {
                        Assert.Equal(expected, ReadAll(tileset));
                    }
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception.ToString());
                }
            })
            { IsBackground = true }),
        ];
        Array.ForEach(readers, static reader => reader.Start());

        Assert.All(readers, static reader => Assert.True(reader.Join(_timeout)));
        Assert.Empty(failures);
    }

    // The options of a tileset called "ground", with nothing but a grid.
    internal static TilesetOptions Sheet(int width, int height, int tileWidth, int tileHeight, int margin, int spacing) => new()
    {
        Name = "ground",
        Texture = TestTextures.Create(width, height),
        TileWidth = tileWidth,
        TileHeight = tileHeight,
        Margin = margin,
        Spacing = spacing,
    };

    private static int Texels((int Tile, int Tiles, int Behind, bool PowerOfTwo) axis, int margin, int spacing)
    {
        int texels = margin + (axis.Tiles * (axis.Tile + spacing)) - spacing + axis.Behind;
        return axis.PowerOfTwo ? (int)BitOperations.RoundUpToPowerOf2((uint)texels) : texels;
    }

    private static void AssertUv(Tileset tileset, int tile, TexelRect texels)
    {
        // A float holds these numbers exactly, so dividing floats gives the correctly rounded quotient.
        float left = (float)texels.X / tileset.TextureWidth;
        float top = (float)texels.Y / tileset.TextureHeight;
        float right = (float)(texels.X + texels.Width) / tileset.TextureWidth;
        float bottom = (float)(texels.Y + texels.Height) / tileset.TextureHeight;
        Rect2D uv = tileset.GetUv(tile);
        Assert.Equal(new Rect2D(left, top, right - left, bottom - top), uv);

        int below = tile + tileset.Columns;
        if (tileset.Spacing == 0 && (tile + 1) % tileset.Columns != 0 && tile + 1 < tileset.TileCount)
        {
            AssertTouch(uv.MaxX, tileset.GetUv(tile + 1).X, tileset.TextureWidth);
        }

        if (tileset.Spacing == 0 && below < tileset.TileCount)
        {
            AssertTouch(uv.MaxY, tileset.GetUv(below).Y, tileset.TextureHeight);
        }
    }

    // At most one step of float apart, and equal in a texture whose size is a power of two.
    private static void AssertTouch(float edge, float neighbour, int size)
    {
        bool exact = BitOperations.IsPow2(size);
        Assert.InRange(edge, exact ? neighbour : MathF.BitDecrement(neighbour), exact ? neighbour : MathF.BitIncrement(neighbour));
    }

    // A culture that writes numbers its own way: a message must not depend on it.
    private static ArgumentOutOfRangeException ThrowsInAnotherCulture(Action lookup)
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = changed;
            return Assert.Throws<ArgumentOutOfRangeException>(lookup);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }

    private static float Exercise(Tileset[] tilesets, int rounds)
    {
        float checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            foreach (Tileset tileset in tilesets)
            {
                int tile = i % 12;
                checksum += tileset.GetTexels(tile).X + tileset.GetUv(tile).MaxY;
                checksum += (tileset.GetDefinition(tile)?.Tile ?? 0) + (tileset.IsAnimated(tile) ? 1 : 0);
            }
        }

        return checksum;
    }

    private static Reading[] ReadAll(Tileset tileset) =>
    [
        .. Enumerable.Range(0, tileset.TileCount).Select(
            tile => new Reading(tileset.GetTexels(tile), tileset.GetUv(tile), tileset.GetDefinition(tile)?.Tile, tileset.IsAnimated(tile))),
    ];

    // What the four lookups say about one tile.
    private readonly record struct Reading(TexelRect Texels, Rect2D Uv, int? Defined, bool Animated);
}
