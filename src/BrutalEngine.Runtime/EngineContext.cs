using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.World;

namespace BrutalEngine.Runtime;

/// <summary>
/// The engine's services, given to the game and to every module (docs/design/runtime.md section 2).
/// </summary>
/// <remarks>
/// <para>
/// <b>Main thread only.</b> The host creates one per run, on the main thread. Every member except
/// <see cref="RequestExit"/> checks that it is called on that thread and throws <see cref="WrongThreadException"/> naming
/// the member otherwise, in every build. <see cref="RequestExit"/> may be called from any thread.
/// </para>
/// <para>
/// <b>Ownership.</b> The context doesn't own the services it exposes: the host creates them before the context and
/// disposes them after the run, in its own order. A service the run has no use for is absent: <see cref="Window"/> and
/// <see cref="Graphics"/> are <see langword="null"/> and <see cref="Swapchain"/> is the null handle when the platform runs
/// without a surface.
/// </para>
/// <para>
/// <b>Allocation.</b> Reading a member, <see cref="RequestExit"/> and <see cref="MarkFrameNonSteady"/> allocate nothing.
/// </para>
/// </remarks>
public sealed class EngineContext
{
    private readonly ThreadAffinity _mainThread;
    private readonly EngineOptions _options;
    private readonly Logger _logger;
    private readonly IPlatform _platform;
    private readonly IWindow? _window;
    private readonly GraphicsDevice? _graphics;
    private SwapchainHandle _swapchain;
    private readonly EcsWorld _world;
    private readonly VirtualFileSystem _files;
    private readonly ModuleRegistry _modules;
    private readonly FixedStepClock _frameClock;
    private readonly MemoryLogSink _logTail;
    private readonly List<HostFailure> _degradations = [];
    private readonly ReadOnlyCollection<HostFailure> _degradationsView;
    private HostPhase _phase;
    private volatile bool _exitRequested;
    private bool _frameNonSteady;

