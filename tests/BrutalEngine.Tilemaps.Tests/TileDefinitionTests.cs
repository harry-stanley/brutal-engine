using System;
using System.Collections.Generic;
using System.Numerics;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileDefinitionTests
{
    private const int Iterations = 1_000;

    private static readonly TileProperty[] _store = [TileProperty.FromInt("damage", 3), TileProperty.FromInt("slip", 1)];

    [Fact]
    public void Defaults()
    {
        TileDefinition definition = new() { Tile = 7 };

        Assert.Equal(7, definition.Tile);
        Assert.Equal(string.Empty, definition.Class);
        Assert.NotNull(definition.Frames);
        Assert.Empty(definition.Frames);
        Assert.NotNull(definition.Collision);
        Assert.Empty(definition.Collision);
        Assert.Equal(0, definition.Properties.Count);
    }

    [Theory]
    [InlineData(nameof(TileDefinition.Tile))]
    [InlineData(nameof(TileDefinition.Class))]
    [InlineData(nameof(TileDefinition.Frames))]
    [InlineData(nameof(TileDefinition.Collision))]
    [InlineData(nameof(TileDefinition.Properties))]
    public void With_KeepsOtherProperties(string property)
    {
        // Every property of the original starts at a value other than its default, so a with expression that resets one
        // shows.
        TileDefinition original = Full();
        TileFrame[] frames = [new(8, 300)];
        TileObject[] collision = [];
        TileDefinition changed = property switch
        {
            nameof(TileDefinition.Tile) => original with { Tile = 41 },
            nameof(TileDefinition.Class) => original with { Class = "Ice" },
            nameof(TileDefinition.Frames) => original with { Frames = frames },
            nameof(TileDefinition.Collision) => original with { Collision = collision },
            _ => original with { Properties = new TileProperties(_store, 1, 1) },
        };

        Assert.Equal(property == nameof(TileDefinition.Tile) ? 41 : 7, changed.Tile);
        Assert.Equal(property == nameof(TileDefinition.Class) ? "Ice" : "Lava", changed.Class);
        Assert.Same(property == nameof(TileDefinition.Frames) ? frames : original.Frames, changed.Frames);
        Assert.Same(property == nameof(TileDefinition.Collision) ? collision : original.Collision, changed.Collision);
        Assert.Equal(1, changed.Properties.Count);
        Assert.Equal(property == nameof(TileDefinition.Properties) ? "slip" : "damage", changed.Properties[0].Name);

        // The original keeps its own values.
        Assert.Equal(7, original.Tile);
        Assert.Equal("Lava", original.Class);
        Assert.Equal(2, original.Frames.Count);
        Assert.Single(original.Collision);
        Assert.Equal("damage", original.Properties[0].Name);
    }

    [Fact]
    public void Lists_KeptAsGiven()
    {
        List<TileFrame> frames = [new(1, 100)];
        List<TileObject> collision = [Shape(1)];
        TileDefinition definition = new() { Tile = 0, Frames = frames, Collision = collision };

        frames.Add(new TileFrame(2, 200));
        collision.Add(Shape(2));

        Assert.Same(frames, definition.Frames);
        Assert.Equal(new TileFrame(2, 200), definition.Frames[1]);
        Assert.Same(collision, definition.Collision);
        Assert.Equal(2, definition.Collision[1].Id);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    public void Values_OutsideATilesetsRules_HeldUnchecked(int tile)
    {
        // A definition's values are checked by the tileset created with it, so the record keeps whatever it's given.
        TileDefinition definition = new() { Tile = tile, Frames = [new TileFrame(-1, 0)], Collision = [default] };

        Assert.Equal(tile, definition.Tile);
        Assert.Equal(new TileFrame(-1, 0), Assert.Single(definition.Frames));
        Assert.Equal(string.Empty, Assert.Single(definition.Collision).Name);
    }

    [Fact]
    public void Equality_ListsByReference_PropertiesByView()
    {
        TileDefinition original = Full();
        TileProperty[] copy = [.. _store];

        Assert.Equal(original, original with { });
        Assert.Equal(original.GetHashCode(), (original with { }).GetHashCode());
        Assert.NotEqual(original, original with { Tile = 8 });
        Assert.NotEqual(original, original with { Class = "lava" });
        Assert.NotEqual(original, original with { Frames = [.. original.Frames] });
        Assert.NotEqual(original, original with { Collision = [.. original.Collision] });
        Assert.Equal(original, original with { Properties = new TileProperties(_store, 0, 1) });
        Assert.NotEqual(original, original with { Properties = new TileProperties(_store, 1, 1) });
        Assert.NotEqual(original, original with { Properties = new TileProperties(_store, 0, 2) });
        Assert.NotEqual(original, original with { Properties = new TileProperties(copy, 0, 1) });

        // Two empty views are compared the same way: by table, start and count.
        TileDefinition empty = original with { Properties = new TileProperties(_store, 0, 0) };
        Assert.Equal(empty, original with { Properties = new TileProperties(_store, 0, 0) });
        Assert.NotEqual(empty, original with { Properties = new TileProperties(_store, 1, 0) });
        Assert.NotEqual(empty, original with { Properties = default });
    }

    [Fact]
    public void Getters_DoNotAllocate()
    {
        // Warmed up first, so first-use runtime work stays out of the window.
        TileDefinition full = Full();
        TileDefinition plain = new() { Tile = 1 };
        _ = Exercise(4, full, plain);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(Iterations, full, plain);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long Exercise(int iterations, TileDefinition full, TileDefinition plain)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            TileDefinition definition = (i & 1) == 0 ? full : plain;
            checksum += definition.Tile + definition.Class.Length + definition.Frames.Count;
            checksum += definition.Collision.Count + definition.Properties.Count;
        }

        return checksum;
    }

    // Every property set to a value other than its default.
    private static TileDefinition Full() => new()
    {
        Tile = 7,
        Class = "Lava",
        Frames = [new TileFrame(7, 100), new TileFrame(9, 250)],
        Collision = [Shape(5)],
        Properties = new TileProperties(_store, 0, 1),
    };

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
}
