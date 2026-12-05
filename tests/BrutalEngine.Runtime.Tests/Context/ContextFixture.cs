using System;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.Runtime.Tests.Modules;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Runtime.Tests.Context;

/// <summary>
/// Every service an <see cref="EngineContext"/> exposes, built over <see cref="FakePlatform"/>, and a context over them
/// created on the calling thread. One per test; <see cref="Dispose"/> disposes the services in the host's order.
/// </summary>
internal sealed class ContextFixture : IDisposable
{
    public ContextFixture(IWindow? window = null, GraphicsDevice? graphics = null, SwapchainHandle swapchain = default)
    {
        Logger = new Logger(new LoggerOptions { MinimumLevel = LogLevel.Trace, Sinks = [Log, LogTail] });
        Platform = new FakePlatform(new FakePlatformOptions());
        World = new EcsWorld(new WorldOptions());
        FrameClock = new FixedStepClock(new FrameLoopOptions(), Platform.Clock.TimestampFrequency, 0);
        Context = new EngineContext(Options, Logger, Platform, window, graphics, swapchain, World, Files, FrameClock, LogTail);
    }

    public EngineOptions Options { get; } = new() { Organization = "BrutalEngine", Application = "ContextTests" };

    public RecordingLogSink Log { get; } = new();

    public MemoryLogSink LogTail { get; } = new(64, 64 * 1024);

    public Logger Logger { get; }

    public FakePlatform Platform { get; }

    public EcsWorld World { get; }

    public VirtualFileSystem Files { get; } = new();

    public FixedStepClock FrameClock { get; }

    public EngineContext Context { get; }

    public void Dispose()
    {
        World.Dispose();
        Platform.Dispose();
        Logger.Dispose();
    }
}
