using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;

namespace BrutalEngine.Runtime;

/// <summary>
/// An engine or game service with a start and a stop: started after the core services, in dependency order, and stopped
/// before them, in reverse (docs/design/runtime.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// A module is added to <see cref="EngineContext.Modules"/> while the game configures its modules. The registry reads
/// <see cref="Info"/> once, when the module is added, and calls <see cref="Start"/> and <see cref="Stop"/> at most once
/// each, on the main thread.
/// </para>
/// <para>
/// The registry doesn't own the module beyond calling it: it never disposes it.
/// </para>
/// </remarks>
public interface IEngineModule
{
    /// <summary>The module's description: its name, its dependencies and its failure policy. Read once, when the module is added.</summary>
    public ModuleInfo Info { get; }

    /// <summary>Starts the module, after every module it depends on has started.</summary>
    /// <param name="context">The engine context; main thread only.</param>
    /// <returns>
    /// Success, or the expected failure that keeps the module from starting. A failure applies
    /// <see cref="ModuleInfo.OnStartFailure"/>: <see cref="ModuleFailurePolicy.Fatal"/> stops start-up,
    /// <see cref="ModuleFailurePolicy.Degradable"/> leaves the module and its dependants degraded.
    /// </returns>
    /// <remarks>
    /// Called on the main thread, once. It may allocate. An exception is a crash, not a failed start: it propagates out of
    /// the registry unchanged and the module isn't counted as started.
    /// </remarks>
    public Result Start(EngineContext context);

    /// <summary>Stops the module. Called only if <see cref="Start"/> succeeded, in reverse start order.</summary>
    /// <param name="context">The engine context; main thread only.</param>
    /// <remarks>
    /// Called on the main thread, at most once. It shouldn't throw: an exception is logged at
    /// <see cref="Core.Logging.LogLevel.Error"/> with the module's name, and the next module still stops.
    /// </remarks>
    [SuppressMessage(
        "Naming",
        "CA1716:Identifiers should not match keywords",
        Justification = "The runtime design note names the pair Start and Stop. Stop is a keyword only in Visual Basic, which can still implement the member as [Stop].")]
    public void Stop(EngineContext context);
}
