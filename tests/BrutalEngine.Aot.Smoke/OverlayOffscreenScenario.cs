using System;
using System.Drawing;
using System.IO;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform;
using BrutalEngine.Platform.Sdl3;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;

namespace BrutalEngine.Aot.Smoke;

/// <summary>
/// The debug overlay's deterministic frame (docs/design/debug-overlay.md section 8, "NativeAOT (O2d)"): one overlay
/// drawn into an offscreen <see cref="TextureFormat.Bgra8UnormSrgb"/> target on a validated device, read back and
/// compared with the GPU tests' golden image. Run as a NativeAOT executable, it proves ImGui's <c>LibraryImport</c>
/// bindings, the overlay's installed <c>[UnmanagedCallersOnly]</c> callbacks and its embedded SPIR-V there.
/// </summary>
/// <remarks>
/// <para>
/// The inputs are a copy of the GPU tests' (tests/BrutalEngine.DebugOverlay.Tests/Gpu/GoldenFrame.cs, which this
/// harness can't reference): change both together. The platform is the real <see cref="SdlPlatform"/>, with SDL's
/// offscreen driver on Linux and a desktop window on Windows; the window must be 960 x 440 pixels at scale 1, as the
/// reference was drawn. The platform's events are pumped but not given to the overlay: a desktop cursor over the window
/// would hover panels and change the frame. The clipboard callbacks are installed but not called (nothing here copies
/// or pastes).
/// </para>
/// <para>
/// Takes no options. The device picks its adapter (<see cref="AdapterSelection.Auto"/>): a CPU adapter (lavapipe, which
/// drew the reference) is compared with <see cref="ImageDiff.Default"/>, any other with
/// <see cref="ImageDiff.RealGpu"/>. A mismatch writes expected, actual and diff images into
/// <c>golden-diffs/overlay-offscreen</c> next to the executable.
/// </para>
/// </remarks>
internal static class OverlayOffscreenScenario
{
    /// <summary>The scenario's name on the command line.</summary>
    public const string Name = "overlay-offscreen";

    private const string ValidationCategory = "Graphics.Validation";
    private const int Width = 960;
    private const int Height = 440;
    private const int Frames = 3;
    private const int Pitch = Width * 4;
    private static readonly TimeSpan _delta = TimeSpan.FromMilliseconds(16.5);

    // The stored clear colour (24, 40, 56): an sRGB target's clear value is linear, so these are the decoded values.
    private static readonly ColorValue _clear = new(Decode(24), Decode(40), Decode(56), 1);

    /// <summary>Runs the scenario.</summary>
    /// <returns>
    /// <see cref="ExitCode.Pass"/>; <see cref="ExitCode.PixelMismatch"/> when the frame doesn't match the reference;
    /// <see cref="ExitCode.ValidationMessages"/> when validation reported an error or a warning; or
    /// <see cref="ExitCode.SetupFailure"/>, also for a window of another size or scale and for any other log record at
    /// <see cref="LogLevel.Warning"/> or above.
    /// </returns>
    /// <remarks>
    /// The log's records at <see cref="LogLevel.Warning"/> or above are printed after the run, also when it throws, so the
    /// validation and driver messages that led to a setup failure come before the harness's <c>FAIL (setup)</c> line.
    /// </remarks>
    public static ExitCode Run()
    {
        MemoryLogSink sink = new(256, 65536);
        ExitCode result;
        (int Validation, int Warnings) logged;
        try
        {
            // Disposed before the records are read, so the device's teardown messages are in.
            using Logger logger = new(new LoggerOptions { Sinks = [sink] });
            result = RunPlatform(logger);
        }
        finally
        {
            logged = PrintWarnings(sink);
        }

        return logged.Validation != 0 ? ExitCode.ValidationMessages
            : result == ExitCode.Pass && (logged.Warnings != 0 || sink.DroppedCount != 0) ? ExitCode.SetupFailure
            : result;
    }

