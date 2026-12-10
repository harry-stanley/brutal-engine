using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Gpu;

/// <summary>
/// For the Gpu-trait tests: a validated <see cref="GraphicsDevice"/> on the real Vulkan backend with no window (so no
/// surface), on a tracking allocator, logging into a list; <see cref="Render"/> draws offscreen and reads back.
/// </summary>
/// <remarks>
/// Made, used and disposed on the test's thread (the device checks its owner thread), so each row makes its own.
/// </remarks>
internal sealed class OffscreenDevice : IDisposable
{
    private readonly List<(LogLevel Level, string Message)> _entries = [];
    private readonly Logger _logger;
    private bool _disposed;

    public OffscreenDevice()
    {
        _logger = new Logger(new LoggerOptions { Sinks = [new ListSink(_entries)], MinimumLevel = LogLevel.Trace });
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = _logger });
        Assert.True(backend.IsSuccess, backend.ToString());
        Result<GraphicsDevice> device = GraphicsDevice.Create(backend.Value, new GraphicsDeviceOptions
        {
            Logger = _logger,
            Allocator = Allocator,
            Validation = true,
            ApplicationName = nameof(OffscreenDevice),
        });
        Assert.True(device.IsSuccess, device.ToString());
        Device = device.Value;
    }

    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), nameof(OffscreenDevice));

    public GraphicsDevice Device { get; }

    /// <summary>
    /// Makes a <c>ColorTarget | CopySource</c> texture, has <paramref name="record"/> record into its default view in one
    /// frame, copies it into a <see cref="MemoryIntent.Readback"/> buffer with rows 256-byte aligned, waits for the GPU and
    /// returns the texels tightly packed, 4 bytes each, in the format's byte order. Destroys the texture and the buffer.
    /// </summary>
    public byte[] Render(TextureFormat format, int width, int height, Func<CommandList, TextureViewHandle, Result> record)
    {
        int pitch = (width * 4 + TextureBufferCopy.RowPitchAlignment - 1) / TextureBufferCopy.RowPitchAlignment * TextureBufferCopy.RowPitchAlignment;
        TextureHandle target = Device.CreateTexture(new TextureDescription { Format = format, Width = width, Height = height, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "offscreen target" }).Value;
        BufferHandle readback = Device.CreateBuffer(new BufferDescription { Size = (long)pitch * height, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "offscreen readback" }).Value;
        Assert.Equal(FrameStatus.Ready, Device.BeginFrame(out CommandList commands));
        Result recorded = record(commands, Device.GetDefaultView(target));
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, width, height), Buffer = readback, BytesPerRow = pitch });
        Assert.Equal(FrameStatus.Ready, Device.SubmitFrame(commands));
        Assert.True(recorded.IsSuccess, recorded.ToString());
        Assert.True(Device.WaitIdle().IsSuccess);
        byte[] rows = new byte[pitch * height];
        Assert.True(Device.TryReadBuffer(readback, 0, rows));
        Device.Destroy(readback);
        Device.Destroy(target);
        byte[] texels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            rows.AsSpan(y * pitch, width * 4).CopyTo(texels.AsSpan(y * width * 4));
        }

        return texels;
    }

    /// <summary>
    /// Asserts zero validation errors and warnings and an empty leak report, disposes the device, then asserts the
    /// allocator holds nothing and nothing logged at Warning or above in the device's whole life (teardown included).
    /// </summary>
    public void AssertClean()
    {
        GraphicsStatistics statistics = Device.Statistics;
        Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, $"{statistics}\n{Warnings()}");
        Device.ThrowIfLeaks();
        Dispose();
        Allocator.ThrowIfLeaks();
        Assert.True(Warnings().Length == 0, Warnings());
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            Device.Dispose();
            _logger.Dispose();
        }
    }

    private string Warnings()
    {
        lock (_entries)
        {
            return string.Join('\n', _entries.Where(entry => entry.Level >= LogLevel.Warning).Select(entry => entry.Message));
        }
    }

    // The validation layer may report on a driver thread, so the list is locked.
    private sealed class ListSink(List<(LogLevel Level, string Message)> entries) : ILogSink
    {
        public void Write(scoped in LogEntry entry)
        {
            lock (entries)
            {
                entries.Add((entry.Level, Encoding.UTF8.GetString(entry.Message)));
            }
        }

        public void Flush()
        {
        }
    }
}
