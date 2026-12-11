using System;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Pipelines;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Everything a frame needs to draw the cooked triangle shaders into a 64 by 64 <see cref="TextureFormat.Rgba8Unorm"/>
/// target on one device, made through the backend's own factories: the target and its view (its texture handle recorded
/// in a front-end handle table), a pipeline with one vertex buffer (a float2 position and a float4 color, 24 bytes),
/// a vertex buffer whose vertices start at <see cref="VertexOffset"/> after zero bytes (so binding it at offset 0 draws
/// nothing visible), a 16-bit index buffer whose indices start at <see cref="IndexOffset"/>, a readback buffer and two
/// frame slots. <see cref="Render"/> records a frame around a caller's commands and reads the target back.
/// </summary>
/// <remarks>
/// Vertices 0 to 2 are a red triangle in the left half, apex up; 3 to 5 a green one in the right half; the indices are
/// 3, 4, 5. In clip space y is up (the backend flips every viewport), so the apexes are near the top of the image.
/// </remarks>
internal sealed unsafe class TriangleScene : IDisposable
{
    public const int Size = 64;
    public const int VertexOffset = 96;
    public const int IndexOffset = 8;
    public const uint Red = 0xFF0000FF;
    public const uint Green = 0xFF00FF00;

    /// <summary>The clear color: bytes 0, 51, 102, 255 in the target, exact in UNORM8.</summary>
    public static readonly ColorValue ClearColor = new(0f, 0.2f, 0.4f, 1f);

