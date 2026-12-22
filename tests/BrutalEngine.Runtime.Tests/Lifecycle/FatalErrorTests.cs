using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.Runtime.Tests.Modules;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

/// <summary>
/// The fatal-error path (docs/design/runtime.md section 2): one Critical line, the exit code by phase, and the "Which
/// message box" rule, with the environment and SDL's fatal-error box replaced so no test opens a real dialog.
/// </summary>
public sealed class FatalErrorTests
{
    private const string Title = "Rocket failed to start";
    private const string Message = "No device was found.";

    private static readonly HostFailure _failure = new(HostStep.Modules, new EngineError(ErrorKind.Unavailable, Message, 9));

    [Theory]
    // live: "desktop" (a live platform that isn't headless), "headless" (a live headless platform) or "none" (it never
    // started). defaultPlatform: HostBackends.CreatePlatform is null. showFatalError: HostBackends.ShowFatalError is set.
    [InlineData("live custom platform", "desktop", false, true, HeadlessMode.None, null, "platform")]
    [InlineData("live default platform", "desktop", true, false, HeadlessMode.None, null, "platform")]
    [InlineData("never started, ShowFatalError", "none", false, true, HeadlessMode.None, null, "ShowFatalError")]
    [InlineData("never started, ShowFatalError before SDL's", "none", true, true, HeadlessMode.None, null, "ShowFatalError")]
    [InlineData("never started, default platform", "none", true, false, HeadlessMode.None, null, "sdl")]
    [InlineData("never started, custom platform", "none", false, false, HeadlessMode.None, null, "none")]
    [InlineData("headless options, never started", "none", true, true, HeadlessMode.Offscreen, null, "none")]
    [InlineData("headless options, default platform", "none", true, false, HeadlessMode.NoSurface, null, "none")]
    [InlineData("live headless platform", "headless", false, true, HeadlessMode.None, null, "none")]
    [InlineData("live desktop platform, headless options", "desktop", false, true, HeadlessMode.Offscreen, null, "platform")]
    [InlineData("CI set, live platform", "desktop", false, true, HeadlessMode.None, "true", "none")]
    [InlineData("CI set, ShowFatalError", "none", false, true, HeadlessMode.None, "1", "none")]
    [InlineData("CI set, default platform", "none", true, false, HeadlessMode.None, "true", "none")]
    [InlineData("CI empty", "desktop", false, true, HeadlessMode.None, "", "platform")]
    public void MessageBoxRule(string row, string live, bool defaultPlatform, bool showFatalError, HeadlessMode headless, string? ci, string expected)
    {
        using Scenario scenario = new(live, defaultPlatform, showFatalError, headless, ci);

        HostExitCode code = scenario.Report(HostPhase.Starting);

        List<string> calls = [.. scenario.Calls, .. scenario.PlatformBoxes()];
        List<string> wanted = expected == "none" ? [] : [$"{expected} {Title}|{Message}"];
        Assert.True(wanted.SequenceEqual(calls), $"{row}: expected [{string.Join(", ", wanted)}], got [{string.Join(", ", calls)}]");
        Assert.Equal(HostExitCode.StartupFailed, code);
        Assert.Single(scenario.Entries(LogLevel.Critical));
        Assert.Empty(scenario.Entries(LogLevel.Warning));
    }

