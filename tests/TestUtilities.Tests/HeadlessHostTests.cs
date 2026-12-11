using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using Xunit;
using Xunit.Sdk;

namespace BrutalEngine.TestUtilities.Tests;

/// <summary>
/// The headless host: which settings win, its clock, fatal-error boxes, assertion failures from a run, parallel hosts,
/// and its platform's lifetime.
/// </summary>
public sealed class HeadlessHostTests
{
    // The host reads the real environment: with CI set to a non-empty value it shows no box at all.
    private static bool OnCi => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Run_ReplacesFrameLimitAndBackends(bool graphics)
    {
        // The caller's options hold another frame limit and backends that would fail the run or record their use.
        List<string> callerCalls = [];
        FakeGraphicsBackend callerBackend = new(new FakeBackendScript());
        FakeGraphicsBackend hostBackend = new(new FakeBackendScript());
        EngineOptions engine = new HeadlessHostOptions().Engine with
        {
            Splash = new SplashOptions { Enabled = false }, // not about the splash
            FrameLimit = 50,
            Backends = new HostBackends
            {
                CreatePlatform = _ =>
                {
                    callerCalls.Add("CreatePlatform");
                    return new EngineError(ErrorKind.Native, "The caller's platform.", 0);
                },
                Graphics = callerBackend,
                ShowFatalError = (_, _) =>
                {
                    callerCalls.Add("ShowFatalError");
                    return true;
                },
            },
        };
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = engine, Graphics = graphics ? hostBackend : null });
        PlatformProbeGame game = new();

        HostRunResult result = host.Run(game, 3);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Null(result.Failure);
        Assert.Equal(3, result.FramesRun);
        Assert.Empty(callerCalls);
        Assert.Null(callerBackend.LastDevice);
        Assert.Equal(graphics, hostBackend.LastDevice is not null);
        Assert.Equal(host.Platform.BaseDirectory, game.BaseDirectory);
        Assert.Equal(graphics ? 1 : 0, host.Platform.Windows.Count);
    }

    [Theory]
    [InlineData("--frames")]
    [InlineData("--headless")]
    [InlineData("--no-graphics")]
    public void Run_CommandLineOverridingHost_Throws(string option)
    {
        // The engine would apply these over the host's frame limit and mode. The option follows an allowed one, so a check
        // of the first entry only would miss it.
        string[] commandLine = option == "--frames" ? ["--log-level", "trace", option, "50"] : ["--log-level", "trace", option];
        FakeGraphicsBackend backend = new(new FakeBackendScript());
        EngineOptions engine = new HeadlessHostOptions().Engine with { CommandLine = commandLine };
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = engine, Graphics = backend });
        PlatformProbeGame game = new();

        ArgumentException exception = Assert.Throws<ArgumentException>(() => host.Run(game, 3));

        Assert.Equal("Engine", exception.ParamName);
        Assert.Contains(option, exception.Message, StringComparison.Ordinal);
        Assert.Contains("CommandLine", exception.Message, StringComparison.Ordinal);
        Assert.False(game.Initialized);
        Assert.Null(backend.LastDevice);
        Assert.Empty(host.Platform.Windows);
    }

    [Fact]
    public void Run_AllowedCommandLine_ReachesRun()
    {
        EngineOptions engine = new HeadlessHostOptions().Engine with { CommandLine = ["--log-level", "trace", "--size", "640x480"], Splash = new SplashOptions { Enabled = false } };
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = engine, Graphics = new FakeGraphicsBackend(new FakeBackendScript()) });
        bool traceEnabled = false;
        WindowSize? windowSize = null;
        PlatformProbeGame game = new()
        {
            OnInitializeContext = context =>
            {
                traceEnabled = context.Logger.IsEnabled(context.Logger.CreateCategory("Probe"), LogLevel.Trace);
                windowSize = context.Window?.ContentSize;
            },
        };

        HostRunResult result = host.Run(game, 3);

        Assert.Equal((HostExitCode.Success, 3L), (result.ExitCode, result.FramesRun));
        Assert.True(traceEnabled);
        Assert.Equal(new WindowSize(640, 480), windowSize);
    }

    [Theory]
    [InlineData(HeadlessMode.None)]
    [InlineData(HeadlessMode.Offscreen)]
    public void NoGraphics_ForcesNoSurface(HeadlessMode requested)
    {
        // 100 fixed steps a second: each frame without a surface waits 10 ms for events. An hour per pump would show.
        EngineOptions engine = new HeadlessHostOptions().Engine with { Headless = requested, Loop = new FrameLoopOptions { FixedUpdateRate = 100 } };
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = engine, FrameTime = TimeSpan.FromHours(1) });

        HostRunResult result = host.Run(new PlatformProbeGame(), 3);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(HeadlessMode.NoSurface, host.Platform.Headless);
        Assert.Empty(host.Platform.Windows);
        Assert.Equal(TimeSpan.Zero, host.Platform.PumpAdvance);
        Assert.Equal(TimeSpan.FromMilliseconds(30).Ticks, host.Time.GetTimestamp());
    }

    [Theory]
    [InlineData(HeadlessMode.None)]
    [InlineData(HeadlessMode.Offscreen)]
    public void WithGraphics_PumpAdvancesFrameTime(HeadlessMode requested)
    {
        EngineOptions engine = new HeadlessHostOptions().Engine with { Headless = requested };
        using HeadlessHost host = new(new HeadlessHostOptions
        {
            Engine = engine,
            Graphics = new FakeGraphicsBackend(new FakeBackendScript()),
            FrameTime = TimeSpan.FromMilliseconds(7),
        });

        HostRunResult result = host.Run(new PlatformProbeGame(), 3);

        // A run with a surface never waits for events: the three pumps are the only time that passes.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(requested, host.Platform.Headless);
        Assert.Single(host.Platform.Windows);
        Assert.Equal(TimeSpan.FromMilliseconds(21).Ticks, host.Time.GetTimestamp());
    }

    [Fact]
    public void WithGraphics_ZeroFrameTime_ClockStays()
    {
        using HeadlessHost host = new(new HeadlessHostOptions { Graphics = new FakeGraphicsBackend(new FakeBackendScript()), FrameTime = TimeSpan.Zero });

        HostRunResult result = host.Run(new PlatformProbeGame(), 2);

        Assert.Equal(2, result.FramesRun);
        Assert.Equal(0, host.Time.GetTimestamp());
    }

    [Theory]
    [InlineData(true, HeadlessMode.None)] // a desktop run: the box is recorded, unless CI is set
    [InlineData(true, HeadlessMode.Offscreen)] // headless: no box
    [InlineData(false, HeadlessMode.None)] // no graphics forces NoSurface: no box
    public void FatalError_RecordedNotShown(bool graphics, HeadlessMode requested)
    {
        EngineOptions engine = new HeadlessHostOptions().Engine with { Application = "Rocket", Headless = requested, Splash = new SplashOptions { Enabled = false } };
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = engine, Graphics = graphics ? new FakeGraphicsBackend(new FakeBackendScript()) : null });
        PlatformProbeGame game = new() { InitializeResult = new EngineError(ErrorKind.Unsupported, "The save is broken.", 0) };

        HostRunResult result = host.Run(game, 1);

        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.GameInitialize, result.Failure?.Step);
        MessageBoxRequest[] expected = graphics && requested == HeadlessMode.None && !OnCi
            ? [new MessageBoxRequest(MessageBoxKind.Error, "Rocket failed to start", "The save is broken.")]
            : [];
        Assert.Equal(expected, host.Platform.MessageBoxes);
    }

    [Fact]
    public void TwoHosts_Parallel_Independent()
    {
        // Both runs are live at once: each game waits in Initialize until the other's has started. A host that took a
        // process-wide slot (the default SDL platform's one-run count) would fail the second run.
        using Barrier bothStarted = new(2);
        ConcurrentQueue<Exception> failures = new();
        var outcomes = new HostOutcome[2];
        Thread[] threads =
        [
            new(() => RunHost(0, TimeSpan.FromMilliseconds(2), 4)),
            new(() => RunHost(1, TimeSpan.FromMilliseconds(5), 6)),
        ];

        foreach (Thread thread in threads)
        {
            thread.Start();
        }

        foreach (Thread thread in threads)
        {
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "A headless run didn't finish.");
        }

        Assert.Empty(failures);
        Assert.Equal(new HostOutcome(true, HostExitCode.Success, 4, TimeSpan.FromMilliseconds(8).Ticks, 1, outcomes[0].BaseDirectory), outcomes[0]);
        Assert.Equal(new HostOutcome(true, HostExitCode.Success, 6, TimeSpan.FromMilliseconds(30).Ticks, 1, outcomes[1].BaseDirectory), outcomes[1]);
        Assert.NotEqual(outcomes[0].BaseDirectory, outcomes[1].BaseDirectory);

        void RunHost(int index, TimeSpan frameTime, int frames)
        {
            try
            {
                using HeadlessHost host = new(new HeadlessHostOptions { Engine = new HeadlessHostOptions().Engine with { Splash = new SplashOptions { Enabled = false } }, Graphics = new FakeGraphicsBackend(new FakeBackendScript()), FrameTime = frameTime });
                PlatformProbeGame game = new()
                {
                    OnInitialize = () => bothStarted.SignalAndWait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken),
                };
                HostRunResult result = host.Run(game, frames);
                outcomes[index] = new HostOutcome(
                    game.Initialized,
                    result.ExitCode,
                    result.FramesRun,
                    host.Time.GetTimestamp(),
                    host.Platform.Windows.Count,
                    host.Platform.BaseDirectory);
            }
