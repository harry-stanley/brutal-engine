using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using Microsoft.Extensions.Logging;
using Xunit;
using EngineLogLevel = BrutalEngine.Core.Logging.LogLevel;
using MelLogLevel = Microsoft.Extensions.Logging.LogLevel;

namespace BrutalEngine.Platform.Sdl3.Tests;

/// <summary>
/// The bridge's provider on its own, with no BRUTAL state: level mapping, Trace and other never-enabled levels,
/// target binding and category names (docs/design/platform.md section 10).
/// </summary>
public sealed class BrutalLoggerProviderTests
{
    [Theory]
    [InlineData(MelLogLevel.Debug, EngineLogLevel.Debug)]
    [InlineData(MelLogLevel.Information, EngineLogLevel.Information)]
    [InlineData(MelLogLevel.Warning, EngineLogLevel.Warning)]
    [InlineData(MelLogLevel.Error, EngineLogLevel.Error)]
    [InlineData(MelLogLevel.Critical, EngineLogLevel.Critical)]
    public void LevelMapping_Table(MelLogLevel brutalLevel, EngineLogLevel expected)
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");

            Assert.True(forwarder.IsEnabled(brutalLevel));
            Send(forwarder, brutalLevel, "forwarded 7");

            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal((expected, "Brutal.Sdl", "forwarded 7", string.Empty), (record.Level, record.Category, record.Message, record.CallerFile));
        }
    }

    [Fact]
    public void Trace_IsDisabled()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");
            int formatted = 0;

            // The engine category takes Trace, so only the provider can refuse it.
            Assert.True(logger.CreateCategory("Brutal.Sdl").IsEnabled(EngineLogLevel.Trace));
            Assert.False(forwarder.IsEnabled(MelLogLevel.Trace));
            forwarder.Log(MelLogLevel.Trace, default, "trace", null, (state, _) => { formatted++; return state; });

            Assert.Equal(0, formatted);
            Assert.Empty(Records(logger, sink));
        }
    }

    [Fact]
    public void DisabledLevel_DoesNotAllocate()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            logger.SetLevel(logger.CreateCategory("Brutal.Sdl"), EngineLogLevel.Warning);
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");
            ILogger unbound = new BrutalLoggerProvider().CreateLogger("Sdl");
            bool enabled = Send(forwarder, MelLogLevel.Trace); // warm-up
            enabled |= Send(forwarder, MelLogLevel.Debug);
            enabled |= Send(unbound, MelLogLevel.Error);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                enabled |= Send(forwarder, MelLogLevel.Trace);
                enabled |= Send(forwarder, MelLogLevel.Debug);
                enabled |= Send(forwarder, MelLogLevel.None);
                enabled |= Send(unbound, MelLogLevel.Error);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(0, allocated);
            Assert.False(enabled);
            Assert.Empty(Records(logger, sink));
        }

        // Asks, then logs with a cached formatter and a string state, as BRUTAL's categories do.
        static bool Send(ILogger target, MelLogLevel level)
        {
            bool isEnabled = target.IsEnabled(level);
            target.Log(level, default, "dropped", null, static (state, _) => state);
            return isEnabled;
        }
    }

    [Fact]
    public void SetTarget_RacingCreateLogger_RebindsEveryLogger()
    {
        (Logger first, _) = NewLogger(EngineLogLevel.Trace);
        (Logger last, _) = NewLogger(EngineLogLevel.Trace);
        using (first)
        using (last)
        {
            using BrutalLoggerProvider provider = new();
            const int Count = 1000;
            var created = new ILogger[Count];
            ConcurrentQueue<Exception> failures = new();
            using Barrier start = new(2);
            int creating = 1;
            Thread creator = new(() => Run(() =>
            {
                for (int i = 0; i < Count; i++)
                {
                    created[i] = provider.CreateLogger("Sdl");
                }

                Volatile.Write(ref creating, 0);
            }));

            // Retargets for as long as loggers are being created, so every creation overlaps a rebinding pass.
            Thread retargeter = new(() => Run(() =>
            {
                for (int i = 0; Volatile.Read(ref creating) != 0; i++)
                {
                    provider.SetTarget(i % 2 == 0 ? first : null);
                }
            }));

            creator.Start();
            retargeter.Start();
            Assert.True(creator.Join(TimeSpan.FromSeconds(30)), "The creating thread didn't finish within 30 s.");
            Assert.True(retargeter.Join(TimeSpan.FromSeconds(30)), "The retargeting thread didn't finish within 30 s.");
            Assert.Empty(failures);

            // A logger the race lost from the provider's list keeps its old binding through both calls.
            provider.SetTarget(last);
            Assert.All(created, logger => Assert.True(logger.IsEnabled(MelLogLevel.Error)));
            provider.SetTarget(null);
            Assert.All(created, logger => Assert.False(logger.IsEnabled(MelLogLevel.Error)));

            // Catches everything, failed asserts included, so an exception can't escape the thread and end the host.
            void Run(Action action)
            {
                try
                {
                    Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
                    action();
                }
                catch (Exception exception)
                {
                    failures.Enqueue(exception);
                    Volatile.Write(ref creating, 0);
                }
            }
        }
    }

    [Theory]
    [InlineData(MelLogLevel.None)]
    [InlineData((MelLogLevel)7)]
    [InlineData((MelLogLevel)(-1))]
    public void NeverEnabledLevel_ForwardsNothing(MelLogLevel level)
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");
            int formatted = 0;

            Assert.False(forwarder.IsEnabled(level));
            forwarder.Log(level, default, "never", null, (state, _) => { formatted++; return state; });

            Assert.Equal(0, formatted);
            Assert.Empty(Records(logger, sink));
        }
    }

    [Fact]
    public void IsEnabled_FollowsEngineCategoryLevel()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            logger.SetLevel(logger.CreateCategory("Brutal.Sdl"), EngineLogLevel.Warning);
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");
            int formatted = 0;

            Assert.False(forwarder.IsEnabled(MelLogLevel.Information));
            Assert.True(forwarder.IsEnabled(MelLogLevel.Warning));
            forwarder.Log(MelLogLevel.Information, default, "dropped", null, (state, _) => { formatted++; return state; });
            Send(forwarder, MelLogLevel.Warning, "kept");

            Assert.Equal(0, formatted);
            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal((EngineLogLevel.Warning, "kept"), (record.Level, record.Message));
        }
    }

    [Fact]
    public void Log_WithException_AppendsExceptionText()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            InvalidOperationException exception = new("scripted failure");

            Send(provider.CreateLogger("Sdl"), MelLogLevel.Error, "callback failed", exception);

            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal("callback failed" + Environment.NewLine + exception, record.Message);
        }
    }

    [Fact]
    public void Log_NullFormatter_Throws()
    {
        using BrutalLoggerProvider provider = new();
        ILogger forwarder = provider.CreateLogger("Sdl");

        ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(() => forwarder.Log(MelLogLevel.Error, default, "state", null, null!));
        Assert.Equal("formatter", thrown.ParamName);
    }

    [Fact]
    public void CreateLogger_NullName_Throws()
    {
        using BrutalLoggerProvider provider = new();

        ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(() => provider.CreateLogger(null!));
        Assert.Equal("categoryName", thrown.ParamName);
    }

    [Fact]
    public void NoTarget_ForwardsNothing_UntilSetTargetBindsExistingLoggers()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            ILogger forwarder = provider.CreateLogger("Sdl");
            int formatted = 0;

            Assert.False(forwarder.IsEnabled(MelLogLevel.Critical));
            forwarder.Log(MelLogLevel.Critical, default, "unbound", null, (state, _) => { formatted++; return state; });
            provider.SetTarget(logger);
            Send(forwarder, MelLogLevel.Critical, "bound");

            Assert.Equal(0, formatted);
            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal((EngineLogLevel.Critical, "bound"), (record.Level, record.Message));
        }
    }

    [Fact]
    public void SetTarget_RepointsEveryLogger_AndNullUnbindsThem()
    {
        (Logger first, MemoryLogSink firstSink) = NewLogger(EngineLogLevel.Trace);
        (Logger second, MemoryLogSink secondSink) = NewLogger(EngineLogLevel.Trace);
        using (first)
        using (second)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(first);
            ILogger sdl = provider.CreateLogger("Sdl");
            ILogger vulkan = provider.CreateLogger("Vulkan");
            Send(sdl, MelLogLevel.Error, "to first");

            provider.SetTarget(second);
            Send(sdl, MelLogLevel.Error, "sdl to second");
            Send(vulkan, MelLogLevel.Error, "vulkan to second");
            provider.SetTarget(null);

            Assert.False(sdl.IsEnabled(MelLogLevel.Error));
            Assert.False(vulkan.IsEnabled(MelLogLevel.Error));
            Send(sdl, MelLogLevel.Error, "after unbind");
            Assert.Equal([("Brutal.Sdl", "to first")], Records(first, firstSink).Select(r => (r.Category, r.Message)));
            Assert.Equal([("Brutal.Sdl", "sdl to second"), ("Brutal.Vulkan", "vulkan to second")], Records(second, secondSink).Select(r => (r.Category, r.Message)));
        }
    }

    [Fact]
    public void CreateLogger_AfterSetTarget_BindsToCurrentTarget()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);

            Send(provider.CreateLogger("Late"), MelLogLevel.Warning, "late category");

            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal(("Brutal.Late", "late category"), (record.Category, record.Message));
        }
    }

    [Fact]
    public void SetTarget_DisposedLogger_ForwardsNothing()
    {
        (Logger logger, _) = NewLogger(EngineLogLevel.Trace);
        logger.Dispose();
        using BrutalLoggerProvider provider = new();
        ILogger before = provider.CreateLogger("Sdl");

        provider.SetTarget(logger);
        ILogger after = provider.CreateLogger("Vulkan");

        Assert.False(before.IsEnabled(MelLogLevel.Error));
        Assert.False(after.IsEnabled(MelLogLevel.Error));
        Send(after, MelLogLevel.Error, "dropped");
    }

    [Fact]
    public void CreateLogger_FullEngineLogger_ForwardsNothingToThatCategory()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            ILogger known = provider.CreateLogger("Sdl");
            provider.SetTarget(logger);
            for (int i = 1; i < 1024; i++)
            {
                _ = logger.CreateCategory($"Filler{i}");
            }

            ILogger refused = provider.CreateLogger("Vulkan");

            Assert.False(refused.IsEnabled(MelLogLevel.Error));
            Send(refused, MelLogLevel.Error, "dropped");
            Send(known, MelLogLevel.Error, "kept");
            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal(("Brutal.Sdl", "kept"), (record.Category, record.Message));
        }
    }

    [Fact]
    public void BeginScope_ReturnsNull()
    {
        using BrutalLoggerProvider provider = new();

        Assert.Null(provider.CreateLogger("Sdl").BeginScope("scope"));
    }

    [Fact]
    public void Dispose_KeepsForwarding()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);
            ILogger forwarder = provider.CreateLogger("Sdl");

            provider.Dispose();
            Send(forwarder, MelLogLevel.Error, "still forwarded");

            Assert.Single(Records(logger, sink));
        }
    }

    [Theory]
    [InlineData("Sdl", "Brutal.Sdl")]
    [InlineData("Vulkan", "Brutal.Vulkan")]
    [InlineData("", "Brutal.")]
    [InlineData("Az09._-", "Brutal.Az09._-")]
    [InlineData("a b/c:\u00e9", "Brutal.a_b_c__")]
    [InlineData("_x\u0000", "Brutal._x_")]
    [InlineData("123456789012345678901234567890123456789012345678901234567", "Brutal.123456789012345678901234567890123456789012345678901234567")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678", "Brutal.123456789012345678901234567890123456789012345678901234567")]
    [InlineData("12345678901234567890123456789012345678901234567890123456789012345678901234567890", "Brutal.123456789012345678901234567890123456789012345678901234567")]
    public void EngineCategoryName_Table(string brutalCategory, string expected)
    {
        (Logger logger, _) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            string name = BrutalLoggerProvider.EngineCategoryName(brutalCategory);

            Assert.Equal(expected, name);
            Assert.Equal(expected, logger.CreateCategory(name).Name);
        }
    }

    [Fact]
    public void CreateLogger_NameTheEngineRejects_ForwardsUnderCleanedName()
    {
        (Logger logger, MemoryLogSink sink) = NewLogger(EngineLogLevel.Trace);
        using (logger)
        {
            using BrutalLoggerProvider provider = new();
            provider.SetTarget(logger);

            Send(provider.CreateLogger("Sdl Audio"), MelLogLevel.Warning, "cleaned");

            Record record = Assert.Single(Records(logger, sink));
            Assert.Equal(("Brutal.Sdl_Audio", "cleaned"), (record.Category, record.Message));
        }
    }

    // ILogger.Log itself, as BRUTAL's categories call it through the logger factory; the text is the state.
    private static void Send(ILogger logger, MelLogLevel level, string text, Exception? exception = null) =>
        logger.Log(level, default, text, exception, static (state, _) => state);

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
        return [.. records.Take(count).Select(r => new Record(r.Level, r.Category, Encoding.UTF8.GetString(r.Message.Span), r.CallerFilePath))];
    }

    private readonly record struct Record(EngineLogLevel Level, string Category, string Message, string CallerFile);
}
