using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>The layers of a tile map: how a map keeps them, and their end (docs/design/tilemaps.md section 3).</summary>
public sealed class TileLayerTests : IDisposable
{
    private const string LongName = "a\nb";

    private static readonly TileLayerOptions _ground = new() { Name = "ground" };

    private readonly TrackingAllocator _allocator = new(new StoreAllocator(), "layers", initialCapacity: 4_096);

    // Every public member, by the name that a WrongThreadException gives. A wrong argument shows that the thread and the
    // disposal are checked before it.
    public static TheoryData<string> Members =>
    [
        "Map", "Index", "Name", "Kind", "Style", "Style(NaN)",
    ];

    // Options that no map takes, by what is wrong with them.
    public static TheoryData<string> Mistakes => ["null", "name", "kind", "bounds", "style"];

    public void Dispose() => _allocator.ThrowIfLeaks();

    [Fact]
    public void AddLayer_KeepsOrderAndNames()
    {
        using Tilemap map = Map();
        Assert.Equal(0, map.LayerCount);
        TileLayerStyle style = TileLayerStyle.Default with { Opacity = 0.5f, YSort = true };

        TileLayer first = map.AddLayer(_ground);
        TileLayer second = map.AddLayer(new TileLayerOptions { Name = "walls", Kind = TileLayerKind.IntGrid, Bounds = new(-1, 2, 3, 4), Style = style });

        Assert.Equal((first, second, 2), (map.GetLayer(0), map.GetLayer(1), map.LayerCount));
        Assert.Equal((0, "ground", TileLayerKind.Tiles, TileLayerStyle.Default), (first.Index, first.Name, first.Kind, first.Style));
        Assert.Equal((1, "walls", TileLayerKind.IntGrid, style), (second.Index, second.Name, second.Kind, second.Style));
        Assert.Equal((map, map), (first.Map, second.Map));

        // A style in the limits replaces the old one, in this layer only.
        second.Style = style with { Opacity = 1 };
        Assert.Equal((style with { Opacity = 1 }, TileLayerStyle.Default), (second.Style, first.Style));
    }

    [Fact]
    public void TryFindLayer_TheLowestOfItsNameAndKind()
    {
        using Tilemap map = Map();
        Assert.False(map.TryFindLayer("ground", TileLayerKind.Tiles, out _));
        TileLayer[] layers =
        [
            map.AddLayer(_ground with { Name = "walls", Kind = TileLayerKind.IntGrid }),
            map.AddLayer(_ground with { Name = "walls" }),
            map.AddLayer(_ground),
            map.AddLayer(_ground with { Name = "walls" }),
        ];

        Assert.Same(layers[0], Find("walls", TileLayerKind.IntGrid));
        Assert.Same(layers[1], Find("walls", TileLayerKind.Tiles));
        Assert.Same(layers[2], Find("ground", TileLayerKind.Tiles));

        // The name of a layer of another kind, other names, and kinds that no layer has.
        Assert.Null(Find("ground", TileLayerKind.IntGrid));
        Assert.Null(Find("Ground", TileLayerKind.Tiles));
        Assert.Null(Find("groun", TileLayerKind.Tiles));
        Assert.Null(Find("", TileLayerKind.Tiles));
        Assert.Null(Find("walls", TileLayerKind.Objects));
        Assert.Null(Find("walls", (TileLayerKind)(-1)));

        TileLayer? Find(string name, TileLayerKind kind)
        {
            bool found = map.TryFindLayer(name, kind, out TileLayer? layer);
            Assert.Equal(found, layer is not null);
            return layer;
        }
    }

    [Theory]
    [MemberData(nameof(Mistakes))]
    public void AddLayer_Fails_ChangesNothing(string mistake)
    {
        using Tilemap map = Map();
        TileLayer first = map.AddLayer(_ground);

        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() => map.AddLayer(Wrong(mistake)));

        Assert.Equal("options", thrown.ParamName);
        Assert.Equal(mistake is "null" ? typeof(ArgumentNullException) : mistake is "name" ? typeof(ArgumentException) : typeof(ArgumentOutOfRangeException), thrown.GetType());
        Assert.Equal((1, first), (map.LayerCount, map.GetLayer(0)));

