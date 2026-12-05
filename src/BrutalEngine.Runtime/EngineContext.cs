using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Runtime;

/// <summary>
/// The engine's services, given to the game and to every module (docs/design/runtime.md section 2).
/// </summary>
/// <remarks>
/// <para>
/// The host creates one per run, on the main thread. Every member checks that it is called on that thread and throws
/// <see cref="WrongThreadException"/> naming the member otherwise, in every build.
/// </para>
/// <para>
/// The context doesn't own the services it exposes: the host creates and disposes them.
/// </para>
/// </remarks>
public sealed class EngineContext
{
    private readonly ThreadAffinity _mainThread;
    private readonly Logger _logger;
    private readonly ModuleRegistry _modules;

    /// <summary>Creates a context on the calling thread, which becomes its main thread.</summary>
    /// <param name="logger">The run's logger. Not owned.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/>.</exception>
    internal EngineContext(Logger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _mainThread = ThreadAffinity.CurrentThread();
        _logger = logger;
        _modules = new ModuleRegistry(_mainThread);
    }

    /// <summary>The run's logger. Main thread only (the logger itself may be used from any thread).</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public Logger Logger
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Logger");
            return _logger;
        }
    }

    /// <summary>The module registry. Main thread only.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public ModuleRegistry Modules
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Modules");
            return _modules;
        }
    }
}