    [Theory]
    [InlineData(HostPhase.Starting, HostExitCode.StartupFailed, "Start-up failed at the Modules step", "Rocket failed to start")]
    [InlineData(HostPhase.Splash, HostExitCode.StartupFailed, "Start-up failed at the Modules step", "Rocket failed to start")]
    [InlineData(HostPhase.Running, HostExitCode.RuntimeFailure, "The run failed at the Modules step", "Rocket stopped")]
    [InlineData(HostPhase.ShuttingDown, HostExitCode.RuntimeFailure, "The run failed at the Modules step", "Rocket stopped")]
    public void Fatal_LogsCritical_ExitCode(HostPhase phase, HostExitCode expected, string line, string title)
    {
        using Scenario scenario = new("desktop", defaultPlatform: false, showFatalError: false, HeadlessMode.None, ci: null);

        HostExitCode code = scenario.Report(phase);

        Assert.Equal(expected, code);
        (LogLevel _, string category, string message) = Assert.Single(scenario.Sink.Entries);
        Assert.Equal("Runtime", category);
        Assert.StartsWith(line + ": ", message, StringComparison.Ordinal);
        Assert.Contains(Message, message, StringComparison.Ordinal);
        Assert.Single(scenario.Entries(LogLevel.Critical));
        Assert.Equal([$"platform {title}|{Message}"], scenario.PlatformBoxes());
    }

    [Theory]
    [InlineData("platform", HostPhase.Starting)]
    [InlineData("platform", HostPhase.Running)]
    [InlineData("ShowFatalError", HostPhase.Starting)]
    [InlineData("sdl", HostPhase.Running)]
    public void Fatal_LogsCriticalBeforeTheBox(string box, HostPhase phase)
    {
        // Each kind of box records how many Critical lines the sink held when it was called: the boxes are modal, so the
        // line must be written first, or it would stay out of the log until the box is dismissed.
        RecordingLogSink sink = new();
        using Logger logger = new(new LoggerOptions { MinimumLevel = LogLevel.Trace, Sinks = [sink] });
        List<int> criticalAtBox = [];
        void Record() => criticalAtBox.Add(sink.Entries.Count(entry => entry.Level == LogLevel.Critical));
        bool RecordBox(string title, string message)
        {
            Record();
            return true;
        }

        using FakePlatform fake = new(new FakePlatformOptions { Headless = HeadlessMode.None });
        EngineOptions options = Options() with
        {
            Backends = new HostBackends
            {
                CreatePlatform = box == "sdl" ? null : _ => throw new InvalidOperationException("Not called by the reporter."),
                ShowFatalError = box == "ShowFatalError" ? RecordBox : null,
            },
        };
        FatalErrorReporter reporter = new(options, _ => null, RecordBox);
        IPlatform? live = box == "platform" ? new BoxProbePlatform(fake, Record) : null;

        _ = reporter.Report(_failure, phase, live, logger.CreateCategory("Runtime"));

        Assert.Equal([1], criticalAtBox);
    }

