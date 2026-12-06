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

// The start-up steps of docs/design/runtime.md section 2 that a run without a surface takes; each pushes its undo. Configure
// (validation and the command line) ran in GameHost; the graphics steps and the splash are skipped under
// HeadlessMode.NoSurface.
internal sealed partial class HostRun
{
    // The memory log sink's capacity: the log tail the crash report and the debug overlay show (section 7).
    private const int MemoryTailEntries = 1000;
    private const int MemoryTailBytes = 256 * 1024;

    // Runs the start-up steps in order until one fails.
    private HostFailure? Start() =>
        Step(HostStep.Logging, StartLogging) ?? Step(HostStep.Platform, StartPlatform) ?? Step(HostStep.UserData, MountFiles)
            ?? Step(HostStep.World, CreateWorld) ?? Step(HostStep.Modules, StartModules)
            ?? Step(HostStep.GameInitialize, InitializeGame);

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

    // Platform: the backend's factory, with the logger for its BRUTAL log bridge.
    private Result StartPlatform()
    {
        Result<IPlatform> created = _createPlatform(new PlatformOptions
        {
            Organization = _options.Organization,
            Application = _options.Application,
            Headless = _options.Headless,
            UserDataDirectory = _options.UserDataDirectory,
            Logger = _logger,
        });
        if (!created.TryGetValue(out IPlatform? platform))
        {
            return created.ToResult();
        }

        _platform = platform;
        _undo.Push(platform.Dispose);
        return Result.Success;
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
        return Result.Success;
    }

    private void DegradeUserData(EngineError error)
    {
        Degrade(new HostFailure(HostStep.UserData, error));
        _log.Warning($"There is no user data directory, so the run continues without user://: {error}");
    }

    // World: the run's world, on the engine allocator and the platform's clock, and the context over the services. With
    // the leak check on (by default in development builds), the engine allocator is wrapped in a tracking allocator, which
    // is checked right after the world is disposed: the check's undo is pushed first, so it runs after the world's.
    private Result CreateWorld()
    {
        TimeProvider clock = _platform!.Clock;
        INativeAllocator allocator = _options.Allocator ?? new HeapAllocator();
        if (_options.LeakCheck ?? RuntimeFeatures.IsDevelopmentBuild)
        {
            _leakTracker = new TrackingAllocator(allocator, "engine");
            allocator = _leakTracker;
            _undo.Push(CheckLeaks);
        }

        _world = new EcsWorld(_options.World with { Allocator = allocator, Clock = clock });
        _undo.Push(_world.Dispose);
        _frameClock = new FixedStepClock(_options.Loop, clock.TimestampFrequency, clock.GetTimestamp());
        _context = new EngineContext(_options, _logger!, _platform, null, null, default, _world, _files, _frameClock, _logTail!);
        foreach (HostFailure degradation in _degradations)
        {
            _context.AddDegradation(degradation);
        }

        return Result.Success;
    }

    // LeakCheck: memory still allocated through the engine allocator once the world is disposed is a leak, logged at
    // Error; the run then ends with exit code 4 unless it already failed.
    private void CheckLeaks()
    {
        try
        {
            _leakTracker!.ThrowIfLeaks();
        }
        catch (NativeMemoryLeakException leak)
        {
            _leaked = true;
            _log.Error($"The leak check found native memory still allocated after the world was disposed: {leak.Message}");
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
