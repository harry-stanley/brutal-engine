using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime.Internal;

namespace BrutalEngine.Runtime;

/// <summary>
/// The run's modules: added while the game configures them, started in dependency order and stopped in reverse
/// (docs/design/runtime.md section 3). Reached through <see cref="EngineContext.Modules"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Main thread only.</b> Every member checks that it is called on the main thread and throws
/// <see cref="WrongThreadException"/> naming the member otherwise, in every build. That check comes before any other.
/// </para>
/// <para>
/// <b>Life.</b> At the host's <see cref="HostStep.Modules"/> step, the host opens the registry for configuration, adds
/// its own modules, lets the game add its modules (<c>IGame.ConfigureModules</c>), then starts them all. At
/// <see cref="HostStep.ModulesStop"/> it stops the started modules in reverse start order.
/// </para>
/// <para>
/// <b>Start failures.</b> A <see cref="ModuleFailurePolicy.Fatal"/> module's failed start stops start-up: the modules
/// already started are stopped in reverse and the host ends the run. A <see cref="ModuleFailurePolicy.Degradable"/>
/// module's failed start marks it <see cref="ModuleState.Degraded"/> with a <see cref="Core.Logging.LogLevel.Warning"/>,
/// and every module that depends on it, directly or not, isn't started and is marked degraded too, with a warning each
/// (or stops start-up, if it is itself fatal). An exception from <see cref="IEngineModule.Start"/> is a crash: it
/// propagates unchanged. A fatal module whose failure stopped start-up stays <see cref="ModuleState.Registered"/> with no
/// error in <see cref="Statuses"/>: only the failure the host gets from starting the modules names it.
/// </para>
/// <para>
/// <b>Frame hooks.</b> When the modules start, the registry lists the started modules that implement
/// <see cref="IFrameModule"/>, in start order, in an array; the frame loop calls their hooks from it, so calling the hooks
/// allocates nothing. A degraded module, one that never started, and every module once the modules stop, gets no hook.
/// </para>
/// <para>
/// The registry doesn't own its modules: it never disposes them. Adding and starting allocate.
/// </para>
/// </remarks>
public sealed class ModuleRegistry
{
    // The host's log category (docs/design/runtime.md section 7): start failures and stop exceptions are the host's report.
    private const string LogCategoryName = "Runtime";

    private readonly ThreadAffinity _mainThread;
    private readonly ModuleRunner _runner = new();

    // Each added module that implements IFrameModule, by name (names are unique); and the started ones, in start order:
    // the hooks' list, built when the modules start and emptied when they stop.
    private readonly Dictionary<string, IFrameModule> _frameCandidates = new(StringComparer.Ordinal);
    private IFrameModule[] _frameModules = [];
    private bool _configuring;

    /// <summary>Creates an empty registry, closed for configuration.</summary>
    /// <param name="mainThread">The main thread: every member checks it.</param>
    internal ModuleRegistry(ThreadAffinity mainThread)
    {
        _mainThread = mainThread;
    }

