using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime;
using BrutalEngine.World;
using SpriteStress.Rendering;
using SpriteStress.Systems;

namespace SpriteStress;

/// <summary>
/// The game: draws the scene with a <see cref="SpriteRenderer"/>, spawns it (<see cref="SceneSpawner"/>) and adds
/// <see cref="MoveSprites"/> to the world's <see cref="ScheduleLabel.FixedUpdate"/>; the world's own transform system
/// writes the world transforms. Main thread only, as the host calls it.
/// </summary>
/// <param name="options">The sample's options.</param>
internal sealed class SpriteStressGame(SampleOptions options) : Game
{
    /// <summary>
    /// The host's options for a run of the sample: its names and the engine's share of the command line, and with
    /// <see cref="SampleOptions.Benchmark"/> the optional <see cref="GraphicsFeatures.TimestampQueries"/>, so the
    /// benchmark can read GPU times (a plain run doesn't pay for the queries).
    /// </summary>
    /// <param name="options">The sample's options.</param>
    /// <returns>New options; everything else keeps the engine's defaults. Allocates.</returns>
    public static EngineOptions CreateEngineOptions(SampleOptions options) => new()
    {
        Organization = "BrutalEngine",
        Application = "SpriteStress",
        CommandLine = options.EngineArguments,
        Graphics = new GraphicsSettings { OptionalFeatures = options.Benchmark is null ? GraphicsFeatures.None : GraphicsFeatures.TimestampQueries },
    };

    /// <summary>Adds the <see cref="SpriteRenderer"/>, sized for <see cref="SampleOptions.Sprites"/> sprites.</summary>
    /// <param name="modules">The run's module registry.</param>
    /// <exception cref="ArgumentNullException"><paramref name="modules"/> is null.</exception>
    public override void ConfigureModules(ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules.Add(new SpriteRenderer(options.Sprites));
    }

    /// <summary>
    /// Spawns <see cref="SampleOptions.Sprites"/> sprites from <see cref="SampleOptions.Seed"/> inside bounds the size of
    /// the main window's content area as the run's options give it (<see cref="SceneBounds.FromContentSize"/>; also
    /// without a window; taken once, here), then adds <see cref="MoveSprites"/> over the same bounds to
    /// <see cref="ScheduleLabel.FixedUpdate"/> as <see cref="MoveSprites.SystemName"/>. Allocates (setup work).
    /// </summary>
    /// <param name="context">The run's services.</param>
    /// <returns><see cref="Result.Success"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    public override Result Initialize(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bounds = SceneBounds.FromContentSize(context.Options.Window.ContentSize);
        EcsWorld world = context.World;
        SceneSpawner.Spawn(world, options.Sprites, options.Seed, bounds);
        world.Schedules[ScheduleLabel.FixedUpdate].Add(new MoveSprites(bounds), new SystemOptions { Name = MoveSprites.SystemName });
        return Result.Success;
    }
}