    public const uint Clear = 0xFF663300;

    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);
    private static readonly float[] _vertices =
    [
        -0.9f, -0.9f, 1, 0, 0, 1, -0.1f, -0.9f, 1, 0, 0, 1, -0.5f, 0.9f, 1, 0, 0, 1,
        0.1f, -0.9f, 0, 1, 0, 1, 0.9f, -0.9f, 0, 1, 0, 1, 0.5f, 0.9f, 0, 1, 0, 1,
    ];

    private readonly Gpu _gpu;
    private readonly RealPipelines _real;
    private readonly GraphicsPipelineFactory _pipelines;
    private readonly ulong _target;
    private readonly ulong _silent;
    private readonly BackendBuffer _readback;
    private readonly FrameSlots _slots;

    public TriangleScene(Gpu gpu)
    {
        _gpu = gpu;
        Buffers = new BufferFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Textures = new TextureFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Views = new ViewFactory(gpu.Core, gpu.Gate);
        _real = new RealPipelines(gpu.Core, gpu.Gate);
        _pipelines = _real.GraphicsFactory();
        _target = Created(Textures.Create(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = Size, Height = Size, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource, DebugName = "triangle target" }));
        Handle handle = new(1, 1);
        GraphicsInternals.SetEntry(Objects, BackendObjectKind.Texture, handle, _target);
        Assert.True(Textures.Table.TryGet(_target, out TextureFactory.Entry target));
        Target = target.Image;
        View = Created(Views.Create(new TextureViewDescription { Texture = GraphicsInternals.NewTextureHandle(handle) }, target, _target));
        Pipeline = Created(_pipelines.Create(Description, _real.GraphicsObjects));
        _silent = Created(_pipelines.Create(Description with { ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, null, ColorWriteMask.None) }, DebugName = "silent triangle" }, _real.GraphicsObjects));
        _readback = Created(Buffers.Create(new BufferDescription { Size = Size * Size * 4, Usage = BufferUsage.CopyDestination }, BackendMemory.HostReadback));
        BackendBuffer vertices = Created(Buffers.Create(new BufferDescription { Size = VertexOffset + (_vertices.Length * 4), Usage = BufferUsage.Vertex }, BackendMemory.HostUpload));
        new Span<byte>((void*)vertices.MappedPointer, VertexOffset).Clear();
        MemoryMarshal.AsBytes(_vertices.AsSpan()).CopyTo(new Span<byte>((void*)(vertices.MappedPointer + VertexOffset), _vertices.Length * 4));
        VertexBuffer = vertices.Id;
        BackendBuffer indices = Created(Buffers.Create(new BufferDescription { Size = IndexOffset + 6, Usage = BufferUsage.Index }, BackendMemory.HostUpload));
        ushort[] values = [0, 0, 0, 0, 3, 4, 5];
        MemoryMarshal.AsBytes(values.AsSpan()).CopyTo(new Span<byte>((void*)indices.MappedPointer, 14));
        IndexBuffer = indices.Id;
        _slots = Created(FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate));
    }

    /// <summary>The triangle pipeline: one vertex buffer, a triangle list, no culling, one target without blending.</summary>
    public static GraphicsPipelineDescription Description => new()
    {
        Layout = default,
        Vertex = new ShaderStage(default, "main"),
        Fragment = new ShaderStage(default, "main"),
        VertexBuffers = new VertexBufferLayout[] { new(24, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x4, 8) }) },
        Topology = PrimitiveTopology.TriangleList,
        ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, null) },
        DebugName = "triangle",
    };

    public BackendObjectTable Objects { get; } = new();

    public BufferFactory Buffers { get; }

    public TextureFactory Textures { get; }

    public ViewFactory Views { get; }

    public FrameSlots Slots => _slots;

    public ObjectTable<PipelineCache.Entry> GraphicsPipelines => _pipelines.Table;

    public RecorderContext Context => new(Objects, Textures.Table, Views.Table, Buffers.Table, GraphicsPipelines, new ObjectTable<PipelineCache.Entry>(), new ObjectTable<PersistentPools.PooledSet>());

    public VkImage Target { get; }

    public ulong View { get; }

    public ulong Pipeline { get; }

    public ulong VertexBuffer { get; }

    public ulong IndexBuffer { get; }

    public VkPipeline PipelineHandle => GraphicsPipelines.TryGet(Pipeline, out PipelineCache.Entry entry) ? entry.Pipeline : throw new InvalidOperationException();

    public VkBuffer BufferHandle(ulong id) => Buffers.Table.TryGet(id, out BufferFactory.Entry entry) ? entry.Buffer : throw new InvalidOperationException();

    /// <summary>The attachment a pass clears to <see cref="ClearColor"/> and stores.</summary>
    public AttachmentCommand Attachment => new() { View = View, Load = LoadOp.Clear, Store = StoreOp.Store, ClearColor = ClearColor };

    /// <summary>
    /// Records a frame in slot 0: the target to <c>COLOR_ATTACHMENT_OPTIMAL</c> (contents discarded), the caller's commands,
    /// then a copy of the target into the readback buffer; submits it, waits, and returns the pixels (RGBA, one per uint).
    /// </summary>
    public uint[] Render(Action<VkCommandBuffer> record)
    {
        Assert.True(_slots.Wait(0, _timeout).IsSuccess && _slots.Begin(0).IsSuccess);
        Result<CommandBuffer> commands = _slots.BeginRecording(0);
        Assert.True(commands.IsSuccess, commands.ToString());
        VkCommandBuffer handle = commands.Value.Handle;
        Device device = _gpu.Core.Device;
        PrepareTarget(handle);
        record(handle);
        Barrier(device, handle, VkImageLayout.ColorAttachmentOptimal, VkImageLayout.TransferSrcOptimal, VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentWriteBit, VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit);
        VkBufferImageCopy region = new()
        {
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
            ImageExtent = new VkExtent3D { Width = Size, Height = Size, Depth = 1 },
        };
        VkMemoryBarrier2 host = new() { SrcStageMask = VkPipelineStageFlags2.CopyBit, SrcAccessMask = VkAccessFlags2.TransferWriteBit, DstStageMask = VkPipelineStageFlags2.HostBit, DstAccessMask = VkAccessFlags2.HostReadBit };
        VkDependencyInfo dependency = new() { MemoryBarrierCount = 1, MemoryBarriers = &host };

        // Sound: the region and the barrier are stack locals; the commands copy what they read.
        device.PInvoke.vkCmdCopyImageToBuffer.Invoke(handle, Target, VkImageLayout.TransferSrcOptimal, BufferHandle(_readback.Id), 1, &region);
        device.PInvoke.vkCmdPipelineBarrier2.Invoke(handle, &dependency);
        Assert.True(_slots.Submit(0, [], []).IsSuccess);
        Assert.True(_slots.Wait(0, _timeout).IsSuccess);
        return new ReadOnlySpan<uint>((void*)_readback.MappedPointer, Size * Size).ToArray();
    }

    /// <summary>
    /// Records the target's move to <c>COLOR_ATTACHMENT_OPTIMAL</c>, its contents discarded, after any earlier frame's
    /// attachment writes.
    /// </summary>
    public void PrepareTarget(VkCommandBuffer commands) =>
        Barrier(_gpu.Core.Device, commands, VkImageLayout.Undefined, VkImageLayout.ColorAttachmentOptimal, VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentWriteBit, VkPipelineStageFlags2.ColorAttachmentOutputBit, VkAccessFlags2.ColorAttachmentWriteBit);

    /// <summary>
    /// Binds, with a raw command, a pipeline like <see cref="Pipeline"/> that writes no color: a draw after it that the
    /// recorder's pipeline record didn't rebind leaves the target as it was, where a draw with no pipeline at all would
    /// crash the driver instead of failing a check.
    /// </summary>
    public void BindSilentRaw(VkCommandBuffer commands)
    {
        Assert.True(GraphicsPipelines.TryGet(_silent, out PipelineCache.Entry silent));
        _gpu.Core.Device.PInvoke.vkCmdBindPipeline.Invoke(commands, VkPipelineBindPoint.Graphics, silent.Pipeline);
    }

    /// <summary>Records the triangle draw with raw commands: the pipeline, the vertex buffer at its vertices, three vertices.</summary>
    public void DrawRaw(VkCommandBuffer commands)
    {
        Device device = _gpu.Core.Device;
        VkBuffer buffer = BufferHandle(VertexBuffer);
        ByteSize64 offset = new(VertexOffset);

        // Sound: the buffer and offset are locals; the command copies them.
        device.PInvoke.vkCmdBindPipeline.Invoke(commands, VkPipelineBindPoint.Graphics, PipelineHandle);
        device.PInvoke.vkCmdBindVertexBuffers.Invoke(commands, 0, 1, &buffer, &offset);
        device.PInvoke.vkCmdDraw.Invoke(commands, 3, 1, 0, 0);
    }

    public static uint Pixel(uint[] pixels, int x, int y) => pixels[(y * Size) + x];

    public void Dispose()
    {
        Assert.True(_slots.WaitIdle(_timeout).IsSuccess);
        _slots.Dispose();
        Assert.True(_pipelines.Destroy(Pipeline) && _pipelines.Destroy(_silent) && Views.Destroy(View) && Textures.Destroy(_target));
        Assert.True(Buffers.Destroy(VertexBuffer) && Buffers.Destroy(IndexBuffer) && Buffers.Destroy(_readback.Id));
        _real.Dispose();
    }

    private void Barrier(Device device, VkCommandBuffer commands, VkImageLayout from, VkImageLayout to, VkPipelineStageFlags2 srcStage, VkAccessFlags2 srcAccess, VkPipelineStageFlags2 dstStage, VkAccessFlags2 dstAccess)
    {
        VkImageMemoryBarrier2 barrier = new()
        {
            SrcStageMask = srcStage,
            SrcAccessMask = srcAccess,
            DstStageMask = dstStage,
            DstAccessMask = dstAccess,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            Image = Target,
            SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
        };
        VkDependencyInfo dependency = new() { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };

        // Sound: the barrier and the dependency are stack locals; the command copies them.
        device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
