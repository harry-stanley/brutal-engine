using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using BrutalEngine.Tilemaps.Internal;
using Xunit;

namespace BrutalEngine.Tilemaps.Tests;

/// <summary>A map asset shows the data it is made from (docs/design/tilemaps.md section 7).</summary>
public sealed class TilemapAssetTests
{
    private const int ThreadCount = 8;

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

    // Bounds every wait, so a hang fails its row.
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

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

    [Fact]
    public void ReadFromSeveralThreads()
    {
        // Nobody has read these assets before the threads do, which all begin with the same one.
        TilemapAsset[] assets = [.. Enumerable.Range(0, 100).Select(static _ => new TilemapAsset(_full))];
        string[] members = [.. Members.Select(static row => row.Data)];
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
                    foreach (TilemapAsset asset in assets)
                    {
                        Array.ForEach(members, member => AssertReturns(_full, asset, member));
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

    [Fact]
    public void Reads_DoNotAllocate()
    {
        TilemapAsset asset = new(_full);

        // Measured from the first call on, without a warm-up.
        long before = GC.GetAllocatedBytesForCurrentThread();
        float sum = Exercise(asset, 1_000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.NotEqual(0, sum);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static float Exercise(TilemapAsset asset, int rounds)
    {
        float sum = 0;
        for (int i = 0; i < rounds; i++)
        {
            sum += (int)asset.Orientation + asset.TileWidth + asset.TileHeight + asset.BackgroundColor + asset.ParallaxOrigin.X;
            sum += (asset.IsWorld ? 1 : 0) + asset.GetTileset(i % asset.TilesetCount).TileCount;
            sum += asset.Objects[i % asset.Objects.Length].Id + asset.Properties.Count + asset.ContentHash[i % asset.ContentHash.Length];
        }

        return sum;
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