    [Fact]
    public void ShowFatalError_False_IsLoggedAndIgnored()
    {
        using Scenario scenario = new("none", defaultPlatform: false, showFatalError: true, HeadlessMode.None, ci: null) { ShowFatalErrorResult = false };

        Assert.Equal(HostExitCode.StartupFailed, scenario.Report(HostPhase.Starting));

        Assert.Equal([$"ShowFatalError {Title}|{Message}"], scenario.Calls);
        Assert.Contains("no message box", Assert.Single(scenario.Entries(LogLevel.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public void ShowFatalError_Throws_CountsAsFalse()
    {
        using Scenario scenario = new("none", defaultPlatform: true, showFatalError: true, HeadlessMode.None, ci: null)
        {
            ShowFatalErrorThrows = new InvalidOperationException("The recorder broke."),
        };

        Assert.Equal(HostExitCode.StartupFailed, scenario.Report(HostPhase.Starting));

        // The throw counts as false: logged, and SDL's box isn't tried instead.
        Assert.Equal([$"ShowFatalError {Title}|{Message}"], scenario.Calls);
        string warning = Assert.Single(scenario.Entries(LogLevel.Warning));
        Assert.Contains("no message box", warning, StringComparison.Ordinal);
        Assert.Contains("The recorder broke.", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void SdlFatalError_False_IsLoggedAndIgnored()
    {
        using Scenario scenario = new("none", defaultPlatform: true, showFatalError: false, HeadlessMode.None, ci: null) { SdlResult = false };

        Assert.Equal(HostExitCode.StartupFailed, scenario.Report(HostPhase.Starting));

        Assert.Equal([$"sdl {Title}|{Message}"], scenario.Calls);
        Assert.Contains("no message box", Assert.Single(scenario.Entries(LogLevel.Warning)), StringComparison.Ordinal);
    }

    [Fact]
    public void PlatformBox_Fails_IsLoggedAndIgnored()
    {
        using Scenario scenario = new("desktop", defaultPlatform: false, showFatalError: true, HeadlessMode.None, ci: null);
        scenario.Platform!.FailNextShowMessageBox(new EngineError(ErrorKind.Native, "The box broke.", 3));

        Assert.Equal(HostExitCode.StartupFailed, scenario.Report(HostPhase.Starting));

        // The platform's box was tried once and failed; ShowFatalError isn't a fallback for a live platform.
        Assert.Equal([$"platform {Title}|{Message}"], scenario.PlatformBoxes());
        Assert.Empty(scenario.Calls);
        Assert.Contains("The box broke.", Assert.Single(scenario.Entries(LogLevel.Warning)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HostStep.Platform)]
    [InlineData(HostStep.Modules)]
    [InlineData(HostStep.GameInitialize)]
    public void Run_FatalStartupFailure_LogsOneCriticalLine(HostStep failing)
    {
        EngineError error = HostHarness.Error(failing.ToString());
        using HostHarness harness = new() { PlatformFailure = failing == HostStep.Platform ? error : null };
        ProbeGame game = new(harness, new JournalModule(harness, "a", failing == HostStep.Modules ? Result.Failure(error) : null))
        {
            InitializeResult = failing == HostStep.GameInitialize ? Result.Failure(error) : Result.Success,
        };
        EngineOptions options = harness.Options();
        HostRun run = new(game, options, options.Backends.CreatePlatform!, Reporter(options, [], ci: null));

        HostRunResult result = run.Run();

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        List<(LogLevel Level, string Category, string Message)> tail = harness.LogTail(run.LogTail);
        (LogLevel _, string category, string message) = Assert.Single(tail, entry => entry.Level == LogLevel.Critical);
        Assert.Equal("Runtime", category);
        Assert.StartsWith($"Start-up failed at the {failing} step: ", message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_LivePlatform_GetsTheBoxBeforeTeardown()
    {
        FakePlatform platform = new(new FakePlatformOptions { Headless = HeadlessMode.None });
        int boxesAtStop = -1;
        EngineOptions options = Options() with
        {
            Backends = new HostBackends
            {
                CreatePlatform = _ => platform,
                Graphics = FakeBackend(),
                ShowFatalError = (_, _) => throw new InvalidOperationException("Not for a live platform."),
            },
        };
        StopProbe module = new(() => boxesAtStop = platform.MessageBoxes.Count);
        InitFailGame game = new(module, new EngineError(ErrorKind.Unsupported, "The save is broken.", 0));

        HostRunResult result = new HostRun(game, options, options.Backends.CreatePlatform!, Reporter(options, [], ci: null)).Run();

        // The module stopped during teardown, after the box and before the platform's disposal.
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(1, boxesAtStop);
        Assert.Throws<ObjectDisposedException>(() => platform.MessageBoxes);
    }

    [Fact]
    public void Run_LivePlatform_BoxHasTheRequest()
    {
        FakePlatform platform = new(new FakePlatformOptions { Headless = HeadlessMode.None });
        MessageBoxRequest? request = null;
        EngineOptions options = Options() with { Backends = new HostBackends { CreatePlatform = _ => platform, Graphics = FakeBackend() } };
        InitFailGame game = new(new StopProbe(() => request = platform.MessageBoxes.Single()), new EngineError(ErrorKind.Unsupported, "The save is broken.", 0));

        _ = new HostRun(game, options, options.Backends.CreatePlatform!, Reporter(options, [], ci: null)).Run();

        Assert.Equal(new MessageBoxRequest(MessageBoxKind.Error, "Rocket failed to start", "The save is broken."), request);
    }

    [Theory]
    [InlineData(false)] // a custom platform: HostBackends.ShowFatalError
    [InlineData(true)] // the default platform requested: ShowFatalError still comes first
    public void Run_PlatformNeverStarted_ShowFatalErrorCalled(bool defaultPlatform)
    {
        List<string> calls = [];
        Func<PlatformOptions, Result<IPlatform>> create = _ => new EngineError(ErrorKind.Native, "No video driver.", 0);
        EngineOptions options = Options() with
        {
            Backends = new HostBackends
            {
                CreatePlatform = defaultPlatform ? null : create,
                Graphics = FakeBackend(),
                ShowFatalError = (title, message) =>
                {
                    calls.Add($"ShowFatalError {title}|{message}");
                    return true;
                },
            },
        };

        HostRunResult result = new HostRun(new InitFailGame(null, default), options, create, Reporter(options, calls, ci: null)).Run();

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(["ShowFatalError Rocket failed to start|No video driver."], calls);
    }

    [Fact]
    public void Run_DefaultPlatformNeverStarted_SdlBoxCalled()
    {
        List<string> calls = [];
        EngineOptions options = Options() with { Backends = new HostBackends { Graphics = FakeBackend() } };

        HostRunResult result = new HostRun(
            new InitFailGame(null, default),
            options,
            _ => new EngineError(ErrorKind.Native, "No video driver.", 0),
            Reporter(options, calls, ci: null)).Run();

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(["sdl Rocket failed to start|No video driver."], calls);
    }

    // Options for a run that isn't headless, so the platform's box rule applies. The runs that start the host give it a
    // fake graphics backend through HostBackends.Graphics, so their graphics steps need no GPU or Vulkan loader.
    private static EngineOptions Options() => new() { Organization = "BrutalEngine", Application = "Rocket", Headless = HeadlessMode.None, FrameLimit = 1, Logging = new LoggingOptions { File = false }, Splash = new SplashOptions { Enabled = false } };

    private static FakeGraphicsBackend FakeBackend() => new(new FakeBackendScript());

    // A reporter whose environment has only CI (with the given value) and whose SDL box records into calls.
    private static FatalErrorReporter Reporter(EngineOptions options, List<string> calls, string? ci) => new(
        options,
        name => name == FatalErrorReporter.CiVariable ? ci : null,
        (title, message) =>
        {
            calls.Add($"sdl {title}|{message}");
            return true;
        });

    /// <summary>One fatal failure reported over a fake platform (or none), with recorded fatal-error functions.</summary>
    private sealed class Scenario : IDisposable
    {
        private readonly bool _showFatalError;
        private readonly Logger _logger;
        private readonly FatalErrorReporter _reporter;

        public Scenario(string live, bool defaultPlatform, bool showFatalError, HeadlessMode headless, string? ci)
        {
            _showFatalError = showFatalError;
            Platform = live == "none" ? null : new FakePlatform(new FakePlatformOptions { Headless = live == "desktop" ? HeadlessMode.None : HeadlessMode.Offscreen });
            _logger = new Logger(new LoggerOptions { MinimumLevel = LogLevel.Trace, Sinks = [Sink] });
            EngineOptions options = Options() with
            {
                Headless = headless,
                Backends = new HostBackends
                {
                    CreatePlatform = defaultPlatform ? null : _ => throw new InvalidOperationException("Not called by the reporter."),
                    ShowFatalError = showFatalError ? ShowFatalError : null,
                },
            };
            _reporter = new FatalErrorReporter(options, name => name == FatalErrorReporter.CiVariable ? ci : null, ShowSdlFatalError);
        }

        public FakePlatform? Platform { get; }

        public RecordingLogSink Sink { get; } = new();

        public List<string> Calls { get; } = [];

        public bool ShowFatalErrorResult { get; init; } = true;

        public Exception? ShowFatalErrorThrows { get; init; }

        public bool SdlResult { get; init; } = true;

        public HostExitCode Report(HostPhase phase) => _reporter.Report(_failure, phase, Platform, _logger.CreateCategory("Runtime"));

        public List<string> PlatformBoxes() =>
            Platform is null ? [] : [.. Platform.MessageBoxes.Select(box => $"platform {box.Title}|{box.Message}" + (box.Kind == MessageBoxKind.Error ? "" : $" ({box.Kind})"))];

        public List<string> Entries(LogLevel level) => [.. Sink.Entries.Where(entry => entry.Level == level).Select(entry => entry.Message)];

        public void Dispose()
        {
            Assert.True(_showFatalError || !Calls.Any(call => call.StartsWith("ShowFatalError", StringComparison.Ordinal)));
            Platform?.Dispose();
            _logger.Dispose();
        }

        private bool ShowFatalError(string title, string message)
        {
            Calls.Add($"ShowFatalError {title}|{message}");
            return ShowFatalErrorThrows is null ? ShowFatalErrorResult : throw ShowFatalErrorThrows;
        }

        private bool ShowSdlFatalError(string title, string message)
        {
            Calls.Add($"sdl {title}|{message}");
            return SdlResult;
        }
    }

    /// <summary>A game whose Initialize fails with the given error (or succeeds for a default error), with an optional module.</summary>
    private sealed class InitFailGame(IEngineModule? module, EngineError error) : IGame
    {
        public void ConfigureModules(ModuleRegistry registry)
        {
            if (module is not null)
            {
                registry.Add(module);
            }
        }

        public Result Initialize(EngineContext context) => error.Message is null ? Result.Success : Result.Failure(error);

        public void Shutdown(EngineContext context)
        {
        }
    }

    /// <summary>A <see cref="FakePlatform"/> that runs an action when a message box is shown, then shows it.</summary>
    private sealed class BoxProbePlatform(FakePlatform inner, Action onBox) : IPlatform
    {
        public string BackendName => inner.BackendName;

        public string VideoDriver => inner.VideoDriver;

        public HeadlessMode Headless => inner.Headless;

        public TimeProvider Clock => inner.Clock;

        public string BaseDirectory => inner.BaseDirectory;

        public PlatformEventBatch Events => inner.Events;

        public IReadOnlyList<DisplayInfo> Displays => inner.Displays;

        public IReadOnlyList<GamepadInfo> Gamepads => inner.Gamepads;

        public Result RumbleGamepad(GamepadId gamepad, GamepadRumble rumble) => inner.RumbleGamepad(gamepad, rumble);

        public Result ShowMessageBox(MessageBoxRequest request)
        {
            onBox();
            return inner.ShowMessageBox(request);
        }

        public Result<string> GetUserDataDirectory() => inner.GetUserDataDirectory();

        public PlatformEventBatch PumpEvents() => inner.PumpEvents();

        public bool WaitForEvents(TimeSpan timeout) => inner.WaitForEvents(timeout);

        public Result<IWindow> CreateWindow(WindowOptions options) => inner.CreateWindow(options);

        public Result<IReadOnlyList<DisplayMode>> GetFullscreenModes(DisplayId display) => inner.GetFullscreenModes(display);

        public Result<string> GetClipboardText() => inner.GetClipboardText();

        public Result SetClipboardText(string text) => inner.SetClipboardText(text);

        public Result SetCursor(SystemCursor cursor) => inner.SetCursor(cursor);

        public Result SetCursorVisible(bool visible) => inner.SetCursorVisible(visible);

        public void Dispose() => inner.Dispose();
    }

    /// <summary>A module that runs an action when it stops.</summary>
    private sealed class StopProbe(Action onStop) : IEngineModule
    {
        public ModuleInfo Info { get; } = new() { Name = "stop-probe" };

        public Result Start(EngineContext context) => Result.Success;

        public void Stop(EngineContext context) => onStop();
    }
}
