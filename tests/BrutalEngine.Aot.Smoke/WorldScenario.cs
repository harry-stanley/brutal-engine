using System;
using System.Numerics;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;
using BrutalEngine.World.Commands;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.Aot.Smoke;

/// <summary>
/// A world with generated components and a generated system (docs/design/world.md section 9): 100,000 entities, 60
/// frames of the generated <see cref="MoveSystem"/> and the world's <see cref="TransformSystem"/>, then every entity
/// despawned through a <see cref="CommandBuffer"/>. Run under the JIT and as a NativeAOT executable, it proves the
/// generators' output, the registry, queries, schedules, the hierarchy walk and playback in both.
/// </summary>
/// <remarks>
/// Takes no options and needs no GPU. Every coordinate is a small whole number, summed in <see langword="double"/>, so
/// the sums are exact in any order; the expected ones are computed here by a plain loop over the spawn indices,
/// independently of the world.
/// </remarks>
internal static class WorldScenario
{
    /// <summary>The scenario's name on the command line.</summary>
    public const string Name = "world";

    private const int EntityCount = 100_000;
    private const int Frames = 60;

    // Every tenth entity is frozen (the system skips it); every hundredth plus one is the child of the one before it.
    private const int FrozenEvery = 10;
    private const int FamilyEvery = 100;

    /// <summary>Runs the scenario.</summary>
    /// <returns>
    /// <see cref="ExitCode.Pass"/>; <see cref="ExitCode.WorldMismatch"/> for a wrong sum or count; or
    /// <see cref="ExitCode.Leak"/> when the world left native memory allocated after it was disposed.
    /// </returns>
    public static ExitCode Run()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), "world");
        ExitCode result;
        using (EcsWorld world = new(new WorldOptions { Allocator = allocator }))
        {
            result = RunWorld(world);
        }

        if (allocator.LiveAllocationCount != 0)
        {
            Console.WriteLine(allocator.CreateLeakReport());
            return ExitCode.Leak;
        }

        Console.WriteLine($"world: no leaks ({allocator.TotalAllocationCount} native allocations, peak {allocator.PeakLiveBytes} bytes)");
        return result;
    }

    private static ExitCode RunWorld(EcsWorld world)
    {
        var entities = new Entity[EntityCount];
        for (int i = 0; i < EntityCount; i++)
        {
            LocalTransform2D local = LocalTransform2D.Identity;
            local.Position = StartOf(i);
            Velocity velocity = new() { Value = VelocityOf(i) };
            entities[i] = i % FrozenEvery == FrozenEvery - 1
                ? world.Spawn(local, default(WorldTransform2D), velocity, default(Frozen))
                : world.Spawn(local, default(WorldTransform2D), velocity);
            if (i % FamilyEvery == 1)
            {
                world.SetParent(entities[i], entities[i - 1]);
            }
        }

        MoveSystem move = new();
        world.Schedules[ScheduleLabel.Update].Add(move, new SystemOptions { Name = "Move" });
        var delta = TimeSpan.FromSeconds(1);
        for (int frame = 0; frame < Frames; frame++)
        {
            world.RunSchedule(ScheduleLabel.Update, delta);
            world.RunSchedule(ScheduleLabel.PostUpdate, delta);
        }

        (Sum local, Sum world, long visits, long indices) expected = Expected(entities);
        (Sum local, Sum world) actual = Sums(world);
        bool ok = Check("local position sum", expected.local, actual.local);
        ok &= Check("world translation sum", expected.world, actual.world);
        ok &= Check("Execute calls", expected.visits, move.Visits);
        ok &= Check("entity index sum", expected.indices, move.IndexSum);

        using (CommandBuffer commands = new(world))
        {
            foreach (Entity entity in entities)
            {
                commands.Despawn(entity);
            }

            commands.Playback();
        }

        ok &= Check("entities after despawn", 0, world.EntityCount);
        return ok ? ExitCode.Pass : ExitCode.WorldMismatch;
    }

    private static Vector2 StartOf(int i) => new(i % 1000, i % 7);

    private static Vector2 VelocityOf(int i) => new((i % 3) + 1, -(i % 5));

    /// <summary>
    /// What the world must hold after <see cref="Frames"/> frames, from the spawn indices alone, and what the system
    /// must have seen of <paramref name="entities"/>.
    /// </summary>
    private static (Sum Local, Sum World, long Visits, long Indices) Expected(Entity[] entities)
    {
        var locals = new Vector2[EntityCount];
        Sum localSum = default;
        long visits = 0;
        long indices = 0;
        for (int i = 0; i < EntityCount; i++)
        {
            bool frozen = i % FrozenEvery == FrozenEvery - 1;
            locals[i] = StartOf(i) + (frozen ? Vector2.Zero : VelocityOf(i) * Frames);
            localSum = localSum.Add(locals[i]);
            visits += frozen ? 0 : Frames;
            indices += frozen ? 0 : (long)entities[i].Index * Frames;
        }

        // A child's world translation adds its parent's, because every rotation is 0 and every scale 1.
        Sum worldSum = localSum;
        for (int i = 1; i < EntityCount; i += FamilyEvery)
        {
            worldSum = worldSum.Add(locals[i - 1]);
        }

        return (localSum, worldSum, visits, indices);
    }

    private static (Sum Local, Sum World) Sums(EcsWorld world)
    {
        Sum local = default;
        Sum translation = default;
        using Query query = world.Query().Read<LocalTransform2D>().Read<WorldTransform2D>().Build();
        foreach (ChunkView chunk in query)
        {
            ReadOnlySpan<LocalTransform2D> locals = chunk.Read<LocalTransform2D>();
            ReadOnlySpan<WorldTransform2D> worlds = chunk.Read<WorldTransform2D>();
            for (int i = 0; i < locals.Length; i++)
            {
                local = local.Add(locals[i].Position);
                translation = translation.Add(worlds[i].Matrix.Translation);
            }
        }

        return (local, translation);
    }

    private static bool Check<T>(string what, T expected, T actual)
        where T : IEquatable<T>
    {
        bool ok = expected.Equals(actual);
        Console.WriteLine($"world: {what} {actual}{(ok ? string.Empty : $", expected {expected}")}");
        return ok;
    }

    /// <summary>A sum of whole-number coordinates, exact in any order below 2^53.</summary>
    private readonly record struct Sum(double X, double Y)
    {
        public Sum Add(Vector2 value) => new(X + value.X, Y + value.Y);
    }
}

/// <summary>A generated component: units per second.</summary>
[Component]
internal partial struct Velocity
{
    public Vector2 Value;
}

/// <summary>A generated tag: the entity doesn't move.</summary>
[Component]
internal partial struct Frozen
{
}

/// <summary>
/// A generated system with every kind of <c>Execute</c> parameter (context, entity, a written and a read component) and
/// a filter: moves each entity that isn't <see cref="Frozen"/> by its velocity, and counts what it visits.
/// </summary>
[EcsSystem]
internal sealed partial class MoveSystem
{
    /// <summary>The number of <c>Execute</c> calls so far.</summary>
    public long Visits { get; private set; }

    /// <summary>The sum of the visited entities' indices so far.</summary>
    public long IndexSum { get; private set; }

    [Without<Frozen>]
    private void Execute(in SystemContext context, Entity entity, ref LocalTransform2D transform, in Velocity velocity)
    {
        transform.Position += velocity.Value * context.DeltaSeconds;
        Visits++;
        IndexSum += entity.Index;
    }
}
