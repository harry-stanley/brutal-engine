using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.Runtime.Crash;
using BrutalEngine.Runtime.Internal.Logging;
using BrutalEngine.Runtime.Splash;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Internal;

/// <summary>
/// One run of the host: the start-up steps, the frame loop and the shutdown that undoes the completed steps in reverse
/// (docs/design/runtime.md sections 2 and 4). <see cref="GameHost"/> checks for misuse before it creates one.
/// </summary>
/// <remarks>
/// Holds all of the run's state, so runs share nothing. Used once, on the main thread (the thread that calls
/// <see cref="Run"/>); not thread-safe. Start-up and shutdown allocate.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Run disposes them as it undoes the completed steps. After an exception it disposes only the log sinks: the world, the GPU objects, the window and the platform are abandoned on purpose (docs/design/runtime.md section 6).")]
internal sealed partial class HostRun
{
    // The host's log category (docs/design/runtime.md section 7).
    private const string LogCategoryName = "Runtime";

    private readonly IGame _game;

    // The run's options: from code with the command line applied, then, once the UserData step read the player's config
    // file, with the file's settings applied between the two (code < file < command line).
    private EngineOptions _options;
    private readonly Func<PlatformOptions, string?, Result<IPlatform>> _createPlatform;
    private readonly Func<VulkanBackendOptions, Result<(IGraphicsBackend Backend, string? LoaderPath)>> _createVulkanBackend;
    private readonly FatalErrorReporter _fatalErrors;

    // The logger's minimum level from the command line's --log-level; null for LoggingOptions.MinimumLevel.
    private readonly LogLevel? _logLevel;

    // How to undo each step that completed, newest on top: shutdown undoes exactly these, in reverse, so a step that
    // never ran is never undone.
    private readonly Stack<Action> _undo = new();

    // The failures the run continues without, in order; copied into the context once it exists.
    private readonly List<HostFailure> _degradations = [];
    private readonly VirtualFileSystem _files = new();

    // What a crash report needs besides the failure: the run's id, the system facts (each source's added by the step that
    // creates it) and the last frame deltas.
    private readonly string _runId = Guid.NewGuid().ToString("N");
    private readonly FrameTimingRing _frameTimes = new();
    private StartupFacts _facts = StartupFacts.CaptureProcess();

    // Set by the steps, in step order; each is non-null once its step completed.
    private HostLogging? _logging;
    private MemoryLogSink? _logTail;
    private Logger? _logger;
    private LogCategory _log;
    private IGraphicsBackend? _backend;
    private string? _loaderPath;
    private IPlatform? _platform;
    private IWindow? _window;
    private GraphicsDevice? _graphics;
    private SwapchainHandle _swapchain;
    private INativeAllocator? _engineAllocator;
    private EcsWorld? _world;
    private FixedStepClock? _frameClock;
    private EngineContext? _context;
    private DeviceLossHandler? _deviceLoss;

    // The splash, once the Splash step created it: null without a surface or with the splash turned off. Its renderers
    // are disposed when the run switches to Running; its statistics give the exit line.
    private SplashSequence? _splash;

    // The user data directory, once the UserData step had it; and the crash report the run wrote, if any.
    private string? _userDataDirectory;
    private string? _crashReportPath;

    // Set when a loss to a GPU timeout ends the run: teardown then abandons the GPU objects, the window and the platform.
    private bool _abandonGpu;

    // The tracking wrapper around the engine allocator when the leak check is on, null when it is off, and the world's own
    // wrapper around that one; whether a leak check (a tracker's or the device's) found leaks; and whether the device's
    // validation reported messages.
    private TrackingAllocator? _leakTracker;
    private TrackingAllocator? _worldLeakTracker;
    private bool _leaked;
    private bool _validationMessages;
    private long _framesRun;

    // The steady-state allocation measurement, once the frame loop started.
    private SteadyFrameMeter? _meter;

