using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Runtime.Internal.Logging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Logging;

public sealed class DeferredFileLogSinkTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void BootLines_ReachFileOnceInOrder()
    {
        using TempFolder folder = new();
        List<string> lines = Run(folder, tailEntries: 16, boot: 3, later: 2);

        // Every boot line once, oldest first, before the first line logged after attaching; no dropped-count line.
        Assert.Equal(["[Boot] boot 1", "[Boot] boot 2", "[Boot] boot 3", "[Boot] later 1", "[Boot] later 2"], lines);
    }

    [Fact]
    public void OverfullTail_WritesDroppedLine()
    {
        using TempFolder folder = new();
        List<string> lines = Run(folder, tailEntries: 2, boot: 5, later: 1);

        // The tail kept boot 4 and 5 and had overwritten three: the count comes first, then what the tail held.
        Assert.Equal(["[Runtime] 3 earlier boot entries didn't fit in the memory tail", "[Boot] boot 4", "[Boot] boot 5", "[Boot] later 1"], lines);
        Assert.Contains(" WARN [Runtime] 3 earlier", File.ReadAllText(Path.Join(folder.Path, "engine.log")), StringComparison.Ordinal);
    }

    [Fact]
    public void Attach_ExactlyFullTail_WritesNoDroppedLine()
    {
        using TempFolder folder = new();
        List<string> lines = Run(folder, tailEntries: 2, boot: 2, later: 0);

        Assert.Equal(["[Boot] boot 1", "[Boot] boot 2"], lines);
    }

    [Fact]
    public void Lifecycle_ForwardsOwnsAndRefusesMisuse()
    {
        using TempFolder folder = new();
        MemoryLogSink tail = new(4, 1024);
        DeferredFileLogSink sink = new();
        Assert.Null(sink.File);
        Assert.Null(sink.Fault);
        sink.Flush(); // nothing attached: does nothing

        RotatingFileLogSink file = new(new RotatingFileLogSinkOptions { Directory = folder.Path });
        sink.Attach(file, tail, _now);
        Assert.Same(file, sink.File);
        Assert.Throws<InvalidOperationException>(() => sink.Attach(file, tail, _now));

        sink.Dispose();
        sink.Dispose();

        // The file sink is disposed with it; the deferred sink refuses later use.
        Assert.True(sink.IsDisposed);
        Assert.Throws<ObjectDisposedException>(file.Flush);
        Assert.Throws<ObjectDisposedException>(sink.Flush);
        Assert.Throws<ObjectDisposedException>(() => sink.Write(new LogEntry { Level = LogLevel.Information }));
        Assert.Throws<ObjectDisposedException>(() => sink.Attach(file, tail, _now));
    }

    [Fact]
    public void Fault_IsTheFileSinks()
    {
        using TempFolder folder = new();
        string blocker = Path.Join(folder.Path, "logs");
        File.WriteAllText(blocker, "");
        using DeferredFileLogSink sink = new();

        // A directory under an existing file can't be created, on any OS: the file sink starts faulted.
        RotatingFileLogSink file = new(new RotatingFileLogSinkOptions { Directory = Path.Join(blocker, "inner") });
        sink.Attach(file, new MemoryLogSink(4, 1024), _now);

        Assert.NotNull(sink.Fault);
        Assert.Equal(file.Fault, sink.Fault);
    }

    // Logs boot lines into a logger over a tail and the deferred sink, attaches a file in the folder, logs later lines,
    // then disposes everything and returns the file's lines.
    private static List<string> Run(TempFolder folder, int tailEntries, int boot, int later)
    {
        MemoryLogSink tail = new(tailEntries, 4096);
        DeferredFileLogSink sink = new();
        using (Logger logger = new(new LoggerOptions { MinimumLevel = LogLevel.Trace, Sinks = [tail, sink] }))
        {
            LogCategory log = logger.CreateCategory("Boot");
            for (int i = 1; i <= boot; i++)
            {
                log.Information($"boot {i}");
            }

            sink.Attach(new RotatingFileLogSink(new RotatingFileLogSinkOptions { Directory = folder.Path }), tail, _now);
            for (int i = 1; i <= later; i++)
            {
                log.Information($"later {i}");
            }
        }

        sink.Dispose();
        return TempFolder.ReadLog(Path.Join(folder.Path, "engine.log"));
    }
}
