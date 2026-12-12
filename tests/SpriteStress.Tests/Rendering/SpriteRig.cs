using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using BrutalEngine.World.Transforms;
using SpriteStress.Components;
using SpriteStress.Rendering;
using Xunit;

namespace SpriteStress.Tests.Rendering;

/// <summary>
/// A sprite renderer on a device over the fake backend, with a world of its own, driven one device frame at a time:
/// <c>Extract</c>, then <c>Record</c> into a 320x200 target, as the host calls them. Every allocator is tracked; disposing
/// the rig releases the renderer and checks the device, the world and the allocators for leaks.
/// </summary>
internal sealed class SpriteRig : IDisposable
{
    /// <summary>The view: deliberately not the target's default size, so the projection shows which one it used.</summary>
    public static readonly SceneBounds View = new(320f, 200f);

    private readonly Dictionary<TextureFormat, TextureHandle> _targets = [];
    private readonly Logger _logger;

    /// <summary>Makes the device, the world and the renderer, and initialises the renderer unless told not to.</summary>
    /// <param name="capacity">The renderer's capacity.</param>
    /// <param name="ringBytes">The device's upload ring per frame; the smallest allowed by default, so the instances overflow it.</param>
    /// <param name="recordPlans">Whether the fake keeps each frame's plan (allocates, so off for allocation rows).</param>
    /// <param name="initialize">Whether to initialise the renderer.</param>
    public SpriteRig(int capacity, long ringBytes = 64 * 1024, bool recordPlans = true, bool initialize = true)
    {
        _logger = new Logger(new LoggerOptions { Sinks = [new ListSink(Log)], MinimumLevel = LogLevel.Trace });
        Script = new FakeBackendScript { RecordPlans = recordPlans, RecordCalls = recordPlans };
        Backend = new FakeGraphicsBackend(Script);
        DeviceMemory = new RecordingAllocator(DeviceTracking);
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = _logger, Allocator = DeviceMemory, UploadRingBytesPerFrame = ringBytes }).Value;
        World = new EcsWorld(new WorldOptions { Allocator = WorldMemory });
        Renderer = new SpriteRenderer(capacity);
        if (initialize)
        {
            Result initialized = Initialize();
            Assert.True(initialized.IsSuccess, initialized.ToString());
        }
    }

    public FakeBackendScript Script { get; }

    public FakeGraphicsBackend Backend { get; }

    public TrackingAllocator DeviceTracking { get; } = new(new HeapAllocator(), "device");

    public RecordingAllocator DeviceMemory { get; }

    public TrackingAllocator WorldMemory { get; } = new(new HeapAllocator(), "world");

    public TrackingAllocator RendererMemory { get; } = new(new HeapAllocator(), "renderer");

    public GraphicsDevice Device { get; }

    public EcsWorld World { get; }

    public SpriteRenderer Renderer { get; }

    /// <summary>Every line logged, as level and message.</summary>
    public List<(LogLevel Level, string Message)> Log { get; } = [];

    /// <summary>Initialises the renderer with the rig's device, world, allocator, view and a log category.</summary>
    public Result Initialize() => Renderer.Initialize(Device, World, new SlackAllocator(RendererMemory), View, _logger.CreateCategory(SpriteRenderer.ModuleName));

    /// <summary>
    /// Spawns <paramref name="count"/> sprites with distinct, non-trivial matrices and tints; with <paramref name="moving"/>
    /// they get a velocity too, so they land in another archetype.
    /// </summary>
    public void Spawn(int count, bool moving = false, int seed = 0)
    {
        for (int i = 0; i < count; i++)
        {
            float k = seed + i;
            WorldTransform2D transform = new() { Matrix = new Matrix3x2(1f + (k * 0.001f), k * 0.002f, -k * 0.003f, 2f - (k * 0.004f), 10f + k, 20f + (k * 0.5f)) };
            SpriteTint tint = new() { Rgba = unchecked((uint)(0x9E3779B9 * (k + 1))) };
            _ = moving ? World.Spawn(transform, tint, new Velocity2D { Value = Vector2.One }) : World.Spawn(transform, tint);
        }
    }

    /// <summary>The world's sprites, in the order a query over both components yields them, as instances.</summary>
    public SpriteInstance[] Expected()
    {
        List<SpriteInstance> instances = [];
        using Query query = World.Query().Read<WorldTransform2D>().Read<SpriteTint>().Build();
        foreach (ChunkView chunk in query)
        {
            ReadOnlySpan<WorldTransform2D> transforms = chunk.Read<WorldTransform2D>();
            ReadOnlySpan<SpriteTint> tints = chunk.Read<SpriteTint>();
            for (int i = 0; i < transforms.Length; i++)
            {
                instances.Add(new SpriteInstance(transforms[i].Matrix, tints[i].Rgba));
            }
        }

        return [.. instances];
    }

    /// <summary>The swapchain image a frame of this format would acquire: a 320x200 colour target's default view.</summary>
    public SwapchainImage Image(TextureFormat format)
    {
        if (!_targets.TryGetValue(format, out TextureHandle texture))
        {
            texture = Device.CreateTexture(new TextureDescription { Format = format, Width = 320, Height = 200, Usage = TextureUsage.ColorTarget }).Value;
            _targets.Add(format, texture);
        }

        return new SwapchainImage(texture, Device.GetDefaultView(texture), 320, 200, format);
    }

    /// <summary>
    /// One device frame: <c>Extract</c>, then <c>Record</c> with a target of the format and status, then submit. Returns the
    /// plan's commands and copies of the host blocks the frame allocated (the transient overflow block among them).
    /// </summary>
    public Frame Run(TextureFormat format = TextureFormat.Bgra8UnormSrgb, AcquireStatus status = AcquireStatus.Acquired)
    {
        SwapchainImage image = Image(format);
        int blocks = DeviceMemory.Blocks.Count;
        Assert.Equal(FrameStatus.Ready, Device.BeginFrame(out CommandList commands));
        try
        {
            Renderer.Extract(default);
            Renderer.Record(default, commands, new RenderTarget(status, image));
        }
        finally
        {
            _ = Device.SubmitFrame(commands);
        }

        byte[][] fresh = [.. DeviceMemory.Blocks.Skip(blocks).Select(Copy)];
        return new Frame(Decode(Backend.LastDevice!.Plans[^1]), fresh);
    }

    /// <summary>
    /// Loses the device as a driver would (its next frame's open fails with <see cref="ErrorKind.Unavailable"/>), then
    /// recovers it. The rig's targets went with the old device.
    /// </summary>
    public void LoseAndRecover()
    {
        LoseDevice();
        Result recovered = Device.Recover();
        Assert.True(recovered.IsSuccess, recovered.ToString());
    }

    /// <summary>
    /// Loses the device as a driver would, without recovering it; the rig forgets its targets, which go with the old
    /// device (so <see cref="Dispose"/> doesn't destroy them).
    /// </summary>
    public void LoseDevice()
    {
        Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
        _ = Device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, Device.SubmitFrame(commands));
        _targets.Clear();
    }

    /// <summary>The commands of the last plan the fake executed, with no new blocks.</summary>
    public Frame LastFrame() => new(Decode(Backend.LastDevice!.Plans[^1]), []);

    public void Dispose()
    {
        try
        {
            Renderer.Release();
            foreach (TextureHandle texture in _targets.Values)
            {
                Device.Destroy(texture);
            }

            Device.ThrowIfLeaks();
            Device.Dispose();
            World.Dispose();
            DeviceTracking.ThrowIfLeaks();
            RendererMemory.ThrowIfLeaks();
            WorldMemory.ThrowIfLeaks();
        }
        finally
        {
            _logger.Dispose();
        }
    }

    private static unsafe byte[] Copy((nint Pointer, long Size) block) => new ReadOnlySpan<byte>((void*)block.Pointer, (int)block.Size).ToArray();

    /// <summary>A plan's commands, decoded.</summary>
    public static Command[] Decode(RecordedPlan plan)
    {
        List<Command> commands = [];
        for (var reader = new CommandReader(plan.Commands); reader.MoveNext();)
        {
            object? payload = reader.Kind switch
            {
                CommandKind.BeginRenderPass => reader.Payload<BeginRenderPassCommand>(),
                CommandKind.SetPipeline => reader.Payload<SetPipelineCommand>(),
                CommandKind.SetBindGroup => reader.Payload<SetBindGroupCommand>(),
                CommandKind.SetVertexBuffer => reader.Payload<SetVertexBufferCommand>(),
                CommandKind.PushConstants => reader.Payload<PushConstantsCommand>(),
                CommandKind.Draw => reader.Payload<DrawCommand>().Arguments,
                _ => null,
            };
            byte[] bytes = reader.Kind == CommandKind.PushConstants ? reader.Trailing<byte>().ToArray() : [];
            AttachmentCommand[] attachments = reader.Kind == CommandKind.BeginRenderPass ? reader.Trailing<AttachmentCommand>().ToArray() : [];
            commands.Add(new Command(reader.Kind, payload, bytes, attachments));
        }

        return [.. commands];
    }

    /// <summary>One recorded command: its kind, its payload (or the value it carries), and its trailing part.</summary>
    internal sealed record Command(CommandKind Kind, object? Payload, byte[] Bytes, AttachmentCommand[] Attachments);

    /// <summary>A frame's commands and the host blocks allocated during it.</summary>
    internal sealed record Frame(Command[] Commands, byte[][] NewBlocks)
    {
        public Command[] Of(CommandKind kind) => [.. Commands.Where(c => c.Kind == kind)];

        public T Single<T>(CommandKind kind) => (T)Assert.Single(Of(kind)).Payload!;
    }

    /// <summary>An allocator that keeps the address and size of every live block it hands out.</summary>
    internal sealed unsafe class RecordingAllocator(INativeAllocator inner) : INativeAllocator
    {
        public List<(nint Pointer, long Size)> Blocks { get; } = [];

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0)
        {
            void* block = inner.Allocate(byteCount, alignment, callerFile, callerLine);
            Blocks.Add(((nint)block, (long)byteCount));
            return block;
        }

        public void Free(void* memory)
        {
            _ = Blocks.RemoveAll(block => block.Pointer == (nint)memory);
            inner.Free(memory);
        }
    }

    /// <summary>
    /// Hands out each block with 4 KiB of slack after it, so a mutant that writes past the staging memory fails a row's
    /// assertions instead of corrupting the heap and crashing the test host.
    /// </summary>
    private sealed unsafe class SlackAllocator(INativeAllocator inner) : INativeAllocator
    {
        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            inner.Allocate(byteCount + 4096, alignment, callerFile, callerLine);

        public void Free(void* memory) => inner.Free(memory);
    }

    /// <summary>A log sink into a list of levels and messages; locked, because a validation layer may log on its own thread.</summary>
    internal sealed class ListSink(List<(LogLevel Level, string Message)> entries) : ILogSink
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
