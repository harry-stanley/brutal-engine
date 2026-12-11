using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime;

namespace SpriteStress;

/// <summary>
/// The game: spawns the scene (<see cref="SceneSpawner"/>). Main thread only, as the host calls it.
/// </summary>
/// <param name="options">The sample's options.</param>
internal sealed class SpriteStressGame(SampleOptions options) : Game
{
    /// <summary>The host's options for a run of the sample: its names and the engine's share of the command line.</summary>
    /// <param name="options">The sample's options.</param>
    /// <returns>New options; everything else keeps the engine's defaults. Allocates.</returns>
    public static EngineOptions CreateEngineOptions(SampleOptions options) => new()
    {
        Organization = "BrutalEngine",
        Application = "SpriteStress",
        CommandLine = options.EngineArguments,
    };

    /// <summary>
    /// Spawns <see cref="SampleOptions.Sprites"/> sprites from <see cref="SampleOptions.Seed"/> inside bounds the size of
    /// the main window's content area as the run's options give it (<see cref="SceneBounds.FromContentSize"/>; also
    /// without a window; taken once, here). Allocates (setup work).
    /// </summary>
    /// <param name="context">The run's services.</param>
    /// <returns><see cref="Result.Success"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is null.</exception>
    public override Result Initialize(EngineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var bounds = SceneBounds.FromContentSize(context.Options.Window.ContentSize);
        SceneSpawner.Spawn(context.World, options.Sprites, options.Seed, bounds);
        return Result.Success;
    }
}
