using System;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;

namespace BrutalEngine.Aot.Smoke;

/// <summary>
/// The full device through <see cref="GraphicsDevice"/> on the engine's Vulkan backend (docs/design/graphics-vulkan.md
/// section 14): a validated device with no window, three frames that each clear a texture to their own color and copy it
/// into their own part of a readback buffer, then the pixels and the device's validation counters. Run under the JIT and
/// as a NativeAOT executable, it proves the front end, the frame planner and the backend's recording, submission and
/// readback paths in both.
/// </summary>
/// <remarks>
/// Takes no options. Needs a loader, a Vulkan 1.3 driver and the Khronos validation layer. The device picks its adapter
/// itself (<see cref="AdapterSelection.Auto"/>); the scenario prints which one.
/// </remarks>
internal static class GraphicsDeviceScenario
{
    /// <summary>The scenario's name on the command line.</summary>
    public const string Name = "graphics-device";

    // The category the backend logs the validation layer's messages under.
    private const string ValidationCategory = "Graphics.Validation";

    private const int Size = 16;
    private const int BytesPerRow = TextureBufferCopy.RowPitchAlignment;
    private const int FrameBytes = BytesPerRow * Size;

    // Exact in UNORM8 (multiples of 1/255 that round-trip): one color per frame.
    private static readonly (ColorValue Clear, byte R, byte G, byte B)[] _frames =
    [
        (new ColorValue(1f, 0f, 0f, 1f), 255, 0, 0),
        (new ColorValue(0f, 0.2f, 0.4f, 1f), 0, 51, 102),
        (new ColorValue(0.6f, 0.8f, 1f, 1f), 153, 204, 255),
    ];

    /// <summary>Runs the scenario.</summary>
    /// <returns>
    /// <see cref="ExitCode.Pass"/>; <see cref="ExitCode.PixelMismatch"/> for a wrong pixel;
    /// <see cref="ExitCode.ValidationMessages"/> when validation reported an error or a warning, while rendering or
    /// during the device's teardown; or <see cref="ExitCode.SetupFailure"/>, also for any other log record at
    /// <see cref="LogLevel.Warning"/> or above (a backend leak report, say) or a log record the sink had to drop.
    /// </returns>
    public static ExitCode Run()
    {
        MemoryLogSink sink = new(64, 16384);
        ExitCode result;
        using (Logger logger = new(new LoggerOptions { Sinks = [sink] }))
        {
            result = RunDevice(logger);
        }

        // Read after the logger is disposed, so the device's teardown messages are in.
        var records = new MemoryLogRecord[sink.CapacityEntries];
        byte[] messages = new byte[sink.CapacityBytes];
        int count = sink.CopyTo(records, messages);
        int validation = 0;
        int warnings = 0;
        for (int i = 0; i < count; i++)
        {
            Console.WriteLine($"log: {records[i].Level} {records[i].Category}: {Encoding.UTF8.GetString(records[i].Message.Span)}");
            if (records[i].Level >= LogLevel.Warning)
            {
                validation += records[i].Category == ValidationCategory ? 1 : 0;
                warnings += records[i].Category == ValidationCategory ? 0 : 1;
            }
        }

        if (sink.DroppedCount != 0)
        {
            Console.WriteLine($"The log sink dropped {sink.DroppedCount} records, which may have been warnings.");
        }

        Console.WriteLine($"Log: {validation} validation messages, {warnings} other warnings or errors.");
        return validation != 0 ? ExitCode.ValidationMessages
            : result == ExitCode.Pass && (warnings != 0 || sink.DroppedCount != 0) ? ExitCode.SetupFailure
            : result;
    }

    private static ExitCode RunDevice(Logger logger)
    {
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
        if (!backend.TryGetValue(out VulkanBackend? vulkan))
        {
            Console.WriteLine($"VulkanBackend.Create failed: {backend.Error}");
            return ExitCode.SetupFailure;
        }

        TrackingAllocator allocator = new(new HeapAllocator(), Name);
        Result<GraphicsDevice> created = GraphicsDevice.Create(vulkan, new GraphicsDeviceOptions { Logger = logger, Allocator = allocator, Validation = true, ApplicationName = Name });
        if (!created.TryGetValue(out GraphicsDevice? device))
        {
            Console.WriteLine($"GraphicsDevice.Create failed: {created.Error}");
            return ExitCode.SetupFailure;
        }

        ExitCode result;
        GraphicsStatistics statistics;
        try
        {
            Console.WriteLine($"Adapter: {device.Adapter.Name} ({device.Adapter.Driver})");
            result = Render(device);
            statistics = device.Statistics;
        }
        finally
        {
            device.Dispose();
        }

        allocator.ThrowIfLeaks();
        Console.WriteLine(statistics.ToString());
        return statistics.ValidationErrors != 0 || statistics.ValidationWarnings != 0 ? ExitCode.ValidationMessages : result;
    }

    private static ExitCode Render(GraphicsDevice device)
    {
        TextureHandle target = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = Size, Height = Size, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "smoke target" }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = FrameBytes * _frames.Length, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "smoke readback" }).Value;
        try
        {
            for (int frame = 0; frame < _frames.Length; frame++)
            {
                if (device.BeginFrame(out CommandList commands) != FrameStatus.Ready)
                {
                    _ = device.SubmitFrame(commands);
                    Console.WriteLine($"Frame {frame}: the device was lost.");
                    return ExitCode.SetupFailure;
                }

                RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store, _frames[frame].Clear)] });
                pass.End();
                commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, Size, Size), Buffer = readback, BufferOffset = frame * FrameBytes, BytesPerRow = BytesPerRow });
                if (device.SubmitFrame(commands) != FrameStatus.Ready)
                {
                    Console.WriteLine($"Frame {frame}: the device was lost at submit.");
                    return ExitCode.SetupFailure;
                }
            }

            Result idle = device.WaitIdle();
            byte[] pixels = new byte[FrameBytes * _frames.Length];
            if (idle.IsFailure || !device.TryReadBuffer(readback, 0, pixels))
            {
                Console.WriteLine($"The readback isn't available: {idle}.");
                return ExitCode.SetupFailure;
            }

            return CheckPixels(pixels);
        }
        finally
        {
            device.Destroy(readback);
            device.Destroy(target);
        }
    }

    private static ExitCode CheckPixels(byte[] pixels)
    {
        for (int frame = 0; frame < _frames.Length; frame++)
        {
            (_, byte r, byte g, byte b) = _frames[frame];
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    int offset = (frame * FrameBytes) + (y * BytesPerRow) + (x * 4);
                    if (pixels[offset] != r || pixels[offset + 1] != g || pixels[offset + 2] != b || pixels[offset + 3] != 255)
                    {
                        Console.WriteLine($"Frame {frame}, pixel ({x}, {y}): {pixels[offset]} {pixels[offset + 1]} {pixels[offset + 2]} {pixels[offset + 3]}, expected {r} {g} {b} 255.");
                        return ExitCode.PixelMismatch;
                    }
                }
            }
        }

        Console.WriteLine($"Pixels: {_frames.Length} frames of {Size}x{Size} match.");
        return ExitCode.Pass;
    }
}
