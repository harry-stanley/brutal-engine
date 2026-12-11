using System;
using System.Numerics;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;

namespace SpriteStress;

/// <summary>Spawns the scene's sprites: one entity per sprite, with a seeded position, velocity and tint.</summary>
internal static class SceneSpawner
{
    /// <summary>The most sprites a scene may have.</summary>
    public const int MaxSprites = 250_000;

    /// <summary>The slowest a sprite moves, in view units per second.</summary>
    public const float MinSpeed = 40f;

    /// <summary>The fastest a sprite moves, in view units per second (exclusive).</summary>
    public const float MaxSpeed = 160f;

    /// <summary>
    /// Spawns <paramref name="count"/> sprites into <paramref name="world"/>. Each entity gets a
    /// <see cref="LocalTransform2D"/> at a position inside <paramref name="bounds"/> (no rotation, unit scale), the matching
    /// <see cref="WorldTransform2D"/>, a <see cref="Velocity2D"/> in a random direction at <see cref="MinSpeed"/> up to
    /// <see cref="MaxSpeed"/>, and an opaque <see cref="SpriteTint"/>.
    /// </summary>
    /// <remarks>
    /// The values come from <paramref name="seed"/> alone, through a fixed generator (SplitMix64) and arithmetic with no
    /// platform maths functions, so the same arguments give the same values on every runtime. Main thread (the world's
    /// owner thread) only; allocates (setup work).
    /// </remarks>
    /// <param name="world">The world; not inside a running system.</param>
    /// <param name="count">The number of sprites, 1 to <see cref="MaxSprites"/>.</param>
    /// <param name="seed">The seed.</param>
    /// <param name="bounds">The rectangle the positions lie in.</param>
    /// <exception cref="ArgumentNullException"><paramref name="world"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is outside 1 to <see cref="MaxSprites"/>.</exception>
    public static void Spawn(EcsWorld world, int count, int seed, SceneBounds bounds)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxSprites);
        ulong state = unchecked((ulong)seed);
        for (int i = 0; i < count; i++)
        {
            Vector2 position = new(NextUnit(ref state) * bounds.Width, NextUnit(ref state) * bounds.Height);
            Vector2 direction = new((2f * NextUnit(ref state)) - 1f, (2f * NextUnit(ref state)) - 1f);
            direction = direction == Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(direction);
            float speed = MinSpeed + (NextUnit(ref state) * (MaxSpeed - MinSpeed));
            uint rgba = ((uint)Next(ref state) & 0xFFFFFF00u) | 0xFFu;
            _ = world.Spawn(
                new LocalTransform2D { Position = position, Rotation = 0f, Scale = Vector2.One },
                new WorldTransform2D { Matrix = Matrix3x2.CreateTranslation(position) },
                new Velocity2D { Value = direction * speed },
                new SpriteTint { Rgba = rgba });
        }
    }

    // SplitMix64 (Steele, Lea and Flood, 2014): the next 64 random bits.
    private static ulong Next(ref ulong state)
    {
        ulong z = state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    // A float in [0, 1) from the top 24 bits, so every value is exact.
    private static float NextUnit(ref ulong state) => (Next(ref state) >> 40) * (1f / (1 << 24));
}
