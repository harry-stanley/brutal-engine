using System;
using System.Numerics;
using BrutalEngine.Core.Memory;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;

namespace BrutalEngine.Aot.Smoke;

/// <summary>
/// A generated system's first run through a schedule, measured (docs/design/world.md, section 10): the schedule is
/// built and its run path warmed with another generated system, then the first run of a newly added generated system
/// must allocate no managed bytes. A game whose system first runs in a steady frame (SpriteStress without graphics)
/// depends on it.
/// </summary>
/// <remarks>
/// Takes no options and needs no GPU. Meant for the NativeAOT executable, where the first interface call from a call
/// site to a new receiver type allocates 32 bytes while the runtime resolves the dispatch cell; it passes under the
/// JIT too. The window holds a whole <see cref="Schedule.Run"/>: the warm system's run, the new system's first run and
/// the end-of-run playback.
/// </remarks>
internal static class GeneratedSystemFirstRunScenario
{
    /// <summary>The scenario's name on the command line.</summary>
    public const string Name = "generated-system-first-run";

    private const int EntityCount = 64;
    private const int WarmRuns = 3;

    /// <summary>Runs the scenario.</summary>
    /// <returns>
    /// <see cref="ExitCode.Pass"/>; <see cref="ExitCode.Allocation"/> when the measured run allocated managed bytes;
    /// <see cref="ExitCode.WorldMismatch"/> when a system didn't visit every entity once per run; or
    /// <see cref="ExitCode.Leak"/> when the world left native memory allocated after it was disposed.
    /// </returns>
    public static ExitCode Run()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), "first-run");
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

        return result;
    }

    private static ExitCode RunWorld(EcsWorld world)
    {
        for (int i = 0; i < EntityCount; i++)
        {
            _ = world.Spawn(LocalTransform2D.Identity, new Velocity { Value = Vector2.One });
        }

        Schedule schedule = world.Schedules[ScheduleLabel.Update];
        WarmUpSystem warm = new();
        schedule.Add(warm, new SystemOptions { Name = "WarmUp" });
        var delta = TimeSpan.FromSeconds(1);
        for (int run = 0; run < WarmRuns; run++)
        {
            schedule.Run(delta);
        }

        FirstRunSystem first = new();
        schedule.Add(first, new SystemOptions { Name = "FirstRun" });
        _ = schedule.Build();

        long before = GC.GetAllocatedBytesForCurrentThread();
        schedule.Run(delta);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Console.WriteLine($"first-run: {allocated} managed bytes over the run holding the generated system's first run");
        bool visited = first.Visits == EntityCount && warm.Visits == EntityCount * (WarmRuns + 1);
        Console.WriteLine($"first-run: visits {first.Visits} (first), {warm.Visits} (warm-up)");
        return !visited ? ExitCode.WorldMismatch
            : allocated != 0 ? ExitCode.Allocation
            : ExitCode.Pass;
    }
}

/// <summary>A generated system that warms the schedule's run path before the measured run.</summary>
[EcsSystem]
internal sealed partial class WarmUpSystem
{
    /// <summary>The number of <c>Execute</c> calls so far.</summary>
    public long Visits { get; private set; }

    private void Execute(ref LocalTransform2D transform, in Velocity velocity)
    {
        transform.Position += velocity.Value;
        Visits++;
    }
}

/// <summary>The generated system whose first run is measured: a type the schedule hasn't run before.</summary>
[EcsSystem]
internal sealed partial class FirstRunSystem
{
    /// <summary>The number of <c>Execute</c> calls so far.</summary>
    public long Visits { get; private set; }

    private void Execute(ref LocalTransform2D transform, in Velocity velocity)
    {
        transform.Position -= velocity.Value;
        Visits++;
    }
}
