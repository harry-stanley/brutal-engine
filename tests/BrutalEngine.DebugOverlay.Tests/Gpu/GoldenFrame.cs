using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.Core.Memory;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Gpu;

/// <summary>
/// The deterministic overlay frame of the GPU tests (docs/design/debug-overlay.md section 8, "GPU (O2d)"): both panels
/// over a cleared target, drawn by a new overlay from fixed inputs, read back as RGBA rows, top row first.
/// </summary>
/// <remarks>
/// <para>
/// The inputs: a <see cref="Width"/> x <see cref="Height"/> window at scale 1 with input focus; <see cref="Frames"/>
/// frames with no events and a <see cref="Delta"/> each, so ImGui's first-use frames, the font atlas's creation and its
/// glyph updates are all behind the frame that is read; the same stats every frame (<see cref="Layout"/>); and a log
/// tail of four lines written through a logger whose clock is a <see cref="ManualTimeProvider"/>, one longer than the
/// log panel is wide, so the panel's clip rectangle cuts it. No input reaches ImGui, so nothing is hovered.
/// </para>
/// <para>
/// The NativeAOT smoke harness's <c>overlay-offscreen</c> scenario
/// (tests/BrutalEngine.Aot.Smoke/OverlayOffscreenScenario.cs) draws the same frame and compares it with the same golden
/// image; it can't reference this project, so it holds a copy of these inputs. Change both together, then regenerate
/// the golden images (<see cref="OverlayGpuTests"/>).
/// </para>
/// </remarks>
internal static class GoldenFrame
{
    /// <summary>The window's width in pixels: room for both panels (the log panel ends at 940).</summary>
    public const int Width = 960;

    /// <summary>The window's height in pixels: room for the frame-timing panel (it ends at 430).</summary>
    public const int Height = 440;

    /// <summary>How many overlay frames are drawn; only the last is read back.</summary>
    public const int Frames = 3;

    /// <summary>Every frame's delta: 16.5 ms.</summary>
    public static readonly TimeSpan Delta = TimeSpan.FromMilliseconds(16.5);

    // The clock moves 250 ms between lines, from ManualTimeProvider.Start (2026-01-01 00:00:00 UTC).
    private static readonly TimeSpan _lineStep = TimeSpan.FromMilliseconds(250);

    /// <summary>Draws the frame on <paramref name="device"/> and reads it back.</summary>
    /// <param name="device">The device; owned by the calling thread.</param>
    /// <param name="platform">The overlay's platform.</param>
    /// <param name="window">The overlay's window: <see cref="Width"/> x <see cref="Height"/> pixels at scale 1.</param>
    /// <param name="logger">The overlay's own logger (not the log tail's).</param>
    /// <param name="allocator">The overlay's allocator.</param>
    /// <param name="target">The texture's format, the part of it the overlay is given, and its clear colour.</param>
    /// <returns>The whole texture's pixels, <see cref="Width"/> x <see cref="Height"/>, and the last frame's stats.</returns>
    public static (byte[] Pixels, OverlayRecordStats Stats) Render(
        GraphicsDevice device, IPlatform platform, IWindow window, Logger logger, INativeAllocator allocator, in GoldenTarget target)
    {
        TextureHandle texture = Created(device.CreateTexture(new TextureDescription
        {
            Format = target.Format,
            Width = Width,
            Height = Height,
            Usage = TextureUsage.ColorTarget | TextureUsage.CopySource,
            DebugName = "overlay golden target",
        }));
        BufferHandle readback = Created(device.CreateBuffer(new BufferDescription
        {
            Size = Pitch * Height,
            Usage = BufferUsage.CopyDestination,
            Memory = MemoryIntent.Readback,
            DebugName = "overlay golden readback",
        }));
        try
        {
            OverlayRecordStats stats = Draw(device, platform, window, logger, allocator, target, texture, readback);
            Assert.True(device.WaitIdle().IsSuccess, "WaitIdle failed.");
            byte[] read = new byte[Pitch * Height];
            Assert.True(device.TryReadBuffer(readback, 0, read), "TryReadBuffer returned false after WaitIdle.");
            return (ToRgba(read, target.Format), stats);
        }
        finally
        {
            device.Destroy(readback);
            device.Destroy(texture);
        }
    }