    /// <summary>
    /// Prepares a run whose platform factory takes no Vulkan loader path (a custom platform), with the real Vulkan backend
    /// as the default graphics backend; nothing starts until <see cref="Run"/>.
    /// </summary>
    /// <param name="game">The game.</param>
    /// <param name="options">The run's options, already validated.</param>
    /// <param name="createPlatform">Creates the platform at the <see cref="HostStep.Platform"/> step.</param>
    /// <param name="fatalErrors">
    /// Reports a fatal failure; <see langword="null"/> for one that reads the real environment and shows real boxes.
    /// </param>
    /// <param name="logLevel">
    /// The minimum level of the host's logger, from the command line's <c>--log-level</c>; <see langword="null"/> for
    /// <see cref="LoggingOptions.MinimumLevel"/>.
    /// </param>
    public HostRun(
        IGame game,
        EngineOptions options,
        Func<PlatformOptions, Result<IPlatform>> createPlatform,
        FatalErrorReporter? fatalErrors = null,
        LogLevel? logLevel = null)
        : this(game, options, (platformOptions, _) => createPlatform(platformOptions), CreateVulkanBackend, fatalErrors, logLevel)
    {
    }

    /// <summary>Prepares a run; nothing starts until <see cref="Run"/>.</summary>
    /// <param name="game">The game.</param>
    /// <param name="options">The run's options, already validated.</param>
    /// <param name="createPlatform">
    /// Creates the platform at the <see cref="HostStep.Platform"/> step, with the graphics backend's Vulkan loader path
    /// (<see langword="null"/> for the system loader, a backend from <see cref="HostBackends.Graphics"/>, or no graphics).
    /// </param>
    /// <param name="createVulkanBackend">
    /// Creates the default graphics backend at the <see cref="HostStep.GraphicsBackend"/> step, with its loader path; not
    /// called when <see cref="HostBackends.Graphics"/> is set or the run has no surface.
    /// </param>
    /// <param name="fatalErrors">
    /// Reports a fatal failure; <see langword="null"/> for one that reads the real environment and shows real boxes.
    /// </param>
    /// <param name="logLevel">
    /// The minimum level of the host's logger, from the command line's <c>--log-level</c>; <see langword="null"/> for
    /// <see cref="LoggingOptions.MinimumLevel"/>.
    /// </param>
    public HostRun(
        IGame game,
        EngineOptions options,
        Func<PlatformOptions, string?, Result<IPlatform>> createPlatform,
        Func<VulkanBackendOptions, Result<(IGraphicsBackend Backend, string? LoaderPath)>> createVulkanBackend,
        FatalErrorReporter? fatalErrors = null,
        LogLevel? logLevel = null)
    {
        _game = game;
        _options = options;
        _createPlatform = createPlatform;
        _createVulkanBackend = createVulkanBackend;
        _fatalErrors = fatalErrors ?? new FatalErrorReporter(options);
        _logLevel = logLevel;
    }

    /// <summary>
    /// The run's memory log sink, the tail of recent entries: <see langword="null"/> until the
    /// <see cref="HostStep.Logging"/> step completed. Shutdown never disposes it, so it stays readable after
    /// <see cref="Run"/> returns, also when start-up failed before the run's <see cref="EngineContext"/> existed.
    /// </summary>
    internal MemoryLogSink? LogTail => _logTail;

    /// <summary>The run's logger and the sinks it created: <see langword="null"/> until the Logging step completed.</summary>
    internal HostLogging? Logging => _logging;

    /// <summary>
    /// The tracking wrapper around the engine allocator that the leak check uses: <see langword="null"/> when the leak
    /// check is off, or until the first of the <see cref="HostStep.GraphicsDevice"/> and <see cref="HostStep.World"/> steps
    /// created it. It stays set after <see cref="Run"/> returns.
    /// </summary>
    internal TrackingAllocator? LeakTracker => _leakTracker;

