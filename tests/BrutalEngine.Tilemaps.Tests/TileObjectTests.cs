using System;
using System.Numerics;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

public sealed class TileObjectTests
{
    private const int Iterations = 1_000;

    // A point table with a different value per entry, as several objects of one asset share it.
    private static readonly Vector2[] _store = [new(1, 2), new(3, 4), new(5, 6), new(7, 8), new(9, 10)];

    [Fact]
    public void Fields_RoundTrip()
    {
        // A different non-default value per field, so a getter that returns another field of its type fails.
        TileProperty[] properties = [TileProperty.FromInt("speed", 9), TileProperty.FromInt("target", 12)];
        TileObject polygon = new(
            id: 17,
            layer: 3,
            name: "gate",
            className: "Door",
            shape: TileObjectShape.Polygon,
            position: new Vector2(10.5f, -20.25f),
            size: new Vector2(30, 40),
            rotation: 1.25f,
            visible: true,
            tile: new TileCell(2, 5, TileTransform.FlipY),
            points: _store,
            firstPoint: 1,
            pointCount: 3,
            properties: new TileProperties(properties, 1, 1));

        Assert.Equal(17, polygon.Id);
        Assert.Equal(3, polygon.Layer);
        Assert.Equal("gate", polygon.Name);
        Assert.Equal("Door", polygon.Class);
        Assert.Equal(TileObjectShape.Polygon, polygon.Shape);
        Assert.Equal(new Vector2(10.5f, -20.25f), polygon.Position);
        Assert.Equal(new Vector2(30, 40), polygon.Size);
        Assert.Equal(1.25f, polygon.Rotation);
        Assert.True(polygon.Visible);
        Assert.Equal(new TileCell(2, 5, TileTransform.FlipY), polygon.Tile);
        Assert.Equal([new Vector2(3, 4), new Vector2(5, 6), new Vector2(7, 8)], polygon.Points.ToArray());
        Assert.Equal(1, polygon.Properties.Count);
        Assert.Equal("target", polygon.Properties[0].Name);
        Assert.Equal(12, polygon.Properties[0].GetInt());
    }

    [Theory]
    [InlineData(TileObjectShape.Rectangle)]
    [InlineData(TileObjectShape.Point)]
    [InlineData(TileObjectShape.Ellipse)]
    [InlineData(TileObjectShape.Polygon)]
    [InlineData(TileObjectShape.Polyline)]
    [InlineData(TileObjectShape.Tile)]
    [InlineData((TileObjectShape)(-1))]
    public void Constructor_ValuesOutsideTheFormatsRules_HeldUnchecked(TileObjectShape shape)
    {
        // The format's rules (a layer of -1 or more, sizes of 0 or more, finite floats, a tile and points only for their
        // shapes) belong to the reader of the cooked map, so every shape keeps whatever it's given.
        TileObject value = new(
            id: int.MinValue,
            layer: -2,
            name: string.Empty,
            className: string.Empty,
            shape: shape,
            position: new Vector2(float.NaN, float.NegativeInfinity),
            size: new Vector2(-1, -2),
            rotation: float.PositiveInfinity,
            visible: false,
            tile: new TileCell(0, 1),
            points: _store,
            firstPoint: 4,
            pointCount: 1,
            properties: default);

        Assert.Equal(int.MinValue, value.Id);
        Assert.Equal(-2, value.Layer);
        Assert.Equal(string.Empty, value.Name);
        Assert.Equal(string.Empty, value.Class);
        Assert.Equal(shape, value.Shape);
        Assert.Equal(new Vector2(float.NaN, float.NegativeInfinity), value.Position);
        Assert.Equal(new Vector2(-1, -2), value.Size);
        Assert.Equal(float.PositiveInfinity, value.Rotation);
        Assert.False(value.Visible);
        Assert.Equal(new TileCell(0, 1), value.Tile);
        Assert.Equal([new Vector2(9, 10)], value.Points.ToArray());
        Assert.Equal(0, value.Properties.Count);
    }

    [Theory]
    [InlineData(0, 2)] // at the store's start, points after it
    [InlineData(1, 3)] // in the middle, points before and after it
    [InlineData(3, 2)] // ends exactly at the store's end
    [InlineData(0, 5)] // the whole store
    [InlineData(4, 1)] // the last point only
    [InlineData(0, 0)] // empty, at the store's start
    [InlineData(2, 0)] // empty, in the middle
    [InlineData(5, 0)] // empty, at the store's end
    public void Points_SliceOfStore(int first, int count)
    {
        TileObject value = WithPoints(_store, first, count);

        Assert.Equal(count, value.Points.Length);
        Assert.Equal(_store[first..(first + count)], value.Points.ToArray());

        // The span operator compares the memory it refers to, so a copy of the points isn't equal.
        Assert.True(value.Points == _store.AsSpan(first, count), "Points must be a view of the store, not a copy.");
    }

