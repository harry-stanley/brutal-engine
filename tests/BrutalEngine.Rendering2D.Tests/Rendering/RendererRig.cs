using System;
using System.Collections.Generic;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Tests.Planning;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>
/// A 2D renderer on a device over the fake backend: the shared set-up of the renderer's tests. Disposing the rig disposes
/// the renderer and the device and checks both allocators, and the device's objects, for leaks.
/// </summary>
internal sealed class RendererRig : IDisposable
{
    private readonly Logger _logger;
    private Renderer2D? _renderer;

    /// <summary>Makes the device. The renderer comes with the first read of <see cref="Renderer"/>.</summary>
    /// <param name="pushConstantBytes">The push-constant limit the device reports.</param>
    public RendererRig(int pushConstantBytes = 128)
    {
        GraphicsCapabilities defaults = FakeBackendScript.DefaultCapabilities;
        Script = new FakeBackendScript
        {
            Capabilities = defaults with { Limits = defaults.Limits with { MaxPushConstantBytes = pushConstantBytes } },
        };
        Backend = new FakeGraphicsBackend(Script);
        _logger = new Logger(new LoggerOptions { Sinks = [new ListSink(Log)], MinimumLevel = LogLevel.Trace });
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = _logger, Allocator = DeviceMemory }).Value;
        Options = new Renderer2DOptions
        {
            Device = Device,
            Logger = _logger,
            Allocator = RendererMemory,
            MaxInstancesPerFrame = 1_000,
        };
    }

    public FakeBackendScript Script { get; }

    public FakeGraphicsBackend Backend { get; }

    public GraphicsDevice Device { get; }

    /// <summary>What <see cref="Renderer"/> is created from: the rig's device, logger and allocator, and 1,000 sprites.</summary>
    public Renderer2DOptions Options { get; }

    /// <summary>The renderer, created on the first read.</summary>
    public Renderer2D Renderer => _renderer ??= Renderer2D.Create(Options).Value;

    public TrackingAllocator DeviceMemory { get; } = new(new HeapAllocator(), "device");

    /// <summary>The renderer's allocator, which can fail a chosen allocation.</summary>
    public PlanningAllocator RendererMemory { get; } = new();

    /// <summary>Every line logged so far.</summary>
    public List<(LogLevel Level, string Category, string Message)> Log { get; } = [];

    /// <summary>Loses the device as a driver would: opening its next frame fails.</summary>
    public void LoseDevice()
    {
        Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss"));
        _ = Device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, Device.SubmitFrame(commands));
    }

    public void Dispose()
    {
        try
        {
            _renderer?.Dispose();
            Device.ThrowIfLeaks();
            Device.Dispose();
            RendererMemory.ThrowIfLeaks();
            DeviceMemory.ThrowIfLeaks();
        }
        finally
        {
            _logger.Dispose();
        }
    }

    private sealed class ListSink(List<(LogLevel Level, string Category, string Message)> entries) : ILogSink
    {
        public void Write(scoped in LogEntry entry) =>
            entries.Add((entry.Level, entry.Category, Encoding.UTF8.GetString(entry.Message)));

        public void Flush()
        {
        }
    }
}