    // Prints every record at Warning or above, then a summary; returns the validation messages and the other warnings.
    private static (int Validation, int Warnings) PrintWarnings(MemoryLogSink sink)
    {
        var records = new MemoryLogRecord[sink.CapacityEntries];
        int count = sink.CopyTo(records, new byte[sink.CapacityBytes]);
        int validation = 0;
        int warnings = 0;
        for (int i = 0; i < count; i++)
        {
            if (records[i].Level >= LogLevel.Warning)
            {
                Console.WriteLine($"log: {records[i].Level} {records[i].Category}: {Encoding.UTF8.GetString(records[i].Message.Span)}");
                validation += records[i].Category == ValidationCategory ? 1 : 0;
                warnings += records[i].Category == ValidationCategory ? 0 : 1;
            }
        }

        Console.WriteLine($"Log: {validation} validation messages, {warnings} other warnings or errors, {sink.DroppedCount} dropped.");
        return (validation, warnings);
    }

    private static ExitCode RunPlatform(Logger logger)
    {
        var options = new PlatformOptions
        {
            Organization = "BrutalEngine",
            Application = "Aot.Smoke",
            Headless = OperatingSystem.IsWindows() ? HeadlessMode.None : HeadlessMode.Offscreen,
            Logger = logger,
        };
        using SdlPlatform platform = SdlPlatform.Create(options).Value;
        using IWindow window = platform.CreateWindow(new WindowOptions
        {
            Title = "overlay-offscreen",
            ContentSize = new WindowSize(Width, Height),
            Resizable = false,
            HighPixelDensity = false,
            Surface = WindowSurface.None,
        }).Value;
        _ = platform.PumpEvents();
        Console.WriteLine($"Platform: {platform.VideoDriver}; window {window.PixelSize}, scale {window.DisplayScale}");
        if (window.PixelSize != new WindowSize(Width, Height) || window.DisplayScale != 1f)
        {
            Console.WriteLine($"The reference was drawn in a {Width}x{Height} window at scale 1.");
            return ExitCode.SetupFailure;
        }

        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger });
        TrackingAllocator allocator = new(new HeapAllocator(), Name);
        GraphicsDevice device = GraphicsDevice.Create(backend.Value, new GraphicsDeviceOptions { Logger = logger, Allocator = allocator, Validation = true, ApplicationName = Name }).Value;
        ExitCode result;
        GraphicsStatistics statistics;
        try
        {
            Console.WriteLine($"Adapter: {device.Adapter.Name} ({device.Adapter.Type}, {device.Adapter.Driver})");
            byte[] pixels = Render(device, platform, window, logger);
            result = Compare(pixels, device.Adapter.Type == AdapterType.Cpu ? ImageDiff.Default : ImageDiff.RealGpu);
            device.ThrowIfLeaks();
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

    private static byte[] Render(GraphicsDevice device, SdlPlatform platform, IWindow window, Logger logger)
    {
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Bgra8UnormSrgb, Width = Width, Height = Height, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "overlay target" }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * Height, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "overlay readback" }).Value;
        try
        {
            var options = new OverlayOptions { Device = device, Platform = platform, Window = window, Logger = logger, StartVisible = true, ToggleKey = null, LogTail = LogTail() };
            using (Overlay overlay = Overlay.Create(options).Value)
            {
                var target = new OverlayTarget(device.GetDefaultView(texture), Width, Height, TextureFormat.Bgra8UnormSrgb);
                for (int frame = 0; frame < Frames; frame++)
                {
                    _ = platform.PumpEvents();
                    overlay.BeginFrame(new OverlayInput { Events = default, Delta = _delta });
                    Layout(overlay, device);
                    if (device.BeginFrame(out CommandList commands) != FrameStatus.Ready)
                    {
                        throw new InvalidOperationException($"Frame {frame}: the device was lost.");
                    }

                    commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(texture), LoadOp.Clear, StoreOp.Store, _clear)] }).End();
                    Result<OverlayRecordStats> recorded = overlay.Record(commands, target);
                    Console.WriteLine($"Frame {frame}: {recorded}");
                    if (frame == Frames - 1)
                    {
                        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(texture), Region = new TextureRegion(0, 0, Width, Height), Buffer = readback, BytesPerRow = Pitch });
                    }

                    if (device.SubmitFrame(commands) != FrameStatus.Ready || recorded.IsFailure)
                    {
                        throw new InvalidOperationException($"Frame {frame}: the submit or the overlay's Record failed.");
                    }
                }
            }

            byte[] pixels = new byte[Pitch * Height];
            if (device.WaitIdle().IsFailure || !device.TryReadBuffer(readback, 0, pixels))
            {
                throw new InvalidOperationException("The readback isn't available.");
            }

            // BGRA to RGBA, the reference's order.
            for (int i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 2]) = (pixels[i + 2], pixels[i]);
            }

            return pixels;
        }
        finally
        {
            device.Destroy(readback);
            device.Destroy(texture);
        }
    }

    // The same stats every frame: two fixed steps, three schedules and two GPU passes.
    private static void Layout(Overlay overlay, GraphicsDevice device)
    {
        OverlayScheduleTimings[] schedules =
        [
            new("FixedUpdate", 2, new SystemTiming[] { new("Physics", TimeSpan.FromMilliseconds(1.25)), new("Triggers", TimeSpan.FromMilliseconds(0.5)) }),
            new("Update", 1, new SystemTiming[] { new("Input", TimeSpan.FromMilliseconds(0.1)), new("Move", TimeSpan.FromMilliseconds(0.75)) }),
            new("PostUpdate", 1, new SystemTiming[] { new("Transforms", TimeSpan.FromMilliseconds(0.2)) }),
        ];
        PassTiming[] passes = [new(0, device.CreateDebugLabel("Sprites"), 1.25), new(1, device.CreateDebugLabel("DebugOverlay"), 0.5)];
        overlay.Layout(new OverlayStats { FixedSteps = 2, SpiralCount = 0, Schedules = schedules, GpuTimingAvailable = true, GpuFrameNumber = 42, GpuPasses = passes });
    }

    // Four lines, 250 ms apart from 2026-01-01 00:00:00 UTC, the last longer than the log panel is wide.
    private static MemoryLogSink LogTail()
    {
        var sink = new MemoryLogSink(64, 64 * 1024);
        var clock = new SteppedClock();
        using (var logger = new Logger(new LoggerOptions { Sinks = [sink], TimeProvider = clock }))
        {
            LogCategory game = logger.CreateCategory("Game");
            LogCategory assets = logger.CreateCategory("Assets");
            game.Information($"Level loaded: forest-02, 1204 entities");
            clock.Step();
            assets.Warning($"Texture ui/hud-frame.png is missing; drawing the fallback");
            clock.Step();
            game.Error($"Save slot 3 is unreadable");
            clock.Step();
            game.Information($"A line long enough to run past the right edge of the log panel, so the panel's clip rectangle cuts it off");
        }

        return sink;
    }

    private static ExitCode Compare(byte[] actual, ImageDiff tolerance)
    {
        using Stream stream = typeof(OverlayOffscreenScenario).Assembly.GetManifestResourceStream("Golden/frame-srgb.png")
            ?? throw new InvalidOperationException("The reference Golden/frame-srgb.png isn't embedded.");
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        byte[] reference = Png.Decode(memory.ToArray(), out Size size);
        ImageDiffResult result = tolerance.Compare(size, reference, actual);
        Console.WriteLine($"Golden frame-srgb.png: {result}");
        string? written = result.WriteImagesOnFailure(Name);
        if (written is not null)
        {
            Console.WriteLine($"Images written to {written}");
            return ExitCode.PixelMismatch;
        }

        return ExitCode.Pass;
    }

    // The exact sRGB transfer function, encoded byte to linear.
    private static float Decode(byte value)
    {
        double c = value / 255.0;
        return (float)(c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4));
    }

    // A clock that moves only by Step: 250 ms at a time from 2026-01-01 00:00:00 UTC, as the GPU tests' manual clock.
    private sealed class SteppedClock : TimeProvider
    {
        private static readonly DateTimeOffset _start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private int _steps;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => _start.AddMilliseconds(250.0 * _steps);

        public void Step() => _steps++;
    }
}