    /// <summary>
    /// The module statuses: in registration order until the modules start, then in start order. Each entry is the module's
    /// name, its state and the error that degraded it, if any.
    /// </summary>
    /// <remarks>A snapshot: each read allocates a new list, which later changes don't affect.</remarks>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public IReadOnlyList<ModuleStatus> Statuses
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.Statuses");
            return _runner.Statuses();
        }
    }

    /// <summary>Adds a module. Only while the game configures its modules (<c>IGame.ConfigureModules</c>).</summary>
    /// <param name="module">The module. Its <see cref="IEngineModule.Info"/> is read once, here.</param>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called outside the configuration window: before the host opens it or after the modules start. Checked before the
    /// arguments.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="module"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The module's <see cref="IEngineModule.Info"/> is <see langword="null"/>, or a module with the same name (ordinal)
    /// was already added.
    /// </exception>
    public void Add(IEngineModule module)
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.Add");
        if (!_configuring)
        {
            throw new InvalidOperationException(
                "ModuleRegistry.Add may only be called while the game configures its modules (IGame.ConfigureModules), before they start.");
        }

        ArgumentNullException.ThrowIfNull(module);
        ModuleInfo info = module.Info ?? throw new ArgumentException("The module's Info is null.", nameof(module));
        if (_runner.Contains(info.Name))
        {
            throw new ArgumentException($"A module named '{info.Name}' was already added; module names must be unique.", nameof(module));
        }

        _runner.Add(module, info);
        if (module is IFrameModule frameModule)
        {
            _frameCandidates.Add(info.Name, frameModule);
        }
    }

    /// <summary>Returns the first started module, in start order, that is a <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The module type, or a type it derives from or implements.</typeparam>
    /// <returns>The module.</returns>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    /// <exception cref="InvalidOperationException">
    /// No started module is a <typeparamref name="T"/>: none was added, or it hasn't started, is degraded or has stopped.
    /// </exception>
    public T Get<T>()
        where T : class, IEngineModule
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.Get");
        return _runner.FindStarted<T>() ?? throw new InvalidOperationException(
            $"No started module is a {typeof(T).Name}: none was added, or it hasn't started, is degraded or has stopped.");
    }

    /// <summary>Looks for the first started module, in start order, that is a <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The module type, or a type it derives from or implements.</typeparam>
    /// <param name="module">The module, or <see langword="null"/> when no started module is a <typeparamref name="T"/>.</param>
    /// <returns>Whether a started module was found.</returns>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public bool TryGet<T>([NotNullWhen(true)] out T? module)
        where T : class, IEngineModule
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.TryGet");
        module = _runner.FindStarted<T>();
        return module is not null;
    }

    /// <summary>Opens the configuration window: <see cref="Add"/> is allowed until <see cref="Start"/>.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    /// <exception cref="InvalidOperationException">The modules have already started.</exception>
    internal void OpenConfiguration()
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.OpenConfiguration");
        if (_runner.HasStarted)
        {
            throw new InvalidOperationException("The modules have already started; no more can be added.");
        }

        _configuring = true;
    }

    /// <summary>Closes the configuration window and starts every module in dependency order.</summary>
    /// <param name="context">The context handed to each module.</param>
    /// <returns>Success, or the failure that stopped start-up; its message names the module.</returns>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The modules have already started, or a dependency is unknown or circular (before any module starts).
    /// </exception>
    internal Result Start(EngineContext context)
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.Start");
        ArgumentNullException.ThrowIfNull(context);
        _configuring = false;
        Result started = _runner.Start(context, context.Logger.CreateCategory(LogCategoryName));
        _frameModules = StartedFrameModules();
        return started;
    }

    /// <summary>Stops the started modules in reverse start order; does nothing when none is started.</summary>
    /// <param name="context">The context handed to each module.</param>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
    internal void Stop(EngineContext context)
    {
        _mainThread.ThrowIfNotCurrentThread("ModuleRegistry.Stop");
        ArgumentNullException.ThrowIfNull(context);
        _frameModules = [];
        _runner.Stop(context, context.Logger.CreateCategory(LogCategoryName));
    }

    /// <summary>Calls <see cref="IFrameModule.BeginFrame"/> on every started frame module, in start order.</summary>
    /// <param name="frame">The frame.</param>
    /// <remarks>
    /// For the host's frame loop, on the main thread; no thread check, as it runs in every frame. Allocates nothing; an
    /// exception from a hook propagates, and the modules after it aren't called.
    /// </remarks>
    internal void BeginFrame(in FrameContext frame)
    {
        foreach (IFrameModule module in _frameModules)
        {
            module.BeginFrame(in frame);
        }
    }

    /// <summary>Calls <see cref="IFrameModule.Extract"/> on every started frame module, in start order.</summary>
    /// <param name="frame">The frame.</param>
    /// <remarks>As for <see cref="BeginFrame"/>.</remarks>
    internal void Extract(in FrameContext frame)
    {
        foreach (IFrameModule module in _frameModules)
        {
            module.Extract(in frame);
        }
    }

    /// <summary>Calls <see cref="IFrameModule.Prepare"/> on every started frame module, in start order.</summary>
    /// <param name="frame">The frame.</param>
    /// <remarks>As for <see cref="BeginFrame"/>.</remarks>
    internal void Prepare(in FrameContext frame)
    {
        foreach (IFrameModule module in _frameModules)
        {
            module.Prepare(in frame);
        }
    }

    /// <summary>Calls <see cref="IFrameModule.Record"/> on every started frame module, in start order.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="commands">The frame's command list.</param>
    /// <param name="target">The swapchain image and the status of its acquire.</param>
    /// <remarks>As for <see cref="BeginFrame"/>.</remarks>
    internal void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        foreach (IFrameModule module in _frameModules)
        {
            module.Record(in frame, commands, in target);
        }
    }

    /// <summary>Calls <see cref="IFrameModule.EndFrame"/> on every started frame module, in start order.</summary>
    /// <param name="frame">The frame.</param>
    /// <remarks>As for <see cref="BeginFrame"/>.</remarks>
    internal void EndFrame(in FrameContext frame)
    {
        foreach (IFrameModule module in _frameModules)
        {
            module.EndFrame(in frame);
        }
    }

    // The started modules that implement IFrameModule, in start order (the statuses' order once started).
    private IFrameModule[] StartedFrameModules()
    {
        List<IFrameModule> started = [];
        foreach (ModuleStatus status in _runner.Statuses())
        {
            if (status.State == ModuleState.Started && _frameCandidates.TryGetValue(status.Name, out IFrameModule? module))
            {
                started.Add(module);
            }
        }

        return [.. started];
    }
}
