using System;
using System.IO;
using System.Text;
using System.Threading;
using Brutal.SdlApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Xunit;

namespace BrutalEngine.Platform.Sdl3.Tests;

[Collection(SdlNativeTests.Name)]
public sealed class SdlVideoSessionTests
{
    private const string VideoDriverVariable = "SDL_VIDEO_DRIVER";
    private const string VulkanLibraryVariable = "SDL_VULKAN_LIBRARY";
    private const string UnrelatedHint = "BRUTALENGINE_TEST_UNRELATED_HINT";

    // Set on the host, it makes SDL refuse the session's hint, which logs a line: the rows that count lines clear it.
    private const string BackgroundEventsVariable = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";

    private const SdlInitFlags VideoAndGamepad = SdlInitFlags.Video | SdlInitFlags.Gamepad;

    // A driver name SDL doesn't have, so SDL_Init(SDL_INIT_VIDEO) fails.
    private const string MissingVideoDriver = "brutalengine-missing-driver";

    private static PlatformOptions Options(HeadlessMode headless, Logger? logger = null) =>
        new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = headless, Logger = logger };

    [Fact]
    public void Start_NoSurface_OnWorkerThread_UsesDummy()
    {
        string? driver = null;
        HeadlessMode headless = HeadlessMode.None;
        bool startedVideo = false;
        Exception? failure = null;
        Thread worker = new(() =>
        {
            try
            {
                using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
                using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;
                driver = session.VideoDriver;
                headless = session.Headless;
                startedVideo = Sdl.PInvoke.WasInit(SdlInitFlags.Video) == SdlInitFlags.Video;
            }
            catch (Exception exception)
            {
                failure = exception;
            }
        })
        {
            // A background thread, so a worker hung in SDL can't keep the test host alive after the bounded join.
            IsBackground = true,
        };

        worker.Start();

        // Bounded, so a hang inside SDL fails the test instead of hanging the test host.
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "The worker thread didn't finish within 30 s.");
        Assert.Null(failure);
        Assert.Equal("dummy", driver);
        Assert.Equal(HeadlessMode.NoSurface, headless);
        Assert.True(startedVideo);
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Start_EnvironmentForcesDummy_OffscreenRequested_IsUnsupported()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");

        Result<SdlVideoSession> result = SdlVideoSession.Start(Options(HeadlessMode.Offscreen), null);

        Assert.True(result.TryGetError(out EngineError error));
        Assert.Equal(ErrorKind.Unsupported, error.Kind);
        Assert.Contains("'dummy'", error.Message, StringComparison.Ordinal);
        Assert.Contains("SDL_VIDEO_DRIVER", error.Message, StringComparison.Ordinal);
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Start_EnvironmentForcesDummy_NoneRequested_ReportsNoSurface()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.None), null).Value;

        Assert.Equal("dummy", session.VideoDriver);
        Assert.Equal(HeadlessMode.NoSurface, session.Headless);
    }

    [Fact]
    public void Start_SecondLiveSession_Throws()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using SdlVideoSession first = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        _ = Assert.Throws<InvalidOperationException>(() => SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null));
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Start_AfterDispose_Succeeds()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value.Dispose();
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));

        using SdlVideoSession second = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, second.Headless);
    }

    [Fact]
    public void Start_AfterFailedStart_Succeeds()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");
        Assert.True(SdlVideoSession.Start(Options(HeadlessMode.Offscreen), null).IsFailure);

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, session.Headless);
    }

    [Fact]
    public void Start_InvalidOptions_ThrowsBeforeStartingSdl()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        Result<SdlVideoSession> started = default;
        try
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() => started = SdlVideoSession.Start(Options(HeadlessMode.NoSurface) with { EventCapacity = 0 }, null));
        }
        finally
        {
            // A regression that returns a session instead of throwing must not leave SDL started for later tests.
            if (started.TryGetValue(out SdlVideoSession? leaked))
            {
                leaked.Dispose();
            }
        }

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, session.Headless);
    }

    [Fact]
    public void Start_DisposedLogger_ThrowsAndLeavesNoSessionLive()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(1, 64)] });
        logger.Dispose();

        Result<SdlVideoSession> started = default;
        try
        {
            _ = Assert.Throws<ObjectDisposedException>(() => started = SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), null));
        }
        finally
        {
            // A regression that returns a session instead of throwing must not leave SDL started for later tests.
            if (started.TryGetValue(out SdlVideoSession? leaked))
            {
                leaked.Dispose();
            }
        }

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, session.Headless);
    }

    [Fact]
    public void Dispose_Twice_StopsOnce()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        SdlVideoSession disposed = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;
        disposed.Dispose();
        using SdlVideoSession live = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        disposed.Dispose();

        // The second Dispose releases neither the live session's video reference nor the driver hint it set.
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        Assert.Equal("dummy", Sdl.PInvoke.GetHint(VideoDriverVariable));
        _ = Assert.Throws<InvalidOperationException>(() => SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null));
    }

    [Fact]
    public void Dispose_WithAudioRunning_LeavesAudioRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using RunningAudio audio = new();

        SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value.Dispose();

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(VideoAndGamepad | SdlInitFlags.Joystick));
    }

    [Fact]
    public void Start_StartsVideoAndGamepad()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(VideoAndGamepad, Sdl.PInvoke.WasInit(VideoAndGamepad));
        Assert.Equal("1", Sdl.PInvoke.GetHint(BackgroundEventsVariable));
    }

    // Audio keeps SDL running, so SDL_Quit doesn't stop the gamepads or clear the hint: only the session's own stop can.
    [Fact]
    public void Dispose_StopsGamepadAndResetsTheHint()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using RunningAudio audio = new();
        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;
        Assert.Equal(SdlInitFlags.Gamepad, Sdl.PInvoke.WasInit(SdlInitFlags.Gamepad));

        session.Dispose();

        AssertGamepadsStopped();
    }

    // Refused before the gamepads start; a platform that fails after they did; and a gamepad failure whose warning
    // throws, after the hint was set.
    [Theory]
    [InlineData("headless refused")]
    [InlineData("platform fails")]
    [InlineData("warning throws")]
    public void FailedStart_StopsGamepad(string failure)
    {
        InvalidOperationException clockFailure = new("clock failure");
        using Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(16, 4096)], TimeProvider = new ThrowingClock(1, clockFailure) });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, failure == "headless refused" ? "dummy" : null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using RunningAudio audio = new();

        switch (failure)
        {
            case "headless refused":
                AssertFails(SdlVideoSession.Start(Options(HeadlessMode.Offscreen), null), ErrorKind.Unsupported);
                break;
            case "platform fails":
                SdlInitFlags startedBefore = 0;
                Assert.True(SdlPlatform.Create(Options(HeadlessMode.NoSurface), null, () =>
                {
                    startedBefore = Sdl.PInvoke.WasInit(VideoAndGamepad);
                    return new EngineError(ErrorKind.Native, "scripted");
                }).IsFailure);
                Assert.Equal(VideoAndGamepad, startedBefore);
                break;
            default:
                Assert.Same(clockFailure, Assert.Throws<InvalidOperationException>(() =>
                    SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), null, () => 0).Value.Dispose()));
                break;
        }

        AssertGamepadsStopped();
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Start_GamepadFails_WarnsAndContinues()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);

        // The seam fails as SDL does: a 0 status with an error text set, here by opening a gamepad that doesn't exist.
        string? sdlError = null;
        using SdlPlatform platform = SdlPlatform.Create(Options(HeadlessMode.NoSurface, logger), null, SdlDisplays.Build, startGamepads: () =>
        {
            Assert.Equal("1", Sdl.PInvoke.GetHint(BackgroundEventsVariable)); // set before the gamepads start
            Assert.True(Sdl.PInvoke.OpenGamepad(uint.MaxValue).IsNull());
            sdlError = Sdl.PInvoke.GetError();
            return 0;
        }).Value;

        Assert.Equal(0, platform.PumpEvents().Events.Length);
        Assert.Empty(platform.Gamepads);
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(VideoAndGamepad));
        (LogLevel level, string category, string message) = Assert.Single(Records(logger, sink));
        Assert.Equal((LogLevel.Warning, "Platform"), (level, category));
        Assert.False(string.IsNullOrEmpty(sdlError));
        Assert.EndsWith("SDL_InitSubSystem failed: " + sdlError, message, StringComparison.Ordinal);
    }

    // Audio keeps SDL and its hints alive past the session. The session sets the hint only when there is no value yet, and
    // resets it only while the value is still its own: one from the environment or another user of SDL stays, whatever its
    // priority, and so does one set during the run.
    [Theory]
    [InlineData("free", "1", null)]
    [InlineData("platform fails", "1", null)]
    [InlineData("gamepads fail", "1", null)]
    [InlineData("environment", "0", "0")]
    [InlineData("environment, line breaks", "0\nforged\u2028", "0\nforged\u2028")]
    [InlineData("another user", "0", "0")]
    [InlineData("another user, same priority", "0", "0")]
    [InlineData("another user, same value", "1", "1")]
    [InlineData("another user, later", "1", "0")]
    public void BackgroundHint_IsSetAndReset(string row, string whileRunning, string? afterwards)
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Debug });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, row.StartsWith("environment", StringComparison.Ordinal) ? whileRunning : null);
        using RunningAudio audio = new();
        if (row == "another user")
        {
            Assert.NotEqual(0, Sdl.PInvoke.SetHintWithPriority(BackgroundEventsVariable, "0", SdlHintPriority.Override));
        }
        else if (row is "another user, same priority" or "another user, same value")
        {
            Assert.NotEqual(0, Sdl.PInvoke.SetHint(BackgroundEventsVariable, whileRunning));
        }

        string? seen = null;
        if (row == "platform fails")
        {
            Assert.True(SdlPlatform.Create(Options(HeadlessMode.NoSurface, logger), null, () =>
            {
                seen = Sdl.PInvoke.GetHint(BackgroundEventsVariable);
                return new EngineError(ErrorKind.Native, "scripted");
            }).IsFailure);
        }
        else
        {
            using SdlVideoSession session = SdlVideoSession.Start(
                Options(HeadlessMode.NoSurface, logger), null, row == "gamepads fail" ? () => 0 : null).Value;
            seen = Sdl.PInvoke.GetHint(BackgroundEventsVariable);
            if (row == "another user, later")
            {
                Assert.NotEqual(0, Sdl.PInvoke.SetHint(BackgroundEventsVariable, "0"));
            }
        }

        string? left = Sdl.PInvoke.GetHint(BackgroundEventsVariable);
        _ = Sdl.PInvoke.ResetHint(BackgroundEventsVariable);
        Assert.Equal((whileRunning, afterwards), (seen, left));
        (LogLevel Level, string Category, string Message)[] records = Records(logger, sink);
        bool wasThere = whileRunning != "1" || row == "another user, same value";
        LogLevel[] levels = row == "gamepads fail" ? [LogLevel.Warning] : wasThere ? [LogLevel.Information] : [];
        Assert.Equal(levels, Array.ConvertAll(records, record => record.Level));
        Assert.All(
            Array.FindAll(records, record => record.Level == LogLevel.Information),
            record => Assert.Equal(
                $"Gamepad events in the background are {(whileRunning == "1" ? "on" : "off")}: the hint {BackgroundEventsVariable} has a value already, from the environment or another user of SDL, and keeps it.",
                record.Message));
    }

    // Also with gamepads that can't start, when SDL never makes an entry for the hint. The session doesn't reset what it
    // didn't set, so its end logs nothing about it.
    [Fact]
    public void Start_BackgroundHintOverriddenByEnvironment_LogsInformation()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Debug });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, "0");

        using (SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), null, () => 0).Value)
        {
            Assert.Equal("0", Sdl.PInvoke.GetHint(BackgroundEventsVariable));
        }

        (LogLevel Level, string Category, string Message)[] records = Records(logger, sink);
        Assert.Equal([LogLevel.Information, LogLevel.Warning], Array.ConvertAll(records, record => record.Level));
        Assert.Contains(BackgroundEventsVariable, records[0].Message, StringComparison.Ordinal);
    }

    // A session that never started the gamepads doesn't stop someone else's.
    [Fact]
    public void Dispose_GamepadFailed_LeavesAnotherOwnersGamepadRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        Assert.NotEqual(0, Sdl.PInvoke.InitSubSystem(SdlInitFlags.Gamepad));
        try
        {
            SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null, () => 0).Value.Dispose();

            Assert.Equal(SdlInitFlags.Gamepad, Sdl.PInvoke.WasInit(VideoAndGamepad));
        }
        finally
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Gamepad);
            Sdl.PInvoke.Quit();
        }
    }

    // SDL counts the references: the platform releases the one it took, so the other owner's keeps the gamepads running.
    [Fact]
    public void Dispose_GamepadsHeldByAnotherOwner_LeavesThemRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using HeldSubsystem gamepads = new(SdlInitFlags.Gamepad);

        SdlPlatform.Create(Options(HeadlessMode.NoSurface)).Value.Dispose();

        Assert.Equal(SdlInitFlags.Gamepad, Sdl.PInvoke.WasInit(VideoAndGamepad));
    }

    [Fact]
    public void Dispose_Alone_StopsSdl()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);

        // A hint the session never touches: only SDL_Quit clears it, so its absence afterwards shows SDL fully stopped
        // rather than only its subsystems.
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(UnrelatedHint, "1"));

        SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value.Dispose();

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(0));
        Assert.Null(Sdl.PInvoke.GetHint(UnrelatedHint));
    }

    [Fact]
    public void Dispose_WithAudioRunning_ResetsVulkanLibraryHint()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, null);
        using RunningAudio audio = new();

        SdlVideoSession.Start(Options(HeadlessMode.NoSurface), new() { VulkanLibraryPath = Path.GetTempPath() }).Value.Dispose();

        Assert.Null(Sdl.PInvoke.GetHint(VulkanLibraryVariable));
    }

    [Fact]
    public void Dispose_HintsSet_LogsNothing()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Debug });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, null);

        SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), new() { VulkanLibraryPath = Path.GetTempPath() }).Value.Dispose();

        Assert.Empty(Records(logger, sink));
    }

    [Fact]
    public void Dispose_HintOverriddenByEnvironment_LogsDebug()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Debug });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, "from-environment");

        SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), new() { VulkanLibraryPath = Path.GetTempPath() }).Value.Dispose();

        // The refused hint is logged at Information when the session starts, and SDL has no such hint to reset at Dispose.
        (LogLevel Level, string Category, string Message)[] records = Records(logger, sink);
        Assert.Equal(2, records.Length);
        Assert.Equal(LogLevel.Information, records[0].Level);
        Assert.Equal(LogLevel.Debug, records[1].Level);
        Assert.Equal("Platform", records[1].Category);
        Assert.Contains(VulkanLibraryVariable, records[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_LoggerTimeProviderThrows_StopsSdlAndEndsTheSession()
    {
        InvalidOperationException clockFailure = new("clock failure");
        using Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(16, 4096)], MinimumLevel = LogLevel.Debug, TimeProvider = new ThrowingClock(2, clockFailure) });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, "from-environment");

        // A hint the session never touches: only SDL_Quit clears it, so its absence afterwards shows SDL fully stopped.
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(UnrelatedHint, "1"));
        SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), new() { VulkanLibraryPath = Path.GetTempPath() }).Value;

        // The refused Vulkan hint was logged at start (timestamp 1); the Debug line for the reset SDL refuses is the
        // second entry, whose timestamp throws.
        Assert.Same(clockFailure, Assert.Throws<InvalidOperationException>(session.Dispose));

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(0));
        Assert.Null(Sdl.PInvoke.GetHint(UnrelatedHint));
    }

    [Fact]
    public void Dispose_LoggerTimeProviderThrows_LaterStartSucceeds()
    {
        InvalidOperationException clockFailure = new("clock failure");
        using Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(16, 4096)], MinimumLevel = LogLevel.Debug, TimeProvider = new ThrowingClock(2, clockFailure) });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, "from-environment");
        SdlVideoSession first = SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), new() { VulkanLibraryPath = Path.GetTempPath() }).Value;
        Assert.Same(clockFailure, Assert.Throws<InvalidOperationException>(first.Dispose));

        using SdlVideoSession second = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, second.Headless);
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));

        // A Dispose that threw is still done: calling it again stops nothing, so the second session keeps its video
        // reference.
        first.Dispose();
        Assert.Equal(SdlInitFlags.Video, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void Start_StopAfterRefusedHeadlessThrows_LeavesNoSessionLive()
    {
        InvalidOperationException clockFailure = new("clock failure");
        using Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(16, 4096)], MinimumLevel = LogLevel.Debug, TimeProvider = new ThrowingClock(2, clockFailure) });

        // The environment forces 'dummy', so SDL refuses the 'offscreen' hint (logged at start, timestamp 1) and the
        // offscreen request is refused after SDL_Init; the stop's Debug line for the hint SDL has no need to reset throws.
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");

        // A hint the session never touches: only SDL_Quit clears it, so its absence afterwards shows SDL fully stopped
        // even though the driver hint's Debug line threw.
        Assert.NotEqual(0, Sdl.PInvoke.SetHint(UnrelatedHint, "1"));
        Result<SdlVideoSession> started = default;
        try
        {
            Assert.Same(clockFailure, Assert.Throws<InvalidOperationException>(() => started = SdlVideoSession.Start(Options(HeadlessMode.Offscreen, logger), null)));
        }
        finally
        {
            // A regression that returns a session instead of throwing must not leave SDL started for later tests.
            if (started.TryGetValue(out SdlVideoSession? leaked))
            {
                leaked.Dispose();
            }
        }

        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
        Assert.Null(Sdl.PInvoke.GetHint(UnrelatedHint));

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value;

        Assert.Equal(HeadlessMode.NoSurface, session.Headless);
    }

    [Fact]
    public void FailedStart_WithAudioRunning_LeavesAudioRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");
        using RunningAudio audio = new();

        AssertFails(SdlVideoSession.Start(Options(HeadlessMode.Offscreen), null), ErrorKind.Unsupported);

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void FailedStart_WithAudioRunning_ResetsHints()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, "dummy");
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, null);
        using RunningAudio audio = new();

        AssertFails(SdlVideoSession.Start(Options(HeadlessMode.Offscreen), new() { VulkanLibraryPath = Path.GetTempPath() }), ErrorKind.Unsupported);

        Assert.Null(Sdl.PInvoke.GetHint(VulkanLibraryVariable));
    }

    [Fact]
    public void FailedInit_WithAudioRunning_LeavesAudioRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, MissingVideoDriver);
        using RunningAudio audio = new();

        AssertFails(SdlVideoSession.Start(Options(HeadlessMode.None), null), ErrorKind.Native);

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Video));
    }

    [Fact]
    public void FailedInit_WithAudioRunning_ResetsHints()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, MissingVideoDriver);
        using var vulkan = NativeEnvironmentVariable.Set(VulkanLibraryVariable, null);
        using RunningAudio audio = new();

        AssertFails(SdlVideoSession.Start(Options(HeadlessMode.None), new() { VulkanLibraryPath = Path.GetTempPath() }), ErrorKind.Native);

        Assert.Null(Sdl.PInvoke.GetHint(VulkanLibraryVariable));
    }

    [Fact]
    public void Start_DisposedLogger_WithAudioRunning_LeavesAudioRunning()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using RunningAudio audio = new();
        Logger logger = new(new LoggerOptions { Sinks = [new MemoryLogSink(1, 64)] });
        logger.Dispose();

        Result<SdlVideoSession> started = default;
        try
        {
            _ = Assert.Throws<ObjectDisposedException>(() => started = SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), null));
        }
        finally
        {
            // A regression that returns a session instead of throwing must not leave SDL video started for later tests.
            if (started.TryGetValue(out SdlVideoSession? leaked))
            {
                leaked.Dispose();
            }
        }

        Assert.Equal(SdlInitFlags.Audio, Sdl.PInvoke.WasInit(SdlInitFlags.Audio));
    }

    [Fact]
    public void Start_AfterHeadlessSession_DoesNotInheritDriverHint()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);

        // Audio keeps SDL running, so SDL_Quit (which clears every hint) doesn't run: only the session's own reset can
        // clear the driver hint its headless request set.
        using RunningAudio audio = new();
        SdlVideoSession.Start(Options(HeadlessMode.NoSurface), null).Value.Dispose();

        Assert.Null(Sdl.PInvoke.GetHint(VideoDriverVariable));
        Result<SdlVideoSession> next = SdlVideoSession.Start(Options(HeadlessMode.None), null);

        // With no request, SDL picks the host's own driver (or fails on a host with no display); only an inherited
        // hint would give it 'dummy'.
        if (next.TryGetValue(out SdlVideoSession? session))
        {
            using (session)
            {
                Assert.NotEqual("dummy", session.VideoDriver);
            }
        }
    }

    [Fact]
    public void Start_VulkanLibraryPath_SetsHint()
    {
        string path = Path.Combine(Path.GetTempPath(), "vulkan-loader-test");
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set("SDL_VULKAN_LIBRARY", null);

        using SdlVideoSession session = SdlVideoSession.Start(Options(HeadlessMode.NoSurface), new() { VulkanLibraryPath = path }).Value;

        Assert.Equal(path, Sdl.PInvoke.GetHint("SDL_VULKAN_LIBRARY"));
    }

    [Fact]
    public void Start_EnvironmentOverridesVulkanHint_LogsInformationAndStarts()
    {
        MemoryLogSink sink = new(16, 4096);
        using Logger logger = new(new LoggerOptions { Sinks = [sink] });
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
        using var vulkan = NativeEnvironmentVariable.Set("SDL_VULKAN_LIBRARY", "from-environment");

        using (SdlVideoSession.Start(Options(HeadlessMode.NoSurface, logger), new() { VulkanLibraryPath = Path.GetTempPath() }).Value)
        {
            Assert.Equal("from-environment", Sdl.PInvoke.GetHint("SDL_VULKAN_LIBRARY"));
        }

        logger.Flush();
        var records = new MemoryLogRecord[16];
        byte[] messages = new byte[4096];
        int count = sink.CopyTo(records, messages);
        MemoryLogRecord record = Assert.Single(records.AsSpan(0, count).ToArray());
        Assert.Equal(LogLevel.Information, record.Level);
        Assert.Equal("Platform", record.Category);
        Assert.Contains("SDL_VULKAN_LIBRARY", Encoding.UTF8.GetString(record.Message.Span), StringComparison.Ordinal);
    }

    private static void AssertGamepadsStopped()
    {
        Assert.Equal((SdlInitFlags)0, Sdl.PInvoke.WasInit(SdlInitFlags.Gamepad | SdlInitFlags.Joystick));
        Assert.Null(Sdl.PInvoke.GetHint(BackgroundEventsVariable));
    }

    private static void AssertFails(Result<SdlVideoSession> result, ErrorKind kind)
    {
        if (result.TryGetValue(out SdlVideoSession? leaked))
        {
            // A regression that starts must not leave SDL video started for later tests.
            leaked.Dispose();
            Assert.Fail("The start succeeded; a failure was expected.");
        }

        Assert.Equal(kind, result.Error.Kind);
    }

    private static (LogLevel Level, string Category, string Message)[] Records(Logger logger, MemoryLogSink sink)
    {
        logger.Flush();
        var records = new MemoryLogRecord[16];
        byte[] messages = new byte[4096];
        int count = sink.CopyTo(records, messages);
        var result = new (LogLevel, string, string)[count];
        for (int i = 0; i < count; i++)
        {
            result[i] = (records[i].Level, records[i].Category, Encoding.UTF8.GetString(records[i].Message.Span));
        }

        return result;
    }

    /// <summary>
    /// A clock whose <see cref="GetUtcNow"/> throws a given exception from its N-th call on (1-based), so the log lines
    /// before it pass. The logger reads the time once per entry it dispatches.
    /// </summary>
    private sealed class ThrowingClock(int throwFromCall, Exception exception) : TimeProvider
    {
        private int _calls;

        public override DateTimeOffset GetUtcNow() =>
            Interlocked.Increment(ref _calls) >= throwFromCall ? throw exception : DateTimeOffset.UnixEpoch;
    }

    /// <summary>
    /// SDL's audio subsystem on its dummy driver, started as an audio backend beside the platform would start it.
    /// Dispose stops it again, and SDL with it when nothing else is running, so later tests start from a stopped SDL.
    /// </summary>
    private sealed class RunningAudio : IDisposable
    {
        private readonly NativeEnvironmentVariable _driver;

        public RunningAudio()
        {
            _driver = NativeEnvironmentVariable.Set("SDL_AUDIO_DRIVER", "dummy");
            if (Sdl.PInvoke.InitSubSystem(SdlInitFlags.Audio) == 0)
            {
                string? error = Sdl.PInvoke.GetError();
                _driver.Dispose();
                Assert.Fail($"SDL_InitSubSystem(SDL_INIT_AUDIO) failed: {error}");
            }
        }

        public void Dispose()
        {
            Sdl.PInvoke.QuitSubSystem(SdlInitFlags.Audio);
            if (Sdl.PInvoke.WasInit(0) == 0)
            {
                Sdl.PInvoke.Quit();
            }

            _driver.Dispose();
        }
    }
}
