using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.Runtime.Internal.CommandLine;
using BrutalEngine.Runtime.Internal.Config;
using BrutalEngine.Runtime.Internal.Logging;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The start-up steps of docs/design/runtime.md section 2; each pushes its undo. Configure (validation and the command
// line) ran in GameHost; the graphics steps (HostRun.Graphics.cs) are skipped under HeadlessMode.NoSurface.
internal sealed partial class HostRun
{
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

    // Logging: the logger and its sinks from LoggingOptions, at the command line's minimum level, else the options'. The
    // log file drops entries until UserData attaches it (section 7).
    private Result StartLogging()
    {
        _logging = new HostLogging(_options.Logging, _logLevel);
        _logTail = _logging.Tail;
        _logger = _logging.Logger;
        _log = _logger.CreateCategory(LogCategoryName);
        _undo.Push(StopLogging);
        return Result.Success;
    }

    // Reports a faulted log file once more, as the run's last line, then flushes and disposes the logger and the sinks the
    // host created; does nothing before Logging, and nothing more the second time (a disposed logger drops the line).
    private void StopLogging()
    {
        if (_logging?.FileFault is { } fault)
        {
            _log.Error($"The log file stopped at a fault, so it is missing the run's lines from then on: {fault}");
        }

        _logging?.Dispose();
    }

    // Attaches the log file under the directory, which replays the boot lines into it; a file that can't be written is
    // reported now, once (the run continues without it).
    private void AttachLogFile(string directory)
    {
        _logging!.AttachFile(directory);
        if (_logging.FileFault is { } fault)
        {
            _log.Warning($"The log file can't be written, so the run continues without it: {fault}");
        }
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
    // missing (an override from the options may not exist yet), whose logs folder gets the log file. A user data
    // directory that can't be had degrades the run, and the log file goes to <temp>/<Organization>/<Application>/logs.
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
        AttachLogFile(userData.Value);
        ApplyConfigFile();
        return Result.Success;
    }

    // The player's user://engine.json, when it exists, applied between the code's options and the command line, so the
    // later steps and the context see the result; its log.level replaces the logger's minimum unless --log-level set it.
    // Nothing in the file stops the run: what can't be used is a warning and ignored (EngineConfigFile).
    private void ApplyConfigFile()
    {
        var path = VfsPath.Parse(EngineConfigFile.Path);
        Result<VfsEntryKind> kind = _files.GetEntryKind(path);
        if (kind.IsSuccess && kind.Value == VfsEntryKind.None)
        {
            return;
        }

        Result<byte[]> read = _files.ReadAllBytes(path);
        if (read.TryGetError(out EngineError error))
        {
            _log.Warning($"The config file '{EngineConfigFile.Path}' can't be read, so it is ignored: {error}");
            return;
        }

        var file = EngineConfigFile.Read(read.Value, _log);
        _options = WithCommandLine(file.ApplyTo(_options));
        if (file.LogLevel is { } level && _logLevel is null)
        {
            _logger!.SetMinimumLevel(level);
        }
    }

    // The command line applied again, over options the file changed, so it wins for what it sets. It parsed at Configure,
    // and parsing reads only the command line, so it parses again; the fallback is never taken.
    private static EngineOptions WithCommandLine(EngineOptions options) =>
        EngineCommandLine.TryParse(options, out EngineCommandLine? commandLine, out _) ? commandLine.Options : options;

    private void DegradeUserData(EngineError error)
    {
        Degrade(new HostFailure(HostStep.UserData, error));
        _log.Warning($"There is no user data directory, so the run continues without user://: {error}");
        AttachLogFile(Path.Join(Path.GetTempPath(), _options.Organization, _options.Application));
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