    [Fact]
    public void Points_EmptyStore_Empty()
    {
        TileObject value = WithPoints([], 0, 0);

        Assert.True(value.Points.IsEmpty);
    }

    [Theory]
    [InlineData(-1, 0, "firstPoint")]
    [InlineData(int.MinValue, 0, "firstPoint")]
    [InlineData(6, 0, "firstPoint")] // past the store's end
    [InlineData(0, -1, "pointCount")]
    [InlineData(0, int.MinValue, "pointCount")]
    [InlineData(0, 6, "pointCount")]
    [InlineData(1, 5, "pointCount")] // ends one past the store
    [InlineData(5, 1, "pointCount")]
    [InlineData(1, int.MaxValue, "pointCount")] // first + count overflows to a negative sum
    public void Constructor_PointsOutsideStore_Throws(int first, int count, string parameter)
    {
        ArgumentOutOfRangeException ex = Assert.Throws<ArgumentOutOfRangeException>(
            () => WithPoints(_store, first, count));

        Assert.Equal(parameter, ex.ParamName);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("className")]
    [InlineData("points")]
    public void Constructor_NullArgument_Throws(string parameter)
    {
        ArgumentNullException ex = Assert.Throws<ArgumentNullException>(() => new TileObject(
            id: 1,
            layer: 0,
            name: parameter == "name" ? null! : "gate",
            className: parameter == "className" ? null! : "Door",
            shape: TileObjectShape.Rectangle,
            position: default,
            size: default,
            rotation: 0,
            visible: true,
            tile: default,
            points: parameter == "points" ? null! : _store,
            firstPoint: 0,
            pointCount: 0,
            properties: default));

        Assert.Equal(parameter, ex.ParamName);
    }

    [Fact]
    public void Default_EmptyNotNull()
    {
        TileObject value = default;

        Assert.Equal(string.Empty, value.Name);
        Assert.Equal(string.Empty, value.Class);
        Assert.Equal(TileObjectShape.Rectangle, value.Shape);
        Assert.Equal(TileCell.Empty, value.Tile);
        Assert.True(value.Points.IsEmpty);
        Assert.Equal(0, value.Properties.Count);
        Assert.Equal(0, value.Id);
        Assert.Equal(0, value.Layer);
        Assert.Equal(Vector2.Zero, value.Position);
        Assert.Equal(Vector2.Zero, value.Size);
        Assert.Equal(0f, value.Rotation);
        Assert.False(value.Visible);
    }

    [Fact]
    public void Getters_DoNotAllocate()
    {
        // Every getter, of an object with points and properties, one with neither, and the default. The objects are made
        // outside the window. Warmed up first, so first-use runtime work stays out of the window.
        TileObject[] objects =
        [
            new(
                17,
                3,
                "gate",
                "Door",
                TileObjectShape.Polygon,
                new Vector2(10, 20),
                new Vector2(30, 40),
                2,
                true,
                new TileCell(2, 5),
                _store,
                1,
                3,
                new TileProperties([TileProperty.FromInt("speed", 9)], 0, 1)),
            WithPoints(_store, 5, 0),
            default,
        ];
        _ = Exercise(4, objects);
        long before = GC.GetAllocatedBytesForCurrentThread();
        long checksum = Exercise(Iterations, objects);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    private static long Exercise(int iterations, TileObject[] objects)
    {
        long checksum = 0;
        for (int i = 0; i < iterations; i++)
        {
            foreach (TileObject value in objects)
            {
                checksum += value.Id + value.Layer + value.Name.Length + value.Class.Length + (int)value.Shape;
                checksum += (long)(value.Position.X + value.Position.Y + value.Size.X + value.Size.Y + value.Rotation);
                checksum += (value.Visible ? 1 : 0) + value.Tile.RawValue + value.Properties.Count;
                foreach (Vector2 point in value.Points)
                {
                    checksum += (long)(point.X + point.Y);
                }
            }
        }

        return checksum;
    }

    private static TileObject WithPoints(Vector2[] store, int first, int count) => new(
        id: 1,
        layer: 0,
        name: "path",
        className: "Patrol",
        shape: TileObjectShape.Polyline,
        position: default,
        size: default,
        rotation: 0,
        visible: true,
        tile: default,
        points: store,
        firstPoint: first,
        pointCount: count,
        properties: default);
}
