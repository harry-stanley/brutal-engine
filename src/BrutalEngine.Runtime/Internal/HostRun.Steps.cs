using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.Runtime.Crash;
using BrutalEngine.Runtime.Internal.CommandLine;
using BrutalEngine.Runtime.Internal.Config;
using BrutalEngine.Runtime.Internal.Logging;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

// The start-up steps of docs/design/runtime.md section 2; each pushes its undo. Configure (validation and the command
// line) ran in GameHost; the graphics steps (HostRun.Graphics.cs) are skipped under HeadlessMode.NoSurface.
internal sealed partial class HostRun
{
    // Whether the run's adapter selection, and its validation (on), came from the player's config file: those degrade the
    // GraphicsDevice step when they can't be had, instead of failing it.
    private bool _fileAdapter;
    private bool _fileValidation;

    // The debug overlay's module, once the Modules step installed it.
    private DebugOverlayModule? _overlay;

    /// <summary>
    /// Whether this run counts as a development build for the debug overlay: <see cref="RuntimeFeatures.IsDevelopmentBuild"/>
    /// unless a test sets it. The overlay's branch also reads the switch itself, so the trimmer can still remove it.
    /// </summary>
    internal bool DevelopmentBuild { get; init; } = RuntimeFeatures.IsDevelopmentBuild;

    /// <summary>Creates the debug overlay at its module's start; <see langword="null"/> (the default) for the real one.</summary>
    internal Func<OverlayOptions, Result<DebugOverlayModule.OverlayDriver>>? CreateOverlay { get; init; }

    // Whether the run installs the debug overlay: a development build, with the option on, and a surface (so a window and a
    // graphics device). The graphics device then also measures pass times for it.
    private bool OverlayRequested => DevelopmentBuild && _options.DebugOverlay && _options.Headless != HeadlessMode.NoSurface;

    // Runs the start-up steps in order until one fails. GraphicsBackend is skipped when HostBackends.Graphics gives the
    // backend; the three graphics steps and Splash are skipped without a surface. With a splash, GameInitialize runs in
    // the frame loop once the splash completes (HostRun.Loop.cs).
    private HostFailure? Start()
    {
        bool graphics = _options.Headless != HeadlessMode.NoSurface;
        _backend = _options.Backends.Graphics;
        return Step(HostStep.Logging, StartLogging)
            ?? (graphics && _backend is null ? Step(HostStep.GraphicsBackend, CreateBackend) : null)
            ?? Step(HostStep.Platform, StartPlatform) ?? Step(HostStep.UserData, MountFiles)
            ?? (graphics ? Step(HostStep.Window, CreateMainWindow) ?? Step(HostStep.GraphicsDevice, CreateDevice) : null)
            ?? Step(HostStep.World, CreateWorld) ?? Step(HostStep.Modules, StartModules)
            ?? (graphics ? Step(HostStep.Splash, StartSplash) : null)
            ?? (_splash is null ? Step(HostStep.GameInitialize, InitializeGame) : null);
    }

    // Runs one step, as the step a crash names; on success the step has pushed its undo. A failure is named after the
    // step; Run reports it.
    private HostFailure? Step(HostStep step, Func<Result> run)
    {
        _step = step;
        return run().TryGetError(out EngineError error) ? new HostFailure(step, error) : null;
    }

