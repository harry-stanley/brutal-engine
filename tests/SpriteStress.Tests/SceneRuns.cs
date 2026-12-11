using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;

namespace SpriteStress.Tests;

/// <summary>Helpers that run the game on the headless host and read a world's sprites.</summary>
internal static class SceneRuns
{
    /// <summary>A headless host for the sample's engine options; without a backend the runs have no surface (--no-graphics).</summary>
    public static HeadlessHost Host(FakeGraphicsBackend? backend = null, WindowSize? size = null) =>
        new(new HeadlessHostOptions
        {
            Engine = SpriteStressGame.CreateEngineOptions(new SampleOptions()) with
            {
                Headless = HeadlessMode.Offscreen,
                Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose
                Window = new WindowOptions { ContentSize = size ?? new WindowSize(1280, 720) },
            },
            Graphics = backend,
        });

    /// <summary>A world on a tracking allocator, for the spawner and system rows.</summary>
    public static EcsWorld NewWorld(out TrackingAllocator tracking)
    {
        tracking = new TrackingAllocator(new HeapAllocator(), "SpriteStress.Tests");
        return new EcsWorld(new WorldOptions { Allocator = tracking });
    }

    /// <summary>
    /// Every sprite's entity and component data in query order, as bytes, plus each sprite's values: what two runs must
    /// match byte for byte.
    /// </summary>
    public static SceneSnapshot Capture(EcsWorld world)
    {
        List<byte> bytes = [];
        List<Sprite> sprites = [];
        using Query query = world.Query().Read<LocalTransform2D>().Read<WorldTransform2D>().Read<Velocity2D>().Read<SpriteTint>().Build();
        foreach (ChunkView chunk in query)
        {
            ReadOnlySpan<Entity> entities = chunk.Entities;
            ReadOnlySpan<LocalTransform2D> locals = chunk.Read<LocalTransform2D>();
            ReadOnlySpan<WorldTransform2D> worlds = chunk.Read<WorldTransform2D>();
            ReadOnlySpan<Velocity2D> velocities = chunk.Read<Velocity2D>();
            ReadOnlySpan<SpriteTint> tints = chunk.Read<SpriteTint>();
            bytes.AddRange(MemoryMarshal.AsBytes(entities));
            bytes.AddRange(MemoryMarshal.AsBytes(locals));
            bytes.AddRange(MemoryMarshal.AsBytes(worlds));
            bytes.AddRange(MemoryMarshal.AsBytes(velocities));
            bytes.AddRange(MemoryMarshal.AsBytes(tints));
            for (int i = 0; i < entities.Length; i++)
            {
                sprites.Add(new Sprite(entities[i], locals[i], worlds[i], velocities[i], tints[i]));
            }
        }

        return new SceneSnapshot([.. bytes], sprites, world.EntityCount);
    }

    /// <summary>The names of the systems a schedule ran last, in order.</summary>
    public static string[] SystemNames(Schedule schedule)
    {
        var timings = new SystemTiming[schedule.SystemCount];
        int count = schedule.GetTimings(timings);
        string[] names = new string[count];
        for (int i = 0; i < count; i++)
        {
            names[i] = timings[i].Name;
        }

        return names;
    }
}

/// <summary>A world's sprites: their bytes, their values and the world's entity count.</summary>
internal sealed record SceneSnapshot(byte[] Bytes, IReadOnlyList<Sprite> Sprites, int EntityCount);

/// <summary>One sprite's entity and components.</summary>
internal readonly record struct Sprite(Entity Entity, LocalTransform2D Local, WorldTransform2D World, Velocity2D Velocity, SpriteTint Tint);

/// <summary>
/// The game with probes: captures the world's sprites after the game's initialisation and before its shutdown, with the
/// fixed steps run and the names of the systems the loop schedules ran last.
/// </summary>
internal sealed class ProbedGame(SpriteStressGame game) : IGame
{
    public SceneSnapshot? Initial { get; private set; }

    public SceneSnapshot? Final { get; private set; }

    public long FixedSteps { get; private set; }

    public string[] FixedUpdateSystems { get; private set; } = [];

    public string[] UpdateSystems { get; private set; } = [];

    public bool[] Registered { get; private set; } = [];

    public void ConfigureModules(ModuleRegistry modules) => game.ConfigureModules(modules);

    public Result Initialize(EngineContext context)
    {
        Result result = game.Initialize(context);
        Initial = SceneRuns.Capture(context.World);
        return result;
    }

    public void Shutdown(EngineContext context)
    {
        EcsWorld world = context.World;
        Final = SceneRuns.Capture(world);
        FixedSteps = context.FrameClock.StepCount;
        FixedUpdateSystems = SceneRuns.SystemNames(world.Schedules[ScheduleLabel.FixedUpdate]);
        UpdateSystems = SceneRuns.SystemNames(world.Schedules[ScheduleLabel.Update]);
        Registered =
        [
            world.Components.TryGetId(StableComponentId.FromFullName("SpriteStress.Components.Velocity2D"), out _),
            world.Components.TryGetId(StableComponentId.FromFullName("SpriteStress.Components.SpriteTint"), out _),
        ];
        game.Shutdown(context);
    }
}
