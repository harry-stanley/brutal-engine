using BrutalEngine.Core;

namespace BrutalEngine.Runtime;

/// <summary>
/// A game the host runs: it adds its modules, initialises its systems and content, and shuts down
/// (docs/design/runtime.md section 1). <see cref="Game"/> implements it with no-op defaults.
/// </summary>
/// <remarks>
/// The host calls every member once per run, on the main thread (the thread that called <c>GameHost.Run</c> or
/// <c>GameHost.Execute</c>), in this order: <see cref="ConfigureModules"/>, <see cref="Initialize"/>, then
/// <see cref="Shutdown"/> after the last frame. A member is called only if the run got that far: a failed start-up
/// step before it skips it, and <see cref="Shutdown"/> is called only after <see cref="Initialize"/> succeeded. The host
/// doesn't own or dispose the game.
/// </remarks>
public interface IGame
{
    /// <summary>
    /// Adds the game's modules with <see cref="ModuleRegistry.Add"/>, at the host's <see cref="HostStep.Modules"/> step,
    /// after the host's own modules and before any module starts.
    /// </summary>
    /// <param name="modules">The run's module registry, open for <see cref="ModuleRegistry.Add"/> during this call only.</param>
    public void ConfigureModules(ModuleRegistry modules);

    /// <summary>
    /// Initialises the game at the host's <see cref="HostStep.GameInitialize"/> step, after every module started: adds
    /// its systems to the world's schedules, creates its first entities and loads what it needs to start.
    /// </summary>
    /// <param name="context">The run's services.</param>
    /// <returns>
    /// Success; or the failure that stops start-up. The host then undoes the steps that completed (without calling
    /// <see cref="Shutdown"/>) and the run ends with <see cref="HostExitCode.StartupFailed"/>.
    /// </returns>
    public Result Initialize(EngineContext context);

    /// <summary>
    /// Shuts the game down at the host's <see cref="HostStep.GameShutdown"/> step, after the last frame and before the
    /// modules stop. Called only when <see cref="Initialize"/> succeeded.
    /// </summary>
    /// <param name="context">The run's services, all still usable.</param>
    public void Shutdown(EngineContext context);
}