    // Logging: the logger and its sinks from LoggingOptions, at the command line's minimum level, else the options'. The
    // log file drops entries until UserData attaches it (section 7). Then the other-thread crash handler, which Run removes
    // whatever ends the run.
    private Result StartLogging()
    {
        _logging = new HostLogging(_options.Logging, _logLevel);
        _logTail = _logging.Tail;
        _logger = _logging.Logger;
        _log = _logger.CreateCategory(LogCategoryName);
        _undo.Push((HostStep.Teardown, StopLogging));
        _otherThreads = new OtherThreadCrashHandler(ReportOtherThreadCrash, AddUnhandledExceptionHandler, RemoveUnhandledExceptionHandler);
        _otherThreads.Register();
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
    // reported now, once (the run continues without it). Its path, the file sink's default name in the logs folder, is
    // kept for crash reports.
    private void AttachLogFile(string directory)
    {
        _logging!.AttachFile(directory);
        _logFilePath = _logging.File is null ? null : Path.Join(directory, "logs", "engine.log");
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
        _undo.Push((HostStep.Teardown, DisposePlatform));
        return Result.Success;
    }

    // Teardown: the platform, unless a GPU timeout abandoned it (the window it would dispose may have a live device).
    // From here on a crash has no live platform for its box, and doesn't read the platform's clock.
    private void DisposePlatform()
    {
        if (!_abandonGpu)
        {
            _platformDisposing = true;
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

        var file = EngineConfigFile.Read(read.Value);
        EngineOptions withFile = file.ApplyTo(_options);
        _options = WithCommandLine(withFile);
        if (file.LogLevel is { } level && _logLevel is null)
        {
            _logger!.SetMinimumLevel(level);
        }

        // After the file's level, so a player who asked for more logging also sees what the file got wrong.
        foreach (string warning in file.Warnings)
        {
            _log.Warning($"{warning}");
        }

        // A file value stays the run's unless the command line sets it: applied over two different adapters the command
        // line gives one result only when it sets the adapter, and it can only turn validation on.
        _fileAdapter = file.Adapter is not null
            && CommandLineAdapter(withFile, AdapterSelection.Auto) != CommandLineAdapter(withFile, AdapterSelection.ByIndex(0));
        _fileValidation = file.Validation == true
            && WithCommandLine(withFile with { Graphics = withFile.Graphics with { Validation = false } }).Graphics.Validation == false;
    }

    private static AdapterSelection CommandLineAdapter(EngineOptions options, AdapterSelection probe) =>
        WithCommandLine(options with { Graphics = options.Graphics with { Adapter = probe } }).Graphics.Adapter;

    // GraphicsDevice: the device, with the two file settings that can still fail here degrading the step instead of
    // failing it. A file adapter that matches no suitable adapter (asked before Create) becomes Auto; file validation
    // whose Create fails with Unavailable is retried once without it. Each logs a Warning and is a degradation. The same
    // values from code or the command line fail the step, and so does a failed enumeration for the adapter check.
    private Result<GraphicsDevice> CreateGraphicsDevice(GraphicsDeviceOptions options)
    {
        if (_fileAdapter)
        {
            // Asked without validation: an adapter's suitability doesn't depend on it, and a backend that enumerates with
            // it (the Vulkan backend creates an instance) fails without the layer, which the retry below handles.
            Result<IReadOnlyList<GraphicsAdapterInfo>> adapters = GraphicsDevice.EnumerateAdapters(_backend!, options with { Validation = false });
            if (!adapters.TryGetValue(out IReadOnlyList<GraphicsAdapterInfo>? list))
            {
                return adapters.Error;
            }

            if (!HasSuitableMatch(list, options.Adapter))
            {
                EngineError unmatched = new(ErrorKind.Unsupported, $"The adapter '{options.Adapter}' from '{EngineConfigFile.Path}' matches no suitable adapter.");
                _log.Warning($"{unmatched.Message} The run uses the automatic choice instead.");
                Degrade(new HostFailure(HostStep.GraphicsDevice, unmatched));
                options = options with { Adapter = AdapterSelection.Auto };
            }
        }

        Result<GraphicsDevice> created = GraphicsDevice.Create(_backend!, options);
        if (!_fileValidation || !created.TryGetError(out EngineError error) || error.Kind != ErrorKind.Unavailable)
        {
            return created;
        }

        _log.Warning($"Graphics validation from '{EngineConfigFile.Path}' is unavailable, so the device is created without it: {error}");
        Degrade(new HostFailure(HostStep.GraphicsDevice, error));
        return GraphicsDevice.Create(_backend!, options with { Validation = false });
    }

    // Whether a suitable adapter matches the selection by GraphicsDevice.Create's rule: the index, a name containing the
    // text (ordinal, ignoring case), or the type; Auto matches any. The selection's parts are internal to Graphics, so the
    // index and the type compare by equality with a selection built from the adapter, and the name text comes from the
    // documented text form. An adapter whose index is negative or whose type is undefined (GraphicsAdapterInfo allows
    // both, and the factories refuse them) matches no index or type selection, as in Create.
    private static bool HasSuitableMatch(IReadOnlyList<GraphicsAdapterInfo> adapters, AdapterSelection selection)
    {
        const string NamePrefix = "name:";
        string text = selection.ToString();
        foreach (GraphicsAdapterInfo adapter in adapters)
        {
            if (adapter.RejectionReasons.Count == 0
                && (selection == AdapterSelection.Auto
                    || (adapter.Index >= 0 && selection == AdapterSelection.ByIndex(adapter.Index))
                    || (adapter.Type is >= AdapterType.Other and <= AdapterType.Cpu && selection == AdapterSelection.ByType(adapter.Type))
                    || (text.StartsWith(NamePrefix, StringComparison.Ordinal)
                        && adapter.Name.Contains(text.AsSpan(NamePrefix.Length), StringComparison.OrdinalIgnoreCase))))
            {
                return true;
            }
        }

        return false;
    }

    // The command line applied again, over options the file changed, so it wins for what it sets. It parsed at Configure,
    // and parsing reads only the command line, so it parses again; the fallback is never taken.
    private static EngineOptions WithCommandLine(EngineOptions options) =>
        EngineCommandLine.TryParse(options, out EngineCommandLine? commandLine, out _) ? commandLine.Options : options;

    private void DegradeUserData(EngineError error)
    {
        Degrade(new HostFailure(HostStep.UserData, error));
        _log.Warning($"There is no user data directory, so the run continues without user://: {error}");
        AttachLogFile(CrashBoundary.FallbackDirectory(_options));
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
        _undo.Push((HostStep.Teardown, DisposeWorld));
        _frameClock = new FixedStepClock(_options.Loop, clock.TimestampFrequency, clock.GetTimestamp());
        _context = new EngineContext(_options, _logger!, _platform, _window, _graphics, _swapchain, _world, _files, _frameClock, _logTail!);
        foreach (HostFailure degradation in _degradations)
        {
            _context.AddDegradation(degradation);
        }

        return Result.Success;
    }

    // Teardown: the splash's GPU objects if the run ended during the splash (unless a GPU timeout abandoned them with the
    // device), then the world.
    private void DisposeWorld()
    {
        if (!_abandonGpu)
        {
            _splash?.Dispose();
        }

        _world!.Dispose();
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
                _undo.Push((HostStep.LeakCheck, CheckLeaks));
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

    // Modules: the host adds the debug overlay's module first when the run requests it, the game adds its modules, then
    // they start in dependency order. A fatal module's failure has already stopped the modules that started; degraded
    // modules are recorded.
    private Result StartModules()
    {
        EngineContext context = _context!;
        context.Modules.OpenConfiguration();

        // The trimmer and NativeAOT fold RuntimeFeatures.IsDevelopmentBuild to false in release builds, so this branch,
        // and with it every overlay type, is removed from them (docs/design/runtime.md section 9).
        if (RuntimeFeatures.IsDevelopmentBuild && OverlayRequested)
        {
            _overlay = new DebugOverlayModule(CreateOverlay);
            context.Modules.Add(_overlay);
        }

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
            _undo.Push((HostStep.ModulesStop, () => context.Modules.Stop(context)));
        }

        return started;
    }

    // Splash: with the splash turned off, a warning naming the licence and no splash; otherwise the renderers of the BRUTAL
    // logo and the game logos for the main swapchain's format, timed on the platform's clock, or by presented frames
    // under Offscreen. A failure is fatal: a licence duty is never skipped silently. The world's undo disposes them.
    private Result StartSplash()
    {
        SplashOptions options = _options.Splash;
        if (!options.Enabled)
        {
            _log.Warning($"The splash is turned off (EngineOptions.Splash.Enabled is false). BRUTAL LICENSE 2.2 requires the BRUTAL logo before gameplay, so this is the game developer's decision and responsibility.");
            return Result.Success;
        }

        long? ticksPerSecond = _options.Headless == HeadlessMode.Offscreen ? null : _platform!.Clock.TimestampFrequency;
        TextureFormat format = _graphics!.GetSwapchainInfo(_swapchain).Format;
        Result<SplashSequence> created = SplashSequence.Create(_graphics, format, options, ticksPerSecond, SplashRenderer.Create);
        if (!created.TryGetValue(out SplashSequence? splash))
        {
            return created.ToResult();
        }

        _splash = splash;
        return Result.Success;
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
        _undo.Push((HostStep.GameShutdown, () => _game.Shutdown(context)));
        return Result.Success;
    }
}
