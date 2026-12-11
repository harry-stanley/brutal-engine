using System;
using BrutalEngine.Core;
using BrutalEngine.Runtime;

namespace SpriteStress.Benchmark;

/// <summary>
/// A game run under the benchmark: adds the <see cref="BenchmarkModule"/> before the game's own modules (so its frame
/// hooks run first among them), and passes every other call to the game unchanged. Main thread only, as the host calls it.
/// </summary>
/// <param name="game">The game to measure.</param>
/// <param name="module">The benchmark's module.</param>
internal sealed class BenchmarkGame(IGame game, BenchmarkModule module) : IGame
{
    /// <summary>Adds the benchmark's module, then the game's modules.</summary>
    /// <param name="modules">The run's module registry.</param>
    public void ConfigureModules(ModuleRegistry modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        modules.Add(module);
        game.ConfigureModules(modules);
    }

    /// <summary>Initialises the game.</summary>
    /// <param name="context">The run's services.</param>
    /// <returns>The game's result.</returns>
    public Result Initialize(EngineContext context) => game.Initialize(context);

    /// <summary>Shuts the game down.</summary>
    /// <param name="context">The run's services.</param>
    public void Shutdown(EngineContext context) => game.Shutdown(context);
}
