using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>The scene's sprites: how many, where, how fast and in which colour, from the seed alone; and <c>--sprites</c>.</summary>
public sealed class SceneSpawnerTests
{
    private static SceneBounds Bounds => new(320f, 200f);

    // Arguments, then the expected sprite count (null: rejected) and the start of the expected error.
    public static TheoryData<string[], int?, string?> SpritesCases => new()
    {
        { [], 100_000, null },
        { ["--sprites", "1"], 1, null },
        { ["--sprites", "250000"], 250_000, null },
        { ["--sprites", "0042"], 42, null },
        { ["--sprites", "0"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '0'." },
        { ["--sprites", "250001"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '250001'." },
        { ["--sprites", "2147483648"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '2147483648'." },
        { ["--sprites", "-1"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '-1'." },
        { ["--sprites", "+5"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '+5'." },
        { ["--sprites", " 5"], null, "Option '--sprites' needs a whole number from 1 to 250000, not ' 5'." },
        { ["--sprites", "1e3"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '1e3'." },
        { ["--sprites", "1,000"], null, "Option '--sprites' needs a whole number from 1 to 250000, not '1,000'." },
        { ["--sprites", ""], null, "Option '--sprites' needs a whole number from 1 to 250000, not ''." },
        { ["--sprites"], null, "Option '--sprites' needs a whole number from 1 to 250000." },
        { ["--sprites", "5", "--sprites", "6"], null, "Option '--sprites' appears more than once." },
    };

    [Theory]
    [InlineData(1, 0)]
    [InlineData(7, 42)]
    [InlineData(1_000, 7)]
    [InlineData(5_000, int.MaxValue)]
    [InlineData(3, -5)]
    public void Spawn_CountAndSeed(int count, int seed)
    {
        SceneSnapshot first = SpawnInNewWorld(count, seed, Bounds);
        SceneSnapshot again = SpawnInNewWorld(count, seed, Bounds);
        SceneSnapshot other = SpawnInNewWorld(count, seed ^ 1, Bounds);

        // That many entities, each with all four components; the same seed gives the same scene, another seed another.
        Assert.Equal(count, first.EntityCount);
        Assert.Equal(count, first.Sprites.Count);
        Assert.Equal(first.Bytes, again.Bytes);
        Assert.NotEqual(first.Bytes, other.Bytes);
        foreach (Sprite sprite in first.Sprites)
        {
            Vector2 position = sprite.Local.Position;
            Assert.InRange(position.X, 0f, Bounds.Width);
            Assert.InRange(position.Y, 0f, Bounds.Height);
            Assert.Equal((0f, Vector2.One), (sprite.Local.Rotation, sprite.Local.Scale));
            Assert.Equal(Matrix3x2.CreateTranslation(position), sprite.World.Matrix);
            Assert.InRange(sprite.Velocity.Value.Length(), SceneSpawner.MinSpeed * 0.9999f, SceneSpawner.MaxSpeed * 1.0001f);
            Assert.Equal(0xFFu, sprite.Tint.Rgba & 0xFFu);
        }
    }

    [Fact]
    public void Spawn_ManySprites_SpreadOverBoundsSpeedsDirectionsAndColours()
    {
        Sprite[] sprites = [.. SpawnInNewWorld(5_000, 3, Bounds).Sprites];

        // The positions cover the whole rectangle, on both axes with their own side.
        Assert.InRange(sprites.Min(s => s.Local.Position.X), 0f, Bounds.Width * 0.01f);
        Assert.InRange(sprites.Max(s => s.Local.Position.X), Bounds.Width * 0.99f, Bounds.Width);
        Assert.InRange(sprites.Min(s => s.Local.Position.Y), 0f, Bounds.Height * 0.01f);
        Assert.InRange(sprites.Max(s => s.Local.Position.Y), Bounds.Height * 0.99f, Bounds.Height);

        // Speeds span the range, directions go every way, and the colours differ.
        Assert.InRange(sprites.Min(s => s.Velocity.Value.Length()), SceneSpawner.MinSpeed * 0.9999f, SceneSpawner.MinSpeed + 2f);
        Assert.InRange(sprites.Max(s => s.Velocity.Value.Length()), SceneSpawner.MaxSpeed - 2f, SceneSpawner.MaxSpeed * 1.0001f);
        Assert.Equal(4, sprites.Select(s => (s.Velocity.Value.X > 0, s.Velocity.Value.Y > 0)).Distinct().Count());
        Assert.True(sprites.Select(s => s.Tint.Rgba).Distinct().Count() > 4_900);
    }

    [Fact]
    public void Spawn_Seed42_MatchesReferenceValues()
    {
        // Expected values from a separate SplitMix64 written in Python (Vigna's reference: seed 0 gives
        // 0xE220A8397B1DCDAF), where each sprite takes six outputs in order (x, y, two for the direction, speed, tint).
        // Seed 42's first outputs are 0xBDD732262FEB6E95 and 0x28EFE333B266F103: x = (o1 >> 40) / 2^24 * 320 and
        // y = (o2 >> 40) / 2^24 * 200, each rounded to float; the tint is the sixth output's low 32 bits with alpha 0xFF.
        Sprite first = SpawnInNewWorld(1, 42, Bounds).Sprites[0];

        Assert.Equal(new Vector2(237.300751f, 31.9820766f), first.Local.Position);
        Assert.Equal(0x3C80DBFFu, first.Tint.Rgba);
    }

    [Fact]
    public void Spawn_MaxSprites_SpawnsAll()
    {
        using EcsWorld world = SceneRuns.NewWorld(out _);

        SceneSpawner.Spawn(world, SceneSpawner.MaxSprites, 9, Bounds);

        Assert.Equal(250_000, world.EntityCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData(250_001)]
    public void Spawn_CountOutOfRange_ThrowsAndSpawnsNothing(int count)
    {
        TrackingAllocator tracking;
        using (EcsWorld world = SceneRuns.NewWorld(out tracking))
        {
            Assert.Throws<ArgumentOutOfRangeException>(nameof(count), () => SceneSpawner.Spawn(world, count, 1, Bounds));
            Assert.Equal(0, world.EntityCount);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Spawn_NullWorld_Throws()
    {
        Assert.Throws<ArgumentNullException>("world", () => SceneSpawner.Spawn(null!, 1, 1, Bounds));
    }

    [Theory]
    [MemberData(nameof(SpritesCases))]
    public void SpritesOption_Range(string[] args, int? sprites, string? error)
    {
        bool parsed = SampleOptions.TryParse(args, out SampleOptions? options, out string? message);

        if (sprites is null)
        {
            Assert.False(parsed);
            Assert.Null(options);
            Assert.Equal(error, message);
            return;
        }

        Assert.True(parsed, message);
        Assert.Null(message);
        Assert.NotNull(options);
        Assert.Equal(sprites, options.Sprites);
        Assert.Empty(options.EngineArguments);
    }

    // Spawns into a fresh world on a tracking allocator, reads the sprites, and checks the world freed everything.
    internal static SceneSnapshot SpawnInNewWorld(int count, int seed, SceneBounds bounds)
    {
        TrackingAllocator tracking;
        SceneSnapshot snapshot;
        using (EcsWorld world = SceneRuns.NewWorld(out tracking))
        {
            SceneSpawner.Spawn(world, count, seed, bounds);
            snapshot = SceneRuns.Capture(world);
        }

        tracking.ThrowIfLeaks();
        return snapshot;
    }
}
