using BrutalEngine.Core;

namespace BrutalEngine.Runtime;

/// <summary>
/// A base class for games: every <see cref="IGame"/> member is a virtual no-op, so a game overrides only what it needs
/// (docs/design/runtime.md section 1).
/// </summary>
/// <remarks>
/// The host calls the members as <see cref="IGame"/> describes, on the main thread. The defaults keep no state and
/// allocate nothing.
/// </remarks>
public abstract class Game : IGame
{
    /// <summary>Adds no module. Override it to add the game's modules.</summary>
    /// <param name="modules">The run's module registry.</param>
    public virtual void ConfigureModules(ModuleRegistry modules)
    {
    }

    /// <summary>Does nothing and succeeds. Override it to add systems and load the game's first content.</summary>
    /// <param name="context">The run's services.</param>
    /// <returns><see cref="Result.Success"/>.</returns>
    public virtual Result Initialize(EngineContext context) => Result.Success;

    /// <summary>Does nothing. Override it to save or release what the game holds.</summary>
    /// <param name="context">The run's services.</param>
    public virtual void Shutdown(EngineContext context)
    {
    }
}