    /// <summary>The stats every frame lays out: two fixed steps, three schedules and two GPU passes.</summary>
    public static void Layout(Overlay overlay, GraphicsDevice device)
    {
        OverlayScheduleTimings[] schedules =
        [
            new("FixedUpdate", 2, new SystemTiming[] { new("Physics", TimeSpan.FromMilliseconds(1.25)), new("Triggers", TimeSpan.FromMilliseconds(0.5)) }),
            new("Update", 1, new SystemTiming[] { new("Input", TimeSpan.FromMilliseconds(0.1)), new("Move", TimeSpan.FromMilliseconds(0.75)) }),
            new("PostUpdate", 1, new SystemTiming[] { new("Transforms", TimeSpan.FromMilliseconds(0.2)) }),
        ];
        PassTiming[] passes = [new(0, device.CreateDebugLabel("Sprites"), 1.25), new(1, device.CreateDebugLabel("DebugOverlay"), 0.5)];
        overlay.Layout(new OverlayStats
        {
            FixedSteps = 2,
            SpiralCount = 0,
            Schedules = schedules,
            GpuTimingAvailable = true,
            GpuFrameNumber = 42,
            GpuPasses = passes,
        });
    }

    /// <summary>Writes the log tail's four lines, oldest first, through a logger with a manual clock.</summary>
    public static MemoryLogSink LogTail()
    {
        var sink = new MemoryLogSink(64, 64 * 1024);
        var clock = new ManualTimeProvider();
        using (var logger = new Logger(new LoggerOptions { Sinks = [sink], TimeProvider = clock }))
        {
            LogCategory game = logger.CreateCategory("Game");
            LogCategory assets = logger.CreateCategory("Assets");
            game.Information($"Level loaded: forest-02, 1204 entities");
            clock.Advance(_lineStep);
            assets.Warning($"Texture ui/hud-frame.png is missing; drawing the fallback");
            clock.Advance(_lineStep);
            game.Error($"Save slot 3 is unreadable");
            clock.Advance(_lineStep);
            game.Information($"A line long enough to run past the right edge of the log panel, so the panel's clip rectangle cuts it off");
        }

        return sink;
    }

    // The readback's bytes per row: Width x 4, a multiple of the copy's row pitch alignment (960 x 4 = 15 x 256).
    private const int Pitch = Width * 4;

    private static OverlayRecordStats Draw(
        GraphicsDevice device, IPlatform platform, IWindow window, Logger logger, INativeAllocator allocator, in GoldenTarget target, TextureHandle texture, BufferHandle readback)
    {
        OverlayOptions options = new()
        {
            Device = device,
            Platform = platform,
            Window = window,
            Logger = logger,
            StartVisible = true,
            ToggleKey = null,
            LogTail = LogTail(),
        };
        using Overlay overlay = Created(Overlay.Create(options, new ImGuiNative(), allocator));
        var view = new OverlayTarget(device.GetDefaultView(texture), target.Width, target.Height, target.Format);
        OverlayRecordStats stats = default;
        for (int frame = 0; frame < Frames; frame++)
        {
            overlay.BeginFrame(new OverlayInput { Events = default, Delta = Delta });
            Layout(overlay, device);
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            RenderPassEncoder clear = commands.BeginRenderPass(new RenderPassDescription
            {
                ColorAttachments = [new ColorAttachment(device.GetDefaultView(texture), LoadOp.Clear, StoreOp.Store, target.ClearValue)],
            });
            clear.End();
            stats = Created(overlay.Record(commands, view));
            if (frame == Frames - 1)
            {
                commands.CopyTextureToBuffer(new TextureBufferCopy
                {
                    Texture = new TextureLocation(texture),
                    Region = new TextureRegion(0, 0, Width, Height),
                    Buffer = readback,
                    BytesPerRow = Pitch,
                });
            }

            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        return stats;
    }

    // Tightly packed rows already (the pitch is the row's size); BGRA formats swap to RGBA.
    private static byte[] ToRgba(byte[] read, TextureFormat format)
    {
        if (format is TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb)
        {
            for (int i = 0; i < read.Length; i += 4)
            {
                (read[i], read[i + 2]) = (read[i + 2], read[i]);
            }
        }

        return read;
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
