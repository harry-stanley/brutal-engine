using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Core.Memory;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;
using SpriteStress.Systems;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>The generated system: moves by velocity times the fixed delta, reflects at the bounds; then the world transforms.</summary>
public sealed class MoveSpritesTests
{
    // 200 x 100 bounds and a step of 1/8 s, so every expected value below is exact.
    private static SceneBounds Bounds => new(200f, 100f);

    private static TimeSpan Step => TimeSpan.FromSeconds(0.125);

    // Position and velocity before one step, then after it.
    public static TheoryData<float, float, float, float, float, float, float, float> Steps => new()
    {
        // Inside: moved by velocity * 1/8 s.
        { 100f, 50f, 16f, -8f, 102f, 49f, 16f, -8f },

        // Past each of the four edges by 1: mirrored back inside, the velocity on that axis turned inwards.
        { 1f, 50f, -16f, 0f, 1f, 50f, 16f, 0f },
        { 199f, 50f, 16f, 0f, 199f, 50f, -16f, 0f },
        { 100f, 1f, 0f, -16f, 100f, 1f, 0f, 16f },
        { 100f, 99f, 0f, 16f, 100f, 99f, 0f, -16f },

        // Past a corner: both axes reflect.
        { 1f, 99f, -16f, 24f, 1f, 98f, 16f, -24f },

        // Exactly onto an edge: stays there, still heading out (the next step reflects).
        { 2f, 50f, -16f, 0f, 0f, 50f, -16f, 0f },
        { 198f, 98f, 16f, 16f, 200f, 100f, 16f, 16f },

        // Further past an edge than the bounds are wide or high: clamped onto the far edge.
        { 1f, 50f, -3200f, 0f, 200f, 50f, 3200f, 0f },
        { 199f, 50f, 3200f, 0f, 0f, 50f, -3200f, 0f },
        { 100f, 1f, 0f, -1600f, 100f, 100f, 0f, 1600f },
        { 100f, 99f, 0f, 1600f, 100f, 0f, 0f, -1600f },

        // Outside, already heading inwards: mirrored inside, the velocity kept pointing inwards.
        { -10f, 50f, 16f, 0f, 8f, 50f, 16f, 0f },
        { 210f, 50f, -16f, 0f, 192f, 50f, -16f, 0f },
    };

    [Theory]
    [MemberData(nameof(Steps))]
    public void Moves_AndReflects(float x, float y, float vx, float vy, float expectedX, float expectedY, float expectedVx, float expectedVy)
    {
        TrackingAllocator tracking;
        using (EcsWorld world = SceneRuns.NewWorld(out tracking))
        {
            // A second sprite first, so the row under test isn't the chunk's first.
            _ = Spawn(world, new Vector2(50f, 50f), Vector2.Zero);
            Entity entity = Spawn(world, new Vector2(x, y), new Vector2(vx, vy));
            world.Schedules[ScheduleLabel.FixedUpdate].Add(new MoveSprites(Bounds), new SystemOptions { Name = MoveSprites.SystemName });

            world.Schedules[ScheduleLabel.FixedUpdate].Run(Step);

            Assert.Equal(new Vector2(expectedX, expectedY), world.Get<LocalTransform2D>(entity).Position);
            Assert.Equal(new Vector2(expectedVx, expectedVy), world.Get<Velocity2D>(entity).Value);
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void Moves_EverySpriteInEveryChunk()
    {
        TrackingAllocator tracking;
        using (EcsWorld world = SceneRuns.NewWorld(out tracking))
        {
            SceneSpawner.Spawn(world, 5_000, 11, Bounds);
            SceneSnapshot before = SceneRuns.Capture(world);
            world.Schedules[ScheduleLabel.FixedUpdate].Add(new MoveSprites(Bounds), new SystemOptions { Name = MoveSprites.SystemName });

            world.Schedules[ScheduleLabel.FixedUpdate].Run(Step);

            // More than one chunk, and every sprite moved by its velocity (or bounced), staying inside.
            Assert.True(world.ChunkCount > 1, $"{world.ChunkCount} chunks");
            SceneSnapshot after = SceneRuns.Capture(world);
            for (int i = 0; i < before.Sprites.Count; i++)
            {
                Sprite was = before.Sprites[i];
                Sprite now = after.Sprites[i];
                Assert.Equal(was.Entity, now.Entity);
                Assert.NotEqual(was.Local.Position, now.Local.Position);
                Assert.InRange(now.Local.Position.X, 0f, Bounds.Width);
                Assert.InRange(now.Local.Position.Y, 0f, Bounds.Height);
            }
        }

        tracking.ThrowIfLeaks();
    }

    [Fact]
    public void WorldTransforms_Written()
    {
        // The game on the headless host without graphics: MoveSprites in FixedUpdate, the world's TransformSystem after.
        using HeadlessHost host = SceneRuns.Host();
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 50 }));

        HostRunResult result = host.Run(game, 30);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([MoveSprites.SystemName], game.FixedUpdateSystems);
        Assert.DoesNotContain(MoveSprites.SystemName, game.UpdateSystems);
        Assert.True(game.FixedSteps >= 25, $"{game.FixedSteps} fixed steps");
        SceneSnapshot initial = game.Initial!;
        SceneSnapshot final = game.Final!;
        Assert.Equal(50, final.Sprites.Count);
        for (int i = 0; i < final.Sprites.Count; i++)
        {
            Sprite sprite = final.Sprites[i];
            Assert.NotEqual(initial.Sprites[i].Local.Position, sprite.Local.Position);
            Assert.Equal(sprite.Local.ToMatrix(), sprite.World.Matrix);
        }

        Assert.Equal(final.Sprites.Select(s => Matrix3x2.CreateTranslation(s.Local.Position)), final.Sprites.Select(s => s.World.Matrix));
    }

    private static Entity Spawn(EcsWorld world, Vector2 position, Vector2 velocity) => world.Spawn(
        new LocalTransform2D { Position = position, Rotation = 0f, Scale = Vector2.One },
        new WorldTransform2D { Matrix = Matrix3x2.CreateTranslation(position) },
        new Velocity2D { Value = velocity },
        new SpriteTint { Rgba = 0xFFFFFFFFu });
}