#pragma warning disable CA1031 // Every failure, a failed assertion included, is queued and asserted on the test's thread.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                failures.Enqueue(exception);
            }
        }
    }

    [Fact]
    public void RunGeneric_RunsANewGame()
    {
        using HeadlessHost host = new(new HeadlessHostOptions());

        // The game asks to exit at initialisation, so no frame runs: the limit of 5 would show a game that never ran.
        HostRunResult result = host.Run<ExitingGame>(5);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(0, result.FramesRun);
    }

    [Fact]
    public void Run_Twice_ReusesPlatformAndClock()
    {
        using HeadlessHost host = new(new HeadlessHostOptions { Graphics = new FakeGraphicsBackend(new FakeBackendScript()), FrameTime = TimeSpan.FromMilliseconds(7) });

        HostRunResult first = host.Run(new PlatformProbeGame(), 3);
        HostRunResult second = host.Run(new PlatformProbeGame(), 2);

        Assert.Equal((HostExitCode.Success, 3L), (first.ExitCode, first.FramesRun));
        Assert.Equal((HostExitCode.Success, 2L), (second.ExitCode, second.FramesRun));
        Assert.Equal(TimeSpan.FromMilliseconds(35).Ticks, host.Time.GetTimestamp());
        Assert.Equal(2, host.Platform.Windows.Count);
        Assert.All(host.Platform.Windows, window => Assert.True(window.IsDisposed));
    }

    [Fact]
    public void Run_ForgottenWindows_DisposedPlatformKept()
    {
        using HeadlessHost host = new(new HeadlessHostOptions());
        PlatformProbeGame game = new()
        {
            OnInitializeContext = context =>
            {
                _ = context.Platform.CreateWindow(new WindowOptions { Surface = WindowSurface.None });
                _ = context.Platform.CreateWindow(new WindowOptions { Surface = WindowSurface.None });
            },
        };

        HostRunResult result = host.Run(game, 1);

        // The host's shutdown disposed both windows the game left, as the real platform does, but the platform lives on.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(2, host.Platform.Windows.Count);
        Assert.All(host.Platform.Windows, window => Assert.True(window.IsDisposed));
        Assert.True(Directory.Exists(host.Platform.BaseDirectory));
        Assert.Empty(host.Platform.MessageBoxes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Run_GamePlatformCalls_ForwardedToFake(bool graphics)
    {
        // Every IPlatform member a game reaches through context.Platform, with values a dropped or altered forward changes.
        using HeadlessHost host = new(new HeadlessHostOptions { Engine = new HeadlessHostOptions().Engine with { Splash = new SplashOptions { Enabled = false } }, Graphics = graphics ? new FakeGraphicsBackend(new FakeBackendScript()) : null });
        MessageBoxRequest box = new(MessageBoxKind.Warning, "Fuel", "Low.");
        PlatformCalls? calls = null;
        PlatformProbeGame game = new()
        {
            OnInitializeContext = context =>
            {
                IPlatform platform = context.Platform;

                // The game pumps the event itself, so the host's own pumps never see the quit request.
                host.Platform.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 42)));
                _ = platform.PumpEvents();
                ReadOnlySpan<PlatformEvent> events = platform.Events.Events;
                Result clipboardWrite = platform.SetClipboardText("rocket");
                calls = new PlatformCalls(
                    platform.BackendName,
                    platform.VideoDriver,
                    platform.Headless,
                    platform.Clock,
                    [.. platform.Displays],
                    [.. platform.GetFullscreenModes(new DisplayId(1)).Value],
                    platform.GetUserDataDirectory().Value,
                    clipboardWrite.IsSuccess,
                    platform.GetClipboardText().Value,
                    platform.SetCursor(SystemCursor.Wait).IsSuccess,
                    platform.SetCursorVisible(false).IsSuccess,
                    platform.SetCursorVisible(true).IsSuccess,
                    platform.ShowMessageBox(box),
                    events.Length == 1 ? (events[0].Kind, events[0].Timestamp) : default);
            },
        };

        HostRunResult result = host.Run(game, 1);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.NotNull(calls);
        PlatformCalls c = calls.Value;
        Assert.Equal(("Fake", "fake"), (c.BackendName, c.VideoDriver));
        Assert.Equal(graphics ? HeadlessMode.None : HeadlessMode.NoSurface, c.Headless);
        Assert.Same(host.Time, c.Clock);
        Assert.Equal([FakePlatformOptions.DefaultDisplay], c.Displays);
        Assert.Equal([FakePlatformOptions.DefaultDisplay.CurrentMode], c.Modes);
        Assert.Equal(host.Platform.GetUserDataDirectory().Value, c.UserData);
        Assert.Equal((true, "rocket"), (c.ClipboardWritten, c.Clipboard));
        Assert.Equal((true, true, true), (c.CursorSet, c.CursorHidden, c.CursorShown));
        Assert.Equal((PlatformEventKind.QuitRequested, 42L), c.Event);

        // The fake records every forwarded call; its box result depends only on the mode, never on the CI variable.
        Assert.Equal(["rocket"], host.Platform.ClipboardWrites);
        Assert.Equal([SystemCursor.Wait], host.Platform.CursorCalls);
        Assert.Equal([false, true], host.Platform.CursorVisibleCalls);
        Assert.Equal([box], host.Platform.MessageBoxes);
        Assert.Equal(graphics, c.Box.IsSuccess);
        if (!graphics)
        {
            Assert.Equal(ErrorKind.Unavailable, c.Box.Error.Kind);
        }
    }

    [Fact]
    public void Dispose_DeletesPlatformDirectoriesAndEndsRuns()
    {
        HeadlessHost host = new(new HeadlessHostOptions());
        string baseDirectory = host.Platform.BaseDirectory;

        host.Dispose();
        host.Dispose();

        Assert.False(Directory.Exists(baseDirectory));
        Assert.Throws<ObjectDisposedException>(() => host.Platform.MessageBoxes);
        // The host's own guard, not the disposed platform part-way into start-up.
        Assert.Equal(typeof(HeadlessHost).FullName, Assert.Throws<ObjectDisposedException>(() => host.Run(new PlatformProbeGame(), 1)).ObjectName);
        Assert.Equal(0, host.Time.GetTimestamp());
    }

    [Fact]
    public void Constructor_NullOptions_Throws() =>
        Assert.Equal("options", Assert.Throws<ArgumentNullException>(() => new HeadlessHost(null!)).ParamName);

    [Fact]
    public void Constructor_NullEngine_Throws()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => new HeadlessHost(new HeadlessHostOptions { Engine = null! }));

        Assert.Equal("options", exception.ParamName);
        Assert.Contains("Engine", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Constructor_NegativeFrameTime_Throws()
    {
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new HeadlessHost(new HeadlessHostOptions { FrameTime = TimeSpan.FromTicks(-1) }));

        Assert.Equal("options", exception.ParamName);
        Assert.Contains("FrameTime", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Run_FramesBelowOne_Throws(int frames)
    {
        using HeadlessHost host = new(new HeadlessHostOptions());
        PlatformProbeGame game = new();

        Assert.Equal("frames", Assert.Throws<ArgumentOutOfRangeException>(() => host.Run(game, frames)).ParamName);
        Assert.False(game.Initialized);
    }

    [Fact]
    public void Run_NullGame_Throws()
    {
        using HeadlessHost host = new(new HeadlessHostOptions());

        Assert.Equal("game", Assert.Throws<ArgumentNullException>(() => host.Run(null!, 1)).ParamName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssertInCallback_FailsWithItsMessage(bool inModule)
    {
        // A failed Assert.Fail in the game's Initialize, or a failed Assert.Equal (a XunitException subclass) in a module's
        // EndFrame: the host ends the run as a crash, and Run throws that same exception, not the crash result.
        using HeadlessHost host = new(new HeadlessHostOptions());
        AssertingModule module = new();
        AssertingGame game = new(inModule ? module : null);

        XunitException thrown = Assert.ThrowsAny<XunitException>(() => host.Run(game, 3));

        Exception? original = inModule ? module.Thrown : game.Thrown;
        Assert.NotNull(original);
        Assert.Same(original, thrown);
        Assert.Contains(inModule ? "Expected: 1" : "the probe's own failure", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(inModule ? 1 : 0, module.EndFrames);

        // Rethrown with its stack trace kept, so the failure still points at the callback's own frame.
        Assert.Contains(inModule ? nameof(AssertingModule) : nameof(AssertingGame), thrown.StackTrace, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AssertionExceptionInCallback_FailsWithItsMessage(bool markerOnly)
    {
        // The assertion failure's own type carries xUnit's marker: a plain XunitException, or a type that implements
        // Xunit.Sdk.IAssertionException directly, with no XunitException base.
        using HeadlessHost host = new(new HeadlessHostOptions());
        Exception crash = markerOnly ? new MarkerOnlyAssertionException() : new XunitException("A plain assertion failure.");
        PlatformProbeGame game = new() { OnInitialize = () => throw crash };

        Exception thrown = Assert.ThrowsAny<Exception>(() => host.Run(game, 1));

        Assert.Same(crash, thrown);
        Assert.Equal(markerOnly ? "A marker-only assertion failure." : "A plain assertion failure.", thrown.Message);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("wrapped assertion")]
    [InlineData("lookalike marker")]
    public void OtherException_StillReturnsCrash(string kind)
    {
        // Only the crash exception itself is matched, by xUnit's marker interface's full name: an assertion failure wrapped
        // in another exception, or a marker of the same simple name in another namespace, is a real crash.
        using HeadlessHost host = new(new HeadlessHostOptions());
        Exception crash = kind switch
        {
            "plain" => new InvalidOperationException("A real crash."),
            "wrapped assertion" => new InvalidOperationException("A real crash.", new XunitException("An inner assertion.")),
            _ => new LookalikeAssertionException(),
        };
        PlatformProbeGame game = new() { OnInitialize = () => throw crash };

        HostRunResult result = host.Run(game, 1);

        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Same(crash, result.CrashException);
    }

    // What a game read and got back through context.Platform.
    private readonly record struct PlatformCalls(
        string BackendName,
        string VideoDriver,
        HeadlessMode Headless,
        TimeProvider Clock,
        DisplayInfo[] Displays,
        DisplayMode[] Modes,
        string UserData,
        bool ClipboardWritten,
        string Clipboard,
        bool CursorSet,
        bool CursorHidden,
        bool CursorShown,
        Result Box,
        (PlatformEventKind Kind, long Timestamp) Event);

    // What one parallel host's run produced, read on its own thread.
    private readonly record struct HostOutcome(bool BothStarted, HostExitCode ExitCode, long FramesRun, long Ticks, int Windows, string BaseDirectory);

    /// <summary>A game that records the platform it was given and runs the test's hooks at initialisation.</summary>
    private sealed class PlatformProbeGame : Game
    {
        public Result InitializeResult { get; init; } = Result.Success;

        public Func<bool>? OnInitialize { get; init; }

        public Action<EngineContext>? OnInitializeContext { get; init; }

        public bool Initialized { get; private set; }

        public string? BaseDirectory { get; private set; }

        public override Result Initialize(EngineContext context)
        {
            BaseDirectory = context.Platform.BaseDirectory;
            OnInitializeContext?.Invoke(context);
            Initialized = OnInitialize?.Invoke() ?? true;
            return InitializeResult;
        }
    }

    /// <summary>A game that fails an assertion at initialisation, or adds a module that fails one in its first EndFrame.</summary>
    private sealed class AssertingGame(AssertingModule? module) : Game
    {
        public Exception? Thrown { get; private set; }

        public override void ConfigureModules(ModuleRegistry modules)
        {
            if (module is not null)
            {
                modules.Add(module);
            }
        }

        public override Result Initialize(EngineContext context)
        {
            if (module is null)
            {
                try
                {
                    Assert.Fail("the probe's own failure");
                }
                catch (FailException exception)
                {
                    Thrown = exception;
                    throw;
                }
            }

            return Result.Success;
        }
    }

    /// <summary>A module whose first EndFrame fails an Assert.Equal.</summary>
    private sealed class AssertingModule() : EngineModule(new ModuleInfo { Name = "asserting" })
    {
        public Exception? Thrown { get; private set; }

        public int EndFrames { get; private set; }

        public override void EndFrame(in FrameContext frame)
        {
            EndFrames++;
            try
            {
                Assert.Equal(1, EndFrames + 1);
            }
            catch (EqualException exception)
            {
                Thrown = exception;
                throw;
            }
        }
    }

    /// <summary>Has xUnit's marker's simple name, in another namespace: not an assertion failure.</summary>
    private interface IAssertionException;

    private sealed class LookalikeAssertionException() : Exception("Not an xUnit assertion."), IAssertionException;

    /// <summary>Implements xUnit's real marker directly, with no XunitException base: an assertion failure.</summary>
    private sealed class MarkerOnlyAssertionException() : Exception("A marker-only assertion failure."), Xunit.Sdk.IAssertionException;

    /// <summary>A game that asks to exit as soon as it is initialised.</summary>
    private sealed class ExitingGame : Game
    {
        public override Result Initialize(EngineContext context)
        {
            context.RequestExit();
            return Result.Success;
        }
    }
}
