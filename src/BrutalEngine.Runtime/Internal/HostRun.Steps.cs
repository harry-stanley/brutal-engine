using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The start-up steps of docs/design/runtime.md section 2; each pushes its undo. Configure (validation and the command
// line) ran in GameHost; the graphics steps (HostRun.Graphics.cs) are skipped under HeadlessMode.NoSurface.
internal sealed partial class HostRun
{
    // The memory log sink's capacity: the log tail the crash report and the debug overlay show (section 7).
    private const int MemoryTailEntries = 1000;
    private const int MemoryTailBytes = 256 * 1024;

    // Runs the start-up steps in order until one fails. GraphicsBackend is skipped when HostBackends.Graphics gives the
    // backend; the three graphics steps are skipped without a surface.
    private HostFailure? Start()
    {
        bool graphics = _options.Headless != HeadlessMode.NoSurface;
        _backend = _options.Backends.Graphics;
        return Step(HostStep.Logging, StartLogging)
            ?? (graphics && _backend is null ? Step(HostStep.GraphicsBackend, CreateBackend) : null)
            ?? Step(HostStep.Platform, StartPlatform) ?? Step(HostStep.UserData, MountFiles)
            ?? (graphics ? Step(HostStep.Window, CreateMainWindow) ?? Step(HostStep.GraphicsDevice, CreateDevice) : null)
            ?? Step(HostStep.World, CreateWorld) ?? Step(HostStep.Modules, StartModules)
            ?? Step(HostStep.GameInitialize, InitializeGame);
    }

    // Runs one step; on success the step has pushed its undo. A failure is named after the step; Run reports it.
    private static HostFailure? Step(HostStep step, Func<Result> run) =>
        run().TryGetError(out EngineError error) ? new HostFailure(step, error) : null;

    // Logging: a logger with the console and memory sinks, at the command line's minimum level (Information without one).
    // TODO(#372): take the level from LoggingOptions.MinimumLevel, with the command line still over it.
    private Result StartLogging()
    {
        _console = new ConsoleLogSink(new ConsoleLogSinkOptions());
        _logTail = new MemoryLogSink(MemoryTailEntries, MemoryTailBytes);
        _logger = new Logger(new LoggerOptions { MinimumLevel = _logLevel ?? LogLevel.Information, Sinks = [_console, _logTail] });
        _log = _logger.CreateCategory(LogCategoryName);
        _undo.Push(StopLogging);
        return Result.Success;
    }

    // Flushes and disposes the logger, then the sink it created that holds OS streams; does nothing before Logging, and
    // nothing more the second time.
    private void StopLogging()
    {
        _logger?.Dispose();
        _console?.Dispose();
    }

    // Platform: the backend's factory, with the logger for its BRUTAL log bridge and the graphics backend's loader path.
    private Result StartPlatform()
    {
        Result<IPlatform> created = _createPlatform(new PlatformOptions
        {
            Organization = _options.Organization,
            Application = _options.Application,
            Headless = _options.Headless,
            UserDataDirectory = _options.UserDataDirectory,
            Logger = _logger,
        }, _loaderPath);
        if (!created.TryGetValue(out IPlatform? platform))
        {
            return created.ToResult();
        }

        _platform = platform;
        _facts = _facts.WithPlatform(platform);
        _undo.Push(DisposePlatform);
        return Result.Success;
    }

    // Teardown: the platform, unless a GPU timeout abandoned it (the window it would dispose may have a live device).
    private void DisposePlatform()
    {
        if (!_abandonGpu)
        {
            _platform!.Dispose();
        }
    }

    // UserData: res:// (read-only) at the content directory, and user:// at the user data directory, created if it is
    // missing (an override from the options may not exist yet). A user data directory that can't be had degrades the run.
    private Result MountFiles()
    {
        IPlatform platform = _platform!;
        string content = _options.ContentDirectory ?? platform.BaseDirectory;
        _files.Mount("res", new DirectoryFileSystem(new DirectoryFileSystemOptions { RootDirectory = content, IsReadOnly = true }));
        Result<string> userData = platform.GetUserDataDirectory();
        if (userData.TryGetError(out EngineError error))
        {
            DegradeUserData(error);
            return Result.Success;
        }

        try
        {
            _ = Directory.CreateDirectory(userData.Value);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DegradeUserData(new EngineError(
                ErrorKind.Io, $"The user data directory '{userData.Value}' can't be created: {exception.Message}", exception.HResult));
            return Result.Success;
        }

        _files.Mount("user", new DirectoryFileSystem(new DirectoryFileSystemOptions { RootDirectory = userData.Value }));
        _userDataDirectory = userData.Value;
        return Result.Success;
    }

    private void DegradeUserData(EngineError error)
    {
        Degrade(new HostFailure(HostStep.UserData, error));
        _log.Warning($"There is no user data directory, so the run continues without user://: {error}");
    }

    // World: the run's world, on the engine allocator and the platform's clock, and the context over the services. With
    // the leak check on, the world's allocations are also tracked on their own, for the check after a GPU timeout.
    private Result CreateWorld()
    {
        TimeProvider clock = _platform!.Clock;
        INativeAllocator allocator = EngineAllocator();
        if (_leakTracker is not null)
        {
            _worldLeakTracker = new TrackingAllocator(allocator, "world");
            allocator = _worldLeakTracker;
        }

        _world = new EcsWorld(_options.World with { Allocator = allocator, Clock = clock });
        _undo.Push(_world.Dispose);
        _frameClock = new FixedStepClock(_options.Loop, clock.TimestampFrequency, clock.GetTimestamp());
        _context = new EngineContext(_options, _logger!, _platform, _window, _graphics, _swapchain, _world, _files, _frameClock, _logTail!);
        foreach (HostFailure degradation in _degradations)
        {
            _context.AddDegradation(degradation);
        }

        return Result.Success;
    }

    // The engine allocator, made by the first step that needs it (GraphicsDevice, else World). With the leak check on (by
    // default in development builds), it is wrapped in a tracking allocator whose check is pushed now, below the undo of
    // everything given the wrapper, so it runs once the world and the graphics device are disposed.
    private INativeAllocator EngineAllocator()
    {
        if (_engineAllocator is null)
        {
            _engineAllocator = _options.Allocator ?? new HeapAllocator();
            if (LeakCheckOn)
            {
                _leakTracker = new TrackingAllocator(_engineAllocator, "engine");
                _engineAllocator = _leakTracker;
                _undo.Push(CheckLeaks);
            }
        }

        return _engineAllocator;
    }

    private bool LeakCheckOn => _options.LeakCheck ?? RuntimeFeatures.IsDevelopmentBuild;

    // LeakCheck: memory still allocated through the engine allocator once everything given it is disposed is a leak,
    // logged at Error; the run then ends with exit code 4 unless it already failed. After a GPU timeout only the world's
    // allocations are checked: the abandoned device still holds its own.
    private void CheckLeaks()
    {
        TrackingAllocator? tracker = _abandonGpu ? _worldLeakTracker : _leakTracker;
        try
        {
            tracker?.ThrowIfLeaks();
        }
        catch (NativeMemoryLeakException leak)
        {
            _leaked = true;
            if (_abandonGpu)
            {
                _log.Error($"The leak check, limited to the world's allocations because the graphics device was abandoned, found native memory still allocated after the world was disposed: {leak.Message}");
            }
            else
            {
                _log.Error($"The leak check found native memory still allocated after the world and any graphics device were disposed: {leak.Message}");
            }
        }
    }

    // Modules: the game adds its modules, then they start in dependency order. A fatal module's failure has already
    // stopped the modules that started; degraded modules are recorded.
    private Result StartModules()
    {
        EngineContext context = _context!;
        context.Modules.OpenConfiguration();
        _game.ConfigureModules(context.Modules);
        Result started = context.Modules.Start(context);
        foreach (ModuleStatus status in context.Modules.Statuses)
        {
            if (status is { State: ModuleState.Degraded, Error: { } error })
            {
                Degrade(new HostFailure(HostStep.Modules, error));
            }
        }

        if (started.IsSuccess)
        {
            _undo.Push(() => context.Modules.Stop(context));
        }

        return started;
    }

    // GameInitialize: the game's initialisation, then the three loop schedules are built, so the frame loop won't build
    // them in a frame.
    private Result InitializeGame()
    {
        EngineContext context = _context!;
        Result initialized = _game.Initialize(context);
        if (initialized.IsFailure)
        {
            return initialized;
        }

        ScheduleCollection schedules = _world!.Schedules;
        _ = schedules[ScheduleLabel.FixedUpdate].Build();
        _ = schedules[ScheduleLabel.Update].Build();
        _ = schedules[ScheduleLabel.PostUpdate].Build();
        _undo.Push(() => _game.Shutdown(context));
        return Result.Success;
    }
}
