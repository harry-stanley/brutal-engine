using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Brutal.Logging;
using Brutal.SdlApi;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Microsoft.Extensions.Logging;
using Xunit;
using BrutalLogCategory = Brutal.Logging.LogCategory;
using EngineLogLevel = BrutalEngine.Core.Logging.LogLevel;
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace BrutalEngine.Platform.Sdl3.Tests;

/// <summary>
/// The BRUTAL log bridge through real platforms and BRUTAL's own <c>LogSystem</c> (docs/design/platform.md
/// section 10). BRUTAL's logging state is process-wide and installs once per process, so every row runs in the SDL
/// collection, disposes its platforms (leaving BRUTAL's logging disabled) and holds whatever order the rows run in.
/// </summary>
[Collection(SdlNativeTests.Name)]
public sealed class BrutalLogBridgeTests
{
    private const string VideoDriverVariable = "SDL_VIDEO_DRIVER";

    // Set on the host, it makes SDL refuse the session's hint, which logs a line: the rows that count lines clear it.
    private const string BackgroundEventsVariable = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";

    [Fact]
    public void BrutalError_ReachesEngineLogger()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Information);
        using (logger)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            using SdlPlatform platform = SdlPlatform.Create(Options(logger)).Value;
            int code = 7;

            // Sdl.TraceLog, which BRUTAL's SDL callbacks log their exceptions to, is internal; LogCategory.Get
            // returns that same category object.
            BrutalLogCategory.Get("Sdl").Error($"scripted SDL error {code}");
            Vulkan.Log.Warning($"scripted Vulkan warning {code}");

            Assert.Equal(
                [new(EngineLogLevel.Error, "Brutal.Sdl", "scripted SDL error 7"), new(EngineLogLevel.Warning, "Brutal.Vulkan", "scripted Vulkan warning 7")],
                Records(logger, sink));
        }
    }

    [Fact]
    public void BrutalDebug_ReachesEngineLoggerAtDebug()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Debug);
        using (logger)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            using SdlPlatform platform = SdlPlatform.Create(Options(logger)).Value;
            int code = 3;

            BrutalLogCategory.Get("Sdl").Debug($"scripted SDL debug {code}");

            Assert.Equal([new(EngineLogLevel.Debug, "Brutal.Sdl", "scripted SDL debug 3")], Records(logger, sink));
        }
    }

    [Fact]
    public void RawSdlCall_ForwardsNothing_DoesNotAllocate()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            using SdlPlatform platform = SdlPlatform.Create(Options(logger)).Value;
            var sdl = BrutalLogCategory.Get("Sdl");

            // The bridge is live and the engine takes Trace, so only the bridge keeps BRUTAL's traces off.
            Assert.True(sdl.IsEnabled(MelLogLevel.Debug));
            Assert.False(sdl.IsEnabled(MelLogLevel.Trace));
            ulong ticks = Sdl.PInvoke.GetTicksNS(); // warm-up: JIT and first-call costs

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                // Logs a BRUTAL trace (Brutal.Sdl/Generated/Sdl.PInvoke.gen.cs, GetTicksNS) before calling SDL.
                ticks = Math.Max(ticks, Sdl.PInvoke.GetTicksNS());
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.True(ticks > 0);
            Assert.Empty(Records(logger, sink));
        }
    }

    [Fact]
    public void Dispose_DisablesLogSystem()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            SdlPlatform platform = SdlPlatform.Create(Options(logger)).Value;
            try
            {
                Assert.True(LogSystem.IsEnabled);

                int code = 5;

                platform.Dispose();
                BrutalLogCategory.Get("Sdl").Error($"after dispose {code}");

                Assert.False(LogSystem.IsEnabled);
                Assert.Empty(Records(logger, sink));

                // The provider is unbound too, so the engine logger isn't held and nothing would forward if BRUTAL's
                // logging were enabled again by someone else.
                ILogger? brutalLogger = BrutalLogCategory.Get("Sdl").Logger;
                Assert.NotNull(brutalLogger);
                Assert.False(brutalLogger.IsEnabled(MelLogLevel.Critical));
            }
            finally
            {
                // Dispose is idempotent: this ends the platform even when an assertion above fails before the Dispose
                // under test, so later rows in the SDL collection fail on their own assertions, not on a live session.
                platform.Dispose();
            }
        }
    }

    [Fact]
    public void SecondPlatform_ReattachesWithoutInitialize()
    {
        (Logger first, MemoryLogSink firstSink) = NewLogger(EngineLogLevel.Trace);
        (Logger second, MemoryLogSink secondSink) = NewLogger(EngineLogLevel.Trace);
        using (first)
        using (second)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            ILogger? installed;
            using (SdlPlatform.Create(Options(first)).Value)
            {
                installed = BrutalLogCategory.Get("Sdl").Logger;
                Assert.True(BrutalLogBridge.IsInstalled);
            }

            // Cleared again: stopping SDL dropped its copy of the environment, and the change with it.
            using var backgroundAgain = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            using SdlPlatform next = SdlPlatform.Create(Options(second)).Value;
            int code = 2;
            BrutalLogCategory.Get("Sdl").Error($"to the second logger {code}");

            // LogSystem.Initialize gives every category a new logger, so the same one means no second Initialize.
            Assert.NotNull(installed);
            Assert.Same(installed, BrutalLogCategory.Get("Sdl").Logger);
            Assert.True(LogSystem.IsEnabled);
            Assert.Empty(Records(first, firstSink));
            Assert.Equal([new(EngineLogLevel.Error, "Brutal.Sdl", "to the second logger 2")], Records(second, secondSink));
        }
    }

    [Fact]
    public void NoLogger_InstallsNothing()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        bool installed = BrutalLogBridge.IsInstalled;
        ILogger? before = BrutalLogCategory.TryGet("Sdl", out BrutalLogCategory? sdl) ? sdl.Logger : null;
        Assert.False(LogSystem.IsEnabled);

        using SdlPlatform platform = SdlPlatform.Create(Options(null)).Value;

        Assert.False(LogSystem.IsEnabled);
        Assert.Equal(installed, BrutalLogBridge.IsInstalled);
        Assert.Same(before, BrutalLogCategory.Get("Sdl").Logger);
    }

    [Fact]
    public void FailedCreate_InstallsNothing()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
            using var background = NativeEnvironmentVariable.Set(BackgroundEventsVariable, null);
            bool installed = BrutalLogBridge.IsInstalled;
            EngineError expected = new(ErrorKind.Native, "SDL_GetDisplays failed: scripted");

            Result<SdlPlatform> failed = SdlPlatform.Create(Options(logger), null, () => expected);

            Assert.True(failed.IsFailure);
            Assert.False(LogSystem.IsEnabled);
            Assert.Equal(installed, BrutalLogBridge.IsInstalled);
            Assert.Empty(Records(logger, sink));
        }
    }

    [Fact]
    public void NoLogger_DisposeLeavesBrutalLoggingAlone()
    {
        using var variable = NativeEnvironmentVariable.Set(VideoDriverVariable, null);
        (Logger logger, _) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            // Installs the bridge, so every BRUTAL category has a logger and enabling BRUTAL's logging is safe.
            SdlPlatform.Create(Options(logger)).Value.Dispose();
        }

        try
        {
            // As a host that enables BRUTAL's logging itself would.
            LogSystem.IsEnabled = true;

            SdlPlatform.Create(Options(null)).Value.Dispose();

            Assert.True(LogSystem.IsEnabled);
        }
        finally
        {
            LogSystem.IsEnabled = false;
        }
    }

    [Fact]
    public void Attach_NullLogger_ThrowsAndInstallsNothing()
    {
        bool installed = BrutalLogBridge.IsInstalled;

        ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(() => BrutalLogBridge.Attach(null!));

        Assert.Equal("logger", thrown.ParamName);
        Assert.False(LogSystem.IsEnabled);
        Assert.Equal(installed, BrutalLogBridge.IsInstalled);
    }

    private static PlatformOptions Options(Logger? logger) =>
        new() { Organization = "BrutalEngine", Application = "Platform.Sdl3.Tests", Headless = HeadlessMode.NoSurface, Logger = logger };

    private static (Logger Logger, MemoryLogSink Sink) NewLogger(EngineLogLevel minimum)
    {
        MemoryLogSink sink = new(16, 8192);
        return (new Logger(new LoggerOptions { Sinks = [sink], MinimumLevel = minimum }), sink);
    }

    private static List<Record> Records(Logger logger, MemoryLogSink sink)
    {
        logger.Flush();
        var records = new MemoryLogRecord[16];
        byte[] messages = new byte[8192];
        int count = sink.CopyTo(records, messages);
        return [.. records.Take(count).Select(r => new Record(r.Level, r.Category, Encoding.UTF8.GetString(r.Message.Span)))];
    }

    private readonly record struct Record(EngineLogLevel Level, string Category, string Message);
}
