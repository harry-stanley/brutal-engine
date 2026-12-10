using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;
using CsCheck;
using Xunit;

namespace BrutalEngine.Generators.Tests.Systems;

/// <summary>The generated loop against a hand-written chunk loop, and its allocation.</summary>
public sealed class SystemGeneratorProperties
{
    [Fact]
    public void MatchesHandWrittenLoop()
    {
        // Per entity: its shape (mostly Position and Velocity, so that archetype spans several chunks), its Position and
        // Velocity, and the frame after which it is despawned (3 and 4: never), which moves rows between frames.
        Gen.Select(Gen.Int[0, 15], Gen.Float[-100f, 100f], Gen.Float[-100f, 100f], Gen.Float[-100f, 100f], Gen.Float[-100f, 100f], Gen.Int[0, 4])
            .Array[0, 3000]
            .Sample(Check, iter: 25, threads: 1);
    }

    [Fact]
    public void Run_DoesNotAllocate()
    {
        TrackingAllocator tracking = SystemGeneratorTests.NewTracking();
        using (EcsWorld world = SystemGeneratorTests.NewWorld(tracking))
        {
            // A context, an entity span, a change filter and eight columns, over several chunks.
            Schedule schedule = world.Schedules[ScheduleLabel.Update];
            _ = SystemSnippet.Add(schedule, "MoveSystem");
            var sum = (ISumSystem)SystemSnippet.Add(schedule, "SumSystem");
            _ = SystemSnippet.Add(schedule, "EightSystem");
            for (int i = 0; i < 2000; i++)
            {
                _ = world.Spawn(new Position(i, i), new Velocity(1, 1), new Health(i));
                if (i < 300)
                {
                    Entity slots = world.Spawn(new Slot<S1>(i), new Slot<S2>(i), new Slot<S3>(i), new Slot<S4>(i));
                    world.Add(slots, new Slot<S5>(i));
                    world.Add(slots, new Slot<S6>(i));
                    world.Add(slots, new Slot<S7>(i));
                    world.Add(slots, new Slot<S8>(i));
                }
            }

            var delta = TimeSpan.FromMilliseconds(16);
            for (int i = 0; i < 16; i++)
            {
                world.RunSchedule(ScheduleLabel.Update, delta);
            }

            long sumBefore = sum.Sum;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++)
            {
                world.RunSchedule(ScheduleLabel.Update, delta);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.True(sum.Sum > sumBefore, "the systems didn't run");
        }

        tracking.ThrowIfLeaks();
    }

    private static void Check((int Shape, float Px, float Py, float Vx, float Vy, int DespawnAfter)[] specs)
    {
        TrackingAllocator tracking = SystemGeneratorTests.NewTracking();
        using (EcsWorld generated = SystemGeneratorTests.NewWorld(tracking))
        using (EcsWorld handWritten = SystemGeneratorTests.NewWorld(tracking))
        {
            _ = SystemSnippet.Add(generated.Schedules[ScheduleLabel.Update], "MoveSystem");
            Entity[] a = Spawn(generated, specs);
            Entity[] b = Spawn(handWritten, specs);
            using Query movers = handWritten.Query().Write<Position>().Read<Velocity>().Without<Frozen>().Build();
            for (int frame = 0; frame < 3; frame++)
            {
                var delta = TimeSpan.FromMilliseconds(10 + (7 * frame));
                generated.RunSchedule(ScheduleLabel.Update, delta);
                float dt = (float)delta.TotalSeconds;
                foreach (ChunkView chunk in movers)
                {
                    Span<Position> positions = chunk.Write<Position>();
                    ReadOnlySpan<Velocity> velocities = chunk.Read<Velocity>();
                    for (int i = 0; i < positions.Length; i++)
                    {
                        positions[i].X += velocities[i].X * dt;
                        positions[i].Y += velocities[i].Y * dt;
                    }
                }

                for (int i = 0; i < specs.Length; i++)
                {
                    if (specs[i].DespawnAfter == frame)
                    {
                        generated.Despawn(a[i]);
                        handWritten.Despawn(b[i]);
                    }
                }
            }

            for (int i = 0; i < specs.Length; i++)
            {
                Assert.Equal(handWritten.IsAlive(b[i]), generated.IsAlive(a[i]));
                if (generated.IsAlive(a[i]) && generated.Has<Position>(a[i]))
                {
                    Position expected = handWritten.Get<Position>(b[i]);
                    Position actual = generated.Get<Position>(a[i]);
                    Assert.Equal(BitConverter.SingleToInt32Bits(expected.X), BitConverter.SingleToInt32Bits(actual.X));
                    Assert.Equal(BitConverter.SingleToInt32Bits(expected.Y), BitConverter.SingleToInt32Bits(actual.Y));
                }
            }
        }

        tracking.ThrowIfLeaks();
    }

    /// <summary>
    /// Spawns one entity per spec: no Position for shape 0, Frozen for shape 1, Health for shapes 2 and 3, no Velocity
    /// for shape 4; otherwise Position and Velocity alone.
    /// </summary>
    private static Entity[] Spawn(EcsWorld world, (int Shape, float Px, float Py, float Vx, float Vy, int DespawnAfter)[] specs)
    {
        var entities = new Entity[specs.Length];
        for (int i = 0; i < specs.Length; i++)
        {
            (int shape, float px, float py, float vx, float vy, _) = specs[i];
            entities[i] = shape == 0 ? world.Spawn(new Velocity(vx, vy)) : world.Spawn(new Position(px, py));
            if (shape is not 0 and not 4)
            {
                world.Add(entities[i], new Velocity(vx, vy));
            }

            if (shape == 1)
            {
                world.Add(entities[i], default(Frozen));
            }
            else if (shape is 2 or 3)
            {
                world.Add(entities[i], new Health(i));
            }
        }

        return entities;
    }
}
