using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Rendering2D.Tests.Planning;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Rendering2D.Tests.Rendering;

/// <summary>
/// A 2D renderer on a device over the fake backend: the shared set-up of the renderer's tests. Disposing the rig disposes
/// its renderers and the device and checks both allocators, and the device's objects, for leaks.
/// </summary>
internal sealed class RendererRig : IDisposable
{
    private readonly Logger _logger;
    private readonly FakePlatform _platform = new(new FakePlatformOptions { Headless = HeadlessMode.None });
    private readonly List<Renderer2D> _renderers = [];
    private readonly List<FramePacket2D> _packets = [];
    private readonly List<TextureHandle> _textures = [];
    private readonly List<SwapchainHandle> _swapchains = [];
    private readonly Dictionary<SwapchainHandle, FakePlatformWindow> _windows = [];
    private Renderer2D? _renderer;

    /// <summary>Makes the device. The renderer comes with the first read of <see cref="Renderer"/>.</summary>
    /// <param name="pushConstantBytes">The push-constant limit the device reports.</param>
    /// <param name="uploadRingBytes">What a frame has for instances before the device makes another buffer.</param>
    public RendererRig(int pushConstantBytes = 128, long uploadRingBytes = 8 << 20)
    {
        GraphicsCapabilities defaults = FakeBackendScript.DefaultCapabilities;
        Script = new FakeBackendScript
        {
            Capabilities = defaults with { Limits = defaults.Limits with { MaxPushConstantBytes = pushConstantBytes } },
            RecordPlans = true,
        };
        Backend = new FakeGraphicsBackend(Script);
        Recorder = new RecordingBackend(Backend);
        _logger = new Logger(new LoggerOptions { Sinks = [new ListSink(Log)], MinimumLevel = LogLevel.Trace });
        Device = GraphicsDevice.Create(Recorder, new GraphicsDeviceOptions { Logger = _logger, Allocator = DeviceMemory, CompatibleWindow = NewWindow(320, 200), UploadRingBytesPerFrame = uploadRingBytes }).Value;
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

    /// <summary>What <see cref="Device"/> asks <see cref="Backend"/> to make.</summary>
    public RecordingBackend Recorder { get; }

    public GraphicsDevice Device { get; }

    /// <summary>What <see cref="Renderer"/> is created from: the rig's device, logger and allocator, and 1,000 sprites.</summary>
    public Renderer2DOptions Options { get; set; }

    /// <summary>The renderer, created on the first read.</summary>
    public Renderer2D Renderer => _renderer ??= Create(Options).Value;

    public TrackingAllocator DeviceMemory { get; } = new(new HeapAllocator(), "device");

    /// <summary>The renderer's allocator, which can fail a chosen allocation.</summary>
    public PlanningAllocator RendererMemory { get; } = new();

    /// <summary>Every line logged so far.</summary>
    public List<(LogLevel Level, string Category, string Message)> Log { get; } = [];

    /// <summary>
    /// Creates a renderer that the rig disposes, if the row hasn't: a row that fails while one is alive then reports its
    /// own failure, not a leak.
    /// </summary>
    public Result<Renderer2D> Create(Renderer2DOptions options)
    {
        Result<Renderer2D> created = Renderer2D.Create(options);
        if (created.TryGetValue(out Renderer2D? renderer))
        {
            _renderers.Add(renderer);
        }

        return created;
    }

    /// <summary>The swapchains whose images a frame acquires: every one made, in creation order, unless a row removes it.</summary>
    public List<SwapchainHandle> Swapchains { get; } = [];

    /// <summary>Makes a swapchain with a window of its own; the rig destroys it.</summary>
    public SwapchainHandle NewSwapchain(int width = 320, int height = 200, SwapchainFormat format = SwapchainFormat.Srgb)
    {
        FakePlatformWindow window = NewWindow(width, height);
        SwapchainHandle swapchain = Device.CreateSwapchain(window, new SwapchainOptions { Format = format }).Value;
        _windows.Add(swapchain, window);
        Swapchains.Add(swapchain);
        _swapchains.Add(swapchain);
        return swapchain;
    }

    /// <summary>What the last <see cref="Record"/> gave the renderer.</summary>
    public SwapchainFrame2D[] Images { get; private set; } = [];

    /// <summary>Makes a texture that the rig destroys, as an image with its default view.</summary>
    public SwapchainImage NewTexture(TextureUsage usage = TextureUsage.Sampled, int width = 4, int height = 4)
    {
        const TextureFormat Format = TextureFormat.Bgra8UnormSrgb;
        TextureHandle texture = Device.CreateTexture(new TextureDescription { Format = Format, Width = width, Height = height, Usage = usage }).Value;
        _textures.Add(texture);
        return new SwapchainImage(texture, Device.GetDefaultView(texture), width, height, Format);
    }

    /// <summary>Resizes a swapchain's window. The swapchain follows when a frame acquires its next image, not before.</summary>
    public void Resize(SwapchainHandle swapchain, int width, int height) => _windows[swapchain].ChangePixelSize(new WindowSize(width, height));

    /// <summary>Destroys the swapchains, as a host that closes its windows.</summary>
    public void DestroySwapchains()
    {
        _swapchains.ForEach(Device.Destroy);
        _swapchains.Clear();
    }

    /// <summary>Destroys the textures, which makes their views stale.</summary>
    public void DestroyTextures()
    {
        _textures.ForEach(Device.Destroy);
        _textures.Clear();
    }

    /// <summary>Makes a packet that the rig disposes.</summary>
    public FramePacket2D NewPacket(params ReadOnlySpan<Sprite2D> sprites)
    {
        FramePacket2D packet = new(new FramePacket2DOptions { Name = "World" });
        _packets.Add(packet);
        sprites.CopyTo(packet.Append(sprites.Length));
        return packet;
    }

    /// <summary>Makes a batch with room for two instances more than it gets. The renderer disposes it, if the row doesn't.</summary>
    public RetainedBatch2D NewBatch(params ReadOnlySpan<Sprite2D> instances)
    {
        RetainedBatch2D batch = Renderer.CreateRetainedBatch(new RetainedBatch2DOptions { Capacity = instances.Length + 2, DebugName = "Rig" }).Value;
        batch.SetInstances(instances);
        return batch;
    }

    /// <summary>A view of a whole target, at one pixel per unit from the origin.</summary>
    public static RenderView2D View(SwapchainHandle swapchain, FramePacket2D packet) =>
        new() { Camera = Camera2D.Default, Target = RenderTarget2D.Swapchain(swapchain), Packet = packet };

    /// <summary>A sprite of 10 by 10 units with its left top at (x, 0).</summary>
    public static Sprite2D At(float x, TextureViewHandle texture) => new()
    {
        Transform = Matrix3x2.CreateTranslation(x, 0f),
        Quad = new Rect2D(0f, 0f, 10f, 10f),
        Uv = new Rect2D(0f, 0f, 1f, 1f),
        Texture = texture,
        Color = 0xFFFFFFFF,
    };

    /// <summary>Prepares the views and records them into a frame with an image of every swapchain.</summary>
    public RecordedFrame Draw(params ReadOnlySpan<RenderView2D> views)
    {
        Renderer.Prepare(views);
        return Record();
    }

    /// <summary>
    /// One frame of the device: it acquires an image of every swapchain, records what is prepared and submits, after an
    /// exception too. The device refuses the submit, which fails the row, if a pass is still open.
    /// </summary>
    /// <param name="images">What to record into; <see langword="null"/> for the swapchains' images.</param>
    public RecordedFrame Record(SwapchainFrame2D[]? images = null)
    {
        _ = Device.BeginFrame(out CommandList commands);
        Result result;
        try
        {
            Images = images ?? [.. Swapchains.Select(swapchain => new SwapchainFrame2D(swapchain, Acquire(commands, swapchain)))];
            result = Renderer.Record(commands, Images);
        }
        finally
        {
            _ = Device.SubmitFrame(commands);
        }

        (RecordedUpload[] uploads, RecordedPass[] passes) = Device.IsLost ? ([], []) : Last();
        return new RecordedFrame(result, uploads, passes);
    }

    /// <summary>The passes of the last frame that the device ran.</summary>
    public RecordedPass[] LastPasses() => Last().Passes;

    private (RecordedUpload[] Uploads, RecordedPass[] Passes) Last() => RecordedFrame.Decode(Backend.LastDevice!.Plans[^1], Recorder);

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
            _renderers.ForEach(renderer => renderer.Dispose());
            _packets.ForEach(packet => packet.Dispose());
            DestroyTextures();
            DestroySwapchains();
            Device.ThrowIfLeaks();
            Device.Dispose();
            RendererMemory.ThrowIfLeaks();
            DeviceMemory.ThrowIfLeaks();
        }
        finally
        {
            _logger.Dispose();
            _platform.Dispose();
        }
    }

    private FakePlatformWindow NewWindow(int width, int height)
    {
        _ = _platform.CreateWindow(new WindowOptions { ContentSize = new WindowSize(width, height) }).Value;
        return _platform.Windows[^1];
    }

    private static SwapchainImage Acquire(CommandList commands, SwapchainHandle swapchain)
    {
        _ = commands.AcquireSwapchainImage(swapchain, out SwapchainImage image);
        return image;
    }

    internal sealed class ListSink(List<(LogLevel Level, string Category, string Message)> entries) : ILogSink
    {
        public void Write(scoped in LogEntry entry) =>
            entries.Add((entry.Level, entry.Category, Encoding.UTF8.GetString(entry.Message)));

        public void Flush()
        {
        }
    }
}
