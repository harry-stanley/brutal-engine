using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using BrutalEngine.Tilemaps.Internal;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>A map asset shows the data it is made from (docs/design/tilemaps.md section 7).</summary>
public sealed class TilemapAssetTests
{
    // No two members have the same value, and none its type's default. There is one orientation, which is the default, so
    // this one has no name: the asset passes on what it's given. The properties start behind the first of their store.
    private static readonly TilemapAssetData _full = new()
    {
        Orientation = (TileOrientation)7,
        TileWidth = 16,
        TileHeight = 24,
        BackgroundColor = 0x1122_3344,
        ParallaxOrigin = new Vector2(5.5f, -6.25f),
        IsWorld = true,
        Tilesets = Tilesets(3),
        Objects = [Object(41), Object(42)],
        Properties = new TileProperties([.. Enumerable.Range(0, 6).Select(static i => TileProperty.FromInt($"p{i}", i))], 1, 4),
        ContentHash = [.. Enumerable.Range(100, 32).Select(static i => (byte)i)],
    };

    private static readonly TilemapAssetData _empty = new()
    {
        Orientation = TileOrientation.Orthogonal,
        TileWidth = 4_096,
        TileHeight = 1,
        BackgroundColor = 0,
        ParallaxOrigin = default,
        IsWorld = false,
        Tilesets = [],
        Objects = [],
        Properties = default,
        ContentHash = [.. Enumerable.Range(200, 32).Select(static i => (byte)i)],
    };

    // Every public member.
    public static TheoryData<string> Members =>
    [
        "Orientation", "TileWidth", "TileHeight", "BackgroundColor", "ParallaxOrigin", "IsWorld", "TilesetCount", "GetTileset",
        "Objects", "Properties", "ContentHash",
    ];

    [Theory]
    [MemberData(nameof(Members))]
    public void Members_ReturnTheData(string member)
    {
        foreach (TilemapAssetData data in (TilemapAssetData[])[_full, _empty])
        {
            // Read twice: a span shows the array that was given each time.
            TilemapAsset asset = new(data);
            AssertReturns(data, asset, member);
            AssertReturns(data, asset, member);
        }
    }

    [Fact]
    public void Members_AreEveryPublicMember()
    {
        string[] declared = [.. typeof(TilemapAsset)
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(static member => member is PropertyInfo or MethodInfo { IsSpecialName: false })
            .Select(static member => member.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(declared, Members.Select(static row => row.Data).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EmptyMap_HasNothing()
    {
        TilemapAsset asset = new(_empty);

        Assert.Equal((0, 0, 0u), (asset.TilesetCount, asset.Properties.Count, asset.BackgroundColor));
        Assert.True(asset.Objects.IsEmpty);
        Assert.False(asset.Properties.TryFind("p1", out _));
        Assert.Equal(32, asset.ContentHash.Length);
    }

    [Theory]
    [InlineData(3, 0, true)]
    [InlineData(3, 1, true)]
    [InlineData(3, 2, true)]
    [InlineData(1, 0, true)]
    [InlineData(3, -1, false)]
    [InlineData(3, 3, false)]
    [InlineData(3, int.MinValue, false)]
    [InlineData(3, int.MaxValue, false)]
    [InlineData(0, 0, false)]
    public void GetTileset(int count, int index, bool exists)
    {
        // A level has its world's tilesets, in an array of its own.
        Tileset[] tilesets = Tilesets(count);
        TilemapAsset world = new(_empty with { IsWorld = true, Tilesets = tilesets });
        TilemapAsset level = new(_full with { IsWorld = false, Tilesets = [.. tilesets] });

        foreach (TilemapAsset asset in (TilemapAsset[])[world, level])
        {
            if (exists)
            {
                Assert.Same(tilesets[index], asset.GetTileset(index));
                continue;
            }

            ArgumentOutOfRangeException thrown = ThrowsInAnotherCulture(() => _ = asset.GetTileset(index));
            Assert.Equal("index", thrown.ParamName);
            Assert.Equal(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"index is {index}, expected at least 0 and below TilesetCount, which is {count} (Parameter 'index')"),
                thrown.Message);
        }
    }

    [Fact]
    public void Orientation_ValuesMatchTheNote()
    {
        // docs/design/tilemaps.md section 1: enum TileOrientation { Orthogonal = 0 }.
        Assert.Equal(typeof(int), Enum.GetUnderlyingType(typeof(TileOrientation)));
        Assert.Equal("Orthogonal", Assert.Single(Enum.GetNames<TileOrientation>()));
        Assert.Equal(0, (int)Assert.Single(Enum.GetValues<TileOrientation>()));
    }

    // Reads one member. Two spans are equal when they show the same memory, not when their items are equal.
    private static void AssertReturns(TilemapAssetData data, TilemapAsset asset, string member)
    {
        switch (member)
        {
            case "Orientation":
                Assert.Equal(data.Orientation, asset.Orientation);
                break;
            case "TileWidth":
                Assert.Equal(data.TileWidth, asset.TileWidth);
                break;
            case "TileHeight":
                Assert.Equal(data.TileHeight, asset.TileHeight);
                break;
            case "BackgroundColor":
                Assert.Equal(data.BackgroundColor, asset.BackgroundColor);
                break;
            case "ParallaxOrigin":
                Assert.Equal(data.ParallaxOrigin, asset.ParallaxOrigin);
                break;
            case "IsWorld":
                Assert.Equal(data.IsWorld, asset.IsWorld);
                break;
            case "TilesetCount":
                Assert.Equal(data.Tilesets.Length, asset.TilesetCount);
                break;
            case "GetTileset":
                Assert.Equal(data.Tilesets, Enumerable.Range(0, asset.TilesetCount).Select(asset.GetTileset));
                break;
            case "Objects":
                Assert.True(asset.Objects == data.Objects, "Objects doesn't show the array that was given.");
                break;
            case "Properties":
                // The view itself: the same store, start and count.
                Assert.Equal(data.Properties, asset.Properties);
                break;
            case "ContentHash":
                Assert.True(asset.ContentHash == data.ContentHash, "ContentHash doesn't show the array that was given.");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, null);
        }
    }

    private static Tileset[] Tilesets(int count) =>
        [.. Enumerable.Range(0, count).Select(static _ => Tileset.Create(TilesetTests.Sheet(64, 48, 16, 24, 0, 0)))];

    private static TileObject Object(int id) =>
        new(id, 0, "door", "Door", TileObjectShape.Rectangle, default, default, 0, true, default, [], 0, 0, default);

    // A culture that writes numbers its own way: a message must not depend on it.
    private static ArgumentOutOfRangeException ThrowsInAnotherCulture(Action call)
    {
        CultureInfo current = CultureInfo.CurrentCulture;
        var changed = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        changed.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = changed;
            return Assert.Throws<ArgumentOutOfRangeException>(call);
        }
        finally
        {
            CultureInfo.CurrentCulture = current;
        }
    }
}