    /// <summary>Starts the engine, runs the frame loop if start-up succeeded, and undoes every completed step in reverse.</summary>
    /// <returns>
    /// <see cref="HostExitCode.Success"/>; <see cref="HostExitCode.StartupFailed"/> with the failed step;
    /// <see cref="HostExitCode.RuntimeFailure"/> with a <see cref="HostStep.Running"/> failure from the frame loop;
    /// <see cref="HostExitCode.ValidationMessages"/> with no failure when an otherwise successful run's graphics validation
    /// reported messages; or <see cref="HostExitCode.RuntimeFailure"/> with no failure when an otherwise successful run's
    /// leak check found leaks, which wins over validation messages; with the frames run and the degradations.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A fatal failure is reported (one <see cref="Core.Logging.LogLevel.Critical"/> line and the message box of
    /// <see cref="FatalErrorReporter"/>) before the completed steps are undone, so a platform that started is still live
    /// for the box.
    /// </para>
    /// <para>
    /// An exception from any step, the game, a module or a system propagates unchanged after the log sinks are flushed and
    /// disposed; nothing else is undone (docs/design/runtime.md section 6).
    /// </para>
    /// </remarks>
    public HostRunResult Run()
    {
        try
        {
            // A fatal failure from start-up, or from the frame loop (reported in the Running phase).
            HostFailure? failure = Start() ?? RunFrames();
            HostExitCode exitCode = HostExitCode.Success;
            if (failure is { } fatal)
            {
                exitCode = _fatalErrors.Report(fatal, _context?.Phase ?? HostPhase.Starting, _platform, _log);
            }

            // The measurement's line once the frame loop started, on every path from there to the teardown (a normal end, a
            // fatal failure, an abandoned GPU), while the logger is still live.
            long steadyBytes = _meter?.AllocatedBytes ?? 0;
            long steadyFrames = _meter?.Frames ?? 0;
            if (_splash is not null)
            {
                _log.Information($"{_splash.Statistics.Format(_platform!.Clock.TimestampFrequency)}");
            }

            if (_meter is not null)
            {
                _log.Information($"{steadyBytes} managed bytes allocated over {steadyFrames} steady-state frames.");
            }

            TearDown();

            // Validation messages, then leaks, fail a run that otherwise succeeded, so a leak wins over validation messages;
            // a run that already failed keeps its code and failure.
            if (_validationMessages && exitCode == HostExitCode.Success)
            {
                exitCode = HostExitCode.ValidationMessages;
            }

            if (_leaked && exitCode is HostExitCode.Success or HostExitCode.ValidationMessages)
            {
                exitCode = HostExitCode.RuntimeFailure;
            }

            return new HostRunResult
            {
                ExitCode = exitCode,
                Failure = failure,
                CrashReportPath = _crashReportPath,
                FramesRun = _framesRun,
                SteadyStateAllocatedBytes = steadyBytes,
                SteadyStateFrames = steadyFrames,
                Degradations = _degradations.ToArray(),
            };
        }
        catch
        {
            StopLogging();
            throw;
        }
    }

    // Undoes the completed steps, newest first; logging is always the oldest, so the logger goes last. After a GPU
    // timeout the undo entries of the swapchain, the device, the window and the platform do nothing (they skip
    // themselves), said once here.
    private void TearDown()
    {
        _context?.SetPhase(HostPhase.ShuttingDown);
        if (_abandonGpu)
        {
            _log.Error($"The GPU stopped responding, so the swapchain, the graphics device, the window and the platform are abandoned, not disposed: waiting on the device could block forever. Process exit reclaims them.");
        }

        while (_undo.TryPop(out Action? undo))
        {
            undo();
        }
    }

    // Writes the crash report of a failure that ends the frame loop (docs/design/runtime.md section 6) into the user data
    // directory's crashes folder with System.IO, and keeps its path for the result. Without a user data directory, or when
    // the write fails, there is no report: the reason is logged at Error. Reads only what the run holds; allocates.
    private void WriteCrashReport(HostFailure failure, long frameNumber)
    {
        DateTimeOffset time = _platform!.Clock.GetUtcNow();
        string text = CrashReportWriter.Write(new CrashReportInput
        {
            Options = _options,
            Time = time,
            RunId = _runId,
            Step = failure.Step,
            Phase = _context!.Phase,
            FrameNumber = frameNumber,
            Error = failure,
            Facts = _facts,
            FrameTimes = _frameTimes,
            Clock = _frameClock,
            LogTail = _logTail,
        });
        if (_userDataDirectory is null)
        {
            _log.Error($"The crash report couldn't be written: the run has no user data directory.");
            return;
        }

        string directory = Path.Join(_userDataDirectory, "crashes");
        string path = Path.Join(directory, $"crash-{time.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{_runId}.txt");
        try
        {
            _ = Directory.CreateDirectory(directory);
            File.WriteAllText(path, text);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Error($"The crash report couldn't be written to '{path}': {exception.Message}");
            return;
        }

        _crashReportPath = path;
        _log.Information($"Crash report written to '{path}'.");
    }

    // Records a failure the run continues without, in the context too once it exists.
    private void Degrade(HostFailure failure)
    {
        _degradations.Add(failure);
        _context?.AddDegradation(failure);
    }
}
