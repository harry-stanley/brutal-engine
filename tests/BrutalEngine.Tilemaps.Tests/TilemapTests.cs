using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>
/// A tile map: what it keeps of its options, its tilesets, its end and its thread (docs/design/tilemaps.md section 3).
/// <c>TilemapOptionsTests</c> has the options that it refuses, <c>TileLayerTests</c> its layers.
/// </summary>
public sealed class TilemapTests
{
    // 4 x 2 tiles.
    private static readonly TilesetOptions _sheet = TilesetTests.Sheet(64, 48, 16, 24, 0, 0);

    // Every public member, by the name that a WrongThreadException gives. A wrong argument shows that the thread and the
    // disposal are checked before it.
    public static TheoryData<string> Members =>
    [
        "Name", "TileWidth", "TileHeight", "ChunkSize", "PixelsPerUnit", "TilesetCount", "GetTileset", "GetTileset(-1)",
        "ReplaceTileset", "ReplaceTileset(-1)", "ReplaceTileset(null)", "ReplaceTileset(other)", "LayerCount", "GetLayer",
        "TryFindLayer", "AddLayer", "AddLayer(null)", "AddLayer(no name)", "Dispose",
    ];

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

    // Tiles of 16 x 24 texels, 8 of them, and another tileset with one, two or three differences: less, and more.
    [Theory]
    [InlineData(7, 16, 24, "TileCount 7", 8)]
    [InlineData(8, 15, 24, "TileWidth 15", 16)]
    [InlineData(8, 16, 23, "TileHeight 23", 24)]
    [InlineData(9, 16, 24, "TileCount 9", 8)]
    [InlineData(8, 17, 24, "TileWidth 17", 16)]
    [InlineData(8, 16, 25, "TileHeight 25", 24)]
    [InlineData(7, 15, 23, "TileCount 7", 8)]
    [InlineData(8, 15, 23, "TileWidth 15", 16)]
    public void ReplaceTileset_NeedsTheSameShape(int count, int width, int height, string difference, int expected)
    {
        Tileset[] given = [Tileset.Create(_sheet), Tileset.Create(_sheet with { Name = "old\n" }), Tileset.Create(_sheet)];
        Tilemap map = Map(given);
        var other = Tileset.Create(TilesetTests.Sheet(128, 96, width, height, 0, 0) with { Name = "new" + new string('g', 62), TileCount = count });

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

    [Theory]
    [MemberData(nameof(Members))]
    public void Disposed_Members(string member)
    {
        var tileset = Tileset.Create(_sheet);
        Tilemap map = Map([tileset]);
        map.Dispose();

        // A second Dispose does nothing, and the map stays disposed.
        for (int i = 0; i < 2; i++)
        {
            if (member == "Dispose")
            {
                Call(map, member);
            }

            ObjectDisposedException thrown = Assert.Throws<ObjectDisposedException>(() => Call(map, member == "Dispose" ? "Name" : member));
            Assert.Equal(typeof(Tilemap).FullName, thrown.ObjectName);
        }

        // The tileset works, in another map too.
        Assert.Equal(16, tileset.GetTexels(7).Width);
        Assert.Same(tileset, Map([tileset]).GetTileset(0));
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void WrongThread_Throws(string member)
    {
        Tilemap map = Map([Tileset.Create(_sheet)]);

        AssertWrongThread();
        Assert.Equal(1, map.TilesetCount);

        // The thread is checked before the disposal.
        map.Dispose();
        AssertWrongThread();

        void AssertWrongThread()
        {
            WrongThreadException thrown = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(map, member)));
            Assert.Equal("Tilemap." + member.Split('(')[0], thrown.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, thrown.ExpectedThreadId);
        }
    }

    [Fact]
    public void Members_AreEveryPublicMember()
    {
        string[] declared = [.. typeof(Tilemap)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(static member => member is PropertyInfo or MethodInfo { IsSpecialName: false })
            .Select(static member => member.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(declared, Members.Select(static row => row.Data).Where(static name => !name.EndsWith(')')).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SteadyCalls_DoNotAllocate()
    {
        Tileset[] tilesets = [Tileset.Create(_sheet), Tileset.Create(_sheet)];
        Tilemap map = Map(tilesets);

        // Warmed up first, so first-use runtime work stays out of the window.
        _ = Exercise(map, tilesets, 4);
        long before = GC.GetAllocatedBytesForCurrentThread();
        float checksum = Exercise(map, tilesets, 1_000);
        map.Dispose();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // The name breaks a line, which a message must not.
    private static Tilemap Map(Tileset[] tilesets) => new(new TilemapOptions
    {
        TileWidth = 16,
        TileHeight = 16,
        Tilesets = tilesets,
        Storage = new TilemapStorage { Name = "a\nb" },
    });

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(Tilemap map, Tileset[] tilesets, int rounds)
    {
        float checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            map.ReplaceTileset(i & 1, tilesets[(i >> 1) & 1]);
            checksum += map.Name.Length + map.TileWidth + map.TileHeight + map.ChunkSize + map.PixelsPerUnit;
            checksum += map.TilesetCount + map.GetTileset(i & 1).TileCount;
        }

        return checksum;
    }

    private static void Call(Tilemap map, string member)
    {
        Action call = member switch
        {
            "Name" => () => _ = map.Name,
            "TileWidth" => () => _ = map.TileWidth,
            "TileHeight" => () => _ = map.TileHeight,
            "ChunkSize" => () => _ = map.ChunkSize,
            "PixelsPerUnit" => () => _ = map.PixelsPerUnit,
            "TilesetCount" => () => _ = map.TilesetCount,
            "GetTileset" => () => _ = map.GetTileset(0),
            "GetTileset(-1)" => () => _ = map.GetTileset(-1),
            "ReplaceTileset" => () => map.ReplaceTileset(0, Tileset.Create(_sheet)),
            "ReplaceTileset(-1)" => () => map.ReplaceTileset(-1, Tileset.Create(_sheet)),
            "ReplaceTileset(null)" => () => map.ReplaceTileset(0, null!),
            "ReplaceTileset(other)" => () => map.ReplaceTileset(0, Tileset.Create(_sheet with { TileCount = 1 })),
            "LayerCount" => () => _ = map.LayerCount,
            "GetLayer" => () => _ = map.GetLayer(0), // there is none, so this index is wrong
            "TryFindLayer" => () => _ = map.TryFindLayer("ground", TileLayerKind.Tiles, out _),
            "AddLayer" => () => _ = map.AddLayer(new TileLayerOptions { Name = "ground" }),
            "AddLayer(null)" => () => _ = map.AddLayer(null!),
            "AddLayer(no name)" => () => _ = map.AddLayer(new TileLayerOptions { Name = "" }),
            "Dispose" => map.Dispose,
            _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
        };
        call();
    }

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

    // Runs an action on a new thread and returns what it threw, or null.
    private static Exception? RunOnOtherThread(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() => failure = Record.Exception(action));
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        return failure;
    }
}