        // The next one gets the next index.
        Assert.Equal(1, map.AddLayer(_ground).Index);
    }

    [Fact]
    public void AddLayer_TheMostLayers_OneMoreThrows()
    {
        using Tilemap map = Map();
        TileLayer[] layers = [.. Enumerable.Range(0, 4_096).Select(i => map.AddLayer(_ground with { Name = Number(i) }))];

        InvalidOperationException thrown = ThrowsInAnotherCulture<InvalidOperationException>(() => map.AddLayer(_ground with { Name = LongName }));
        Assert.Equal("tilemap 'cave\\u000A': layer 'a\\u000Ab' can't be added to the 4096 layers that the map has, the most it can have", thrown.Message);

        // The options are checked first.
        _ = Assert.Throws<ArgumentException>(() => map.AddLayer(Wrong("name")));

        Assert.Equal(4_096, map.LayerCount);
        for (int i = 0; i < layers.Length; i++)
        {
            Assert.Same(layers[i], map.GetLayer(i));
            Assert.Equal((i, Number(i)), (layers[i].Index, layers[i].Name));
        }

        static string Number(int i) => i.ToString(CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(0, 0)]
    [InlineData(2, 2)]
    [InlineData(2, int.MinValue)]
    public void GetLayer_OutOfRange_Throws(int count, int index)
    {
        using Tilemap map = Map();
        for (int i = 0; i < count; i++)
        {
            _ = map.AddLayer(_ground);
        }

        ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture<ArgumentOutOfRangeException>(() => map.GetLayer(index));

        Assert.Equal("index", thrown.ParamName);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"tilemap 'cave\\u000A': index is {index}, expected at least 0 and below LayerCount, which is {count} (Parameter 'index')"),
            thrown.Message);
    }

    [Fact]
    public void WrongKindOrStyle_Throws()
    {
        using Tilemap map = Map();
        TileLayer tiles = map.AddLayer(_ground with { Name = LongName });

        TileLayerStyle old = tiles.Style;
        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => tiles.Style = old with { Order = 3, Opacity = float.NaN });
        Assert.Equal("value", thrown.ParamName);
        Assert.Equal("layer 'a\\u000Ab': TileLayerStyle.Opacity is NaN, expected 0 to 1 (Parameter 'value')", thrown.Message);
        Assert.Equal(old, tiles.Style);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_000)]
    public void Dispose_FreesTheLayers(int chunks)
    {
        Tilemap map = Map(8);
        TileLayer[] layers = [map.AddLayer(_ground), map.AddLayer(_ground), map.AddLayer(_ground)];
        for (int i = 0; i < chunks; i++)
        {
            layers[i % 3].Cells.Set(new TileCoord(i * 8, 0), new TileCell(0, i).RawValue);
        }

        Assert.Equal(chunks == 0 ? 0 : chunks + (3 * 2), _allocator.LiveAllocationCount);
        map.Dispose();
        _allocator.ThrowIfLeaks();

        // A second time there is nothing to free.
        map.Dispose();
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void DisposedMap_Throws(string member)
    {
        Tilemap map = Map();
        TileLayer layer = map.AddLayer(_ground);
        map.Dispose();

        // It is the map that is disposed, and that the exception names.
        Assert.Equal(typeof(Tilemap).FullName, Assert.Throws<ObjectDisposedException>(() => Call(layer, member)).ObjectName);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void WrongThread_Throws(string member)
    {
        Tilemap map = Map();
        TileLayer layer = map.AddLayer(_ground);
        AssertWrongThread();

        // The thread is checked before the disposal.
        map.Dispose();
        AssertWrongThread();

        void AssertWrongThread()
        {
            WrongThreadException thrown = Assert.IsType<WrongThreadException>(RunOnOtherThread(() => Call(layer, member)));
            Assert.Equal("TileLayer." + member.Split('(')[0], thrown.ApiName);
            Assert.Equal(Environment.CurrentManagedThreadId, thrown.ExpectedThreadId);
        }
    }

    [Fact]
    public void Members_AreEveryPublicMember()
    {
        string[] declared = [.. typeof(TileLayer)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(static member => member is PropertyInfo or MethodInfo { IsSpecialName: false })
            .Select(static member => member.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(declared, Members.Select(static row => row.Data).Where(static name => !name.EndsWith(')')).Order(StringComparer.Ordinal));
    }

    // The name breaks a line, which a message must not.
    private Tilemap Map(int chunkSize = 32) => new(new TilemapOptions
    {
        TileWidth = 16,
        TileHeight = 16,
        Storage = new TilemapStorage { Name = "cave\n", ChunkSize = chunkSize, Allocator = _allocator },
    });

    private static TileLayerOptions Wrong(string mistake) => mistake switch
    {
        "null" => null!,
        "name" => _ground with { Name = "" },
        "kind" => _ground with { Kind = TileLayerKind.Objects },
        "bounds" => _ground with { Bounds = new(1_048_575, 0, 2, 1) },
        "style" => _ground with { Style = TileLayerStyle.Default with { Offset = new Vector2(0, float.NaN) } },
        _ => throw new ArgumentOutOfRangeException(nameof(mistake), mistake, null),
    };

    private static void Call(TileLayer layer, string member)
    {
        Action call = member switch
        {
            "Map" => () => _ = layer.Map,
            "Index" => () => _ = layer.Index,
            "Name" => () => _ = layer.Name,
            "Kind" => () => _ = layer.Kind,
            "Style" => () => _ = layer.Style,
            "Style(NaN)" => () => layer.Style = TileLayerStyle.Default with { Opacity = float.NaN },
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