    /// <summary>Creates a context on the calling thread, which becomes its main thread. None of the services is owned.</summary>
    /// <param name="options">The run's options, after the command line and <c>engine.json</c> were applied.</param>
    /// <param name="logger">The run's logger.</param>
    /// <param name="platform">The platform.</param>
    /// <param name="window">The main window, or <see langword="null"/> when the platform runs without a surface.</param>
    /// <param name="graphics">The graphics device, or <see langword="null"/> when the platform runs without a surface.</param>
    /// <param name="swapchain">The window's swapchain; the null handle when the platform runs without a surface.</param>
    /// <param name="world">The run's world.</param>
    /// <param name="files">The virtual file system.</param>
    /// <param name="frameClock">The frame loop's fixed-step clock.</param>
    /// <param name="logTail">The logger's memory sink.</param>
    /// <exception cref="ArgumentNullException">A parameter that isn't nullable is <see langword="null"/>.</exception>
    internal EngineContext(
        EngineOptions options,
        Logger logger,
        IPlatform platform,
        IWindow? window,
        GraphicsDevice? graphics,
        SwapchainHandle swapchain,
        EcsWorld world,
        VirtualFileSystem files,
        FixedStepClock frameClock,
        MemoryLogSink logTail)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(frameClock);
        ArgumentNullException.ThrowIfNull(logTail);
        _mainThread = ThreadAffinity.CurrentThread();
        _options = options;
        _logger = logger;
        _platform = platform;
        _window = window;
        _graphics = graphics;
        _swapchain = swapchain;
        _world = world;
        _files = files;
        _frameClock = frameClock;
        _logTail = logTail;
        _modules = new ModuleRegistry(_mainThread);
        _degradationsView = _degradations.AsReadOnly();
    }

    /// <summary>The run's options, after the command line and <c>engine.json</c> were applied.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public EngineOptions Options
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Options");
            return _options;
        }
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

    /// <summary>The platform.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public IPlatform Platform
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Platform");
            return _platform;
        }
    }

    /// <summary>The main window, or <see langword="null"/> when the platform runs without a surface.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public IWindow? Window
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Window");
            return _window;
        }
    }

    /// <summary>The graphics device, or <see langword="null"/> when the platform runs without a surface.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public GraphicsDevice? Graphics
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Graphics");
            return _graphics;
        }
    }

    /// <summary>
    /// The main window's swapchain; the null handle when the platform runs without a surface. The host destroys and
    /// recreates it after an acquire reports <see cref="AcquireStatus.SurfaceLost"/>, so read it each frame.
    /// </summary>
    /// <remarks>The host's internal setter checks the main thread too.</remarks>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public SwapchainHandle Swapchain
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Swapchain");
            return _swapchain;
        }

        // The host sets it when it recreates the swapchain, stored as given; the null handle while there is none.
        internal set
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Swapchain");
            _swapchain = value;
        }
    }

    /// <summary>The run's world, where modules and the game register systems.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public EcsWorld World
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.World");
            return _world;
        }
    }

    /// <summary>The virtual file system: <c>res://</c> always, <c>user://</c> unless the user data step degraded.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public VirtualFileSystem Files
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Files");
            return _files;
        }
    }

    /// <summary>The module registry.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public ModuleRegistry Modules
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Modules");
            return _modules;
        }
    }

    /// <summary>The frame loop's fixed-step clock: its step counts and spiral counter.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public FixedStepClock FrameClock
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.FrameClock");
            return _frameClock;
        }
    }

    /// <summary>The logger's memory sink: the recent log entries the crash report and the debug overlay show.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public MemoryLogSink LogTail
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.LogTail");
            return _logTail;
        }
    }

    /// <summary>Where the run is: <see cref="HostPhase.Starting"/> until the host moves it on.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public HostPhase Phase
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Phase");
            return _phase;
        }
    }

    /// <summary>The failures the run continues without, in the order they happened.</summary>
    /// <remarks>A read-only view of the host's list, not a copy: it shows failures the host records later.</remarks>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public IReadOnlyList<HostFailure> Degradations
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.Degradations");
            return _degradationsView;
        }
    }

    /// <summary>Asks the frame loop to end after the current frame. Any thread; calling it again changes nothing.</summary>
    /// <remarks>Sets a volatile flag that the loop reads once per frame, so the next read sees it.</remarks>
    public void RequestExit() => _exitRequested = true;

    /// <summary>
    /// Marks the current frame as doing load-time work (creating GPU objects, loading), so the host leaves its managed
    /// allocations out of the steady-state allocation measurement. The host clears the mark once per frame, and after each
    /// iteration of a minimised wait (which isn't measured), so a mark made there doesn't carry over to the next frame.
    /// </summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    public void MarkFrameNonSteady()
    {
        _mainThread.ThrowIfNotCurrentThread("EngineContext.MarkFrameNonSteady");
        _frameNonSteady = true;
    }

    /// <summary>Whether <see cref="RequestExit"/> has been called, on any thread.</summary>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    internal bool ExitRequested
    {
        get
        {
            _mainThread.ThrowIfNotCurrentThread("EngineContext.ExitRequested");
            return _exitRequested;
        }
    }

    /// <summary>Returns whether <see cref="MarkFrameNonSteady"/> was called since the last call, and clears the mark.</summary>
    /// <returns>Whether the frame was marked.</returns>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    internal bool ConsumeFrameNonSteady()
    {
        _mainThread.ThrowIfNotCurrentThread("EngineContext.ConsumeFrameNonSteady");
        bool marked = _frameNonSteady;
        _frameNonSteady = false;
        return marked;
    }

    /// <summary>Moves the run to a phase.</summary>
    /// <param name="phase">The new phase, stored as given.</param>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    internal void SetPhase(HostPhase phase)
    {
        _mainThread.ThrowIfNotCurrentThread("EngineContext.SetPhase");
        _phase = phase;
    }

    /// <summary>Records a failure the run continues without.</summary>
    /// <param name="failure">The failure.</param>
    /// <exception cref="WrongThreadException">Called off the main thread.</exception>
    internal void AddDegradation(HostFailure failure)
    {
        _mainThread.ThrowIfNotCurrentThread("EngineContext.AddDegradation");
        _degradations.Add(failure);
    }
}
