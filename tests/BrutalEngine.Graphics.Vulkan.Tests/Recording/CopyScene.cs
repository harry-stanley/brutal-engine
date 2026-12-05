using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Buffers and textures for copy round trips on one device, made through the backend's own factories, two frame slots,
/// and the raw commands a test records around the recorder's copies: layout transitions over a texture's every
/// subresource, transfer barriers, clears, and tightly packed <c>vkCmdCopyBufferToImage</c>/<c>vkCmdCopyImageToBuffer</c>
/// (the Vulkan 1.0 commands, so the copies under test never check themselves). <see cref="Run"/> records a frame and
/// waits for it.
/// </summary>
internal sealed unsafe class CopyScene : IDisposable
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);

    private readonly Gpu _gpu;
    private readonly List<ulong> _buffers = [];
    private readonly List<ulong> _textures = [];

    public CopyScene(Gpu gpu)
    {
        _gpu = gpu;
        Buffers = new BufferFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Textures = new TextureFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Slots = Created(FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate));
    }

    public BufferFactory Buffers { get; }

    public TextureFactory Textures { get; }

    public FrameSlots Slots { get; }

    public RecorderContext Context => new(new BackendObjectTable(), Textures.Table, new(), Buffers.Table, new(), new(), new());

    /// <summary>
    /// Byte <paramref name="i"/> of the test pattern: a multiplicative hash, so no row pitch or texel size repeats it.
    /// </summary>
    public static byte Pattern(int i) => (byte)(((uint)i * 2654435761u) >> 24);

    /// <summary>
    /// A mapped buffer: <see cref="BackendMemory.HostUpload"/> holds the pattern, <see cref="BackendMemory.HostReadback"/>
    /// 0xEE in every byte.
    /// </summary>
    public BackendBuffer Buffer(int size, BackendMemory memory)
    {
        bool upload = memory == BackendMemory.HostUpload;
        BackendBuffer buffer = Created(Buffers.Create(new BufferDescription { Size = size, Usage = upload ? BufferUsage.CopySource : BufferUsage.CopyDestination }, memory));
        _buffers.Add(buffer.Id);
        Span<byte> bytes = Bytes(buffer, size);
        for (int i = 0; i < size; i++)
        {
            bytes[i] = upload ? Pattern(i) : (byte)0xEE;
        }

        return buffer;
    }

    /// <summary>A square texture both copies may read and write.</summary>
    public ulong Texture(TextureFormat format, int size, int mips = 1, int layers = 1)
    {
        ulong id = Created(Textures.Create(new TextureDescription { Format = format, Width = size, Height = size, MipLevels = mips, ArrayLayers = layers, Usage = TextureUsage.CopySource | TextureUsage.CopyDestination }));
        _textures.Add(id);
        return id;
    }

    public static Span<byte> Bytes(BackendBuffer buffer, int size) => new((void*)buffer.MappedPointer, size);

    /// <summary>Records a frame in slot 0: the caller's commands, then transfer writes to host reads; submits it and waits.</summary>
    public void Run(Action<VkCommandBuffer> record)
    {
        Assert.True(Slots.Wait(0, _timeout).IsSuccess && Slots.Begin(0).IsSuccess);
        Result<CommandBuffer> commands = Slots.BeginRecording(0);
        Assert.True(commands.IsSuccess, commands.ToString());
        record(commands.Value.Handle);
        Barrier(commands.Value.Handle, host: true);
        Assert.True(Slots.Submit(0, [], []).IsSuccess);
        Assert.True(Slots.Wait(0, _timeout).IsSuccess);
    }

    /// <summary>Earlier transfers before later ones, or with <paramref name="host"/> before host reads.</summary>
    public void Barrier(VkCommandBuffer commands, bool host = false)
    {
        VkMemoryBarrier2 barrier = new()
        {
            SrcStageMask = VkPipelineStageFlags2.AllTransferBit,
            SrcAccessMask = VkAccessFlags2.TransferWriteBit,
            DstStageMask = host ? VkPipelineStageFlags2.HostBit : VkPipelineStageFlags2.AllTransferBit,
            DstAccessMask = host ? VkAccessFlags2.HostReadBit : VkAccessFlags2.TransferReadBit | VkAccessFlags2.TransferWriteBit,
        };
        VkDependencyInfo dependency = new() { MemoryBarrierCount = 1, MemoryBarriers = &barrier };

        // Sound: the barrier and the dependency are stack locals; the command copies them.
        _gpu.Core.Device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
    }

    /// <summary>Moves a texture's every subresource between layouts, after earlier transfers and before later ones.</summary>
    public void Layout(VkCommandBuffer commands, ulong texture, VkImageLayout from, VkImageLayout to)
    {
        TextureFactory.Entry entry = Entry(texture);
        VkImageMemoryBarrier2 barrier = new()
        {
            SrcStageMask = VkPipelineStageFlags2.AllTransferBit,
            SrcAccessMask = VkAccessFlags2.TransferWriteBit,
            DstStageMask = VkPipelineStageFlags2.AllTransferBit,
            DstAccessMask = VkAccessFlags2.TransferReadBit | VkAccessFlags2.TransferWriteBit,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
            Image = entry.Image,
            SubresourceRange = new VkImageSubresourceRange { AspectMask = AspectOf(entry), LevelCount = entry.Description.MipLevels, LayerCount = entry.Description.ArrayLayers },
        };
        VkDependencyInfo dependency = new() { ImageMemoryBarrierCount = 1, ImageMemoryBarriers = &barrier };

        // Sound: the barrier and the dependency are stack locals; the command copies them.
        _gpu.Core.Device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
    }

    /// <summary>Clears a color texture's every subresource to zero, in <c>TRANSFER_DST_OPTIMAL</c>.</summary>
    public void ClearRaw(VkCommandBuffer commands, ulong texture)
    {
        TextureFactory.Entry entry = Entry(texture);
        VkClearColorValue zero = default;
        VkImageSubresourceRange range = new() { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = entry.Description.MipLevels, LayerCount = entry.Description.ArrayLayers };

        // Sound: the value and the range are stack locals; the command copies them.
        _gpu.Core.Device.PInvoke.vkCmdClearColorImage.Invoke(commands, entry.Image, VkImageLayout.TransferDstOptimal, &zero, 1, &range);
    }

    /// <summary>Copies a buffer's first bytes, tightly packed, into every layer of a mip level, in <c>TRANSFER_DST_OPTIMAL</c>.</summary>
    public void UploadRaw(VkCommandBuffer commands, ulong buffer, ulong texture, int mip = 0)
    {
        TextureFactory.Entry entry = Entry(texture);
        VkBufferImageCopy region = Tight(entry, mip, 0);

        // Sound: the region is a stack local; the command copies it.
        _gpu.Core.Device.PInvoke.vkCmdCopyBufferToImage.Invoke(commands, BufferHandle(buffer), entry.Image, VkImageLayout.TransferDstOptimal, 1, &region);
    }

    /// <summary>Copies every layer of a mip level, in <c>TRANSFER_SRC_OPTIMAL</c>, tightly packed into a buffer at an offset.</summary>
    public void ReadRaw(VkCommandBuffer commands, ulong texture, ulong buffer, int offset = 0, int mip = 0)
    {
        TextureFactory.Entry entry = Entry(texture);
        VkBufferImageCopy region = Tight(entry, mip, offset);

        // Sound: the region is a stack local; the command copies it.
        _gpu.Core.Device.PInvoke.vkCmdCopyImageToBuffer.Invoke(commands, entry.Image, VkImageLayout.TransferSrcOptimal, BufferHandle(buffer), 1, &region);
    }

    public void Dispose()
    {
        Assert.True(Slots.WaitIdle(_timeout).IsSuccess);
        Slots.Dispose();
        Assert.True(_textures.TrueForAll(Textures.Destroy) && _buffers.TrueForAll(Buffers.Destroy));
    }

    private static VkImageAspectFlags AspectOf(in TextureFactory.Entry entry) =>
        entry.Description.Format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit;

    private static VkBufferImageCopy Tight(in TextureFactory.Entry entry, int mip, int offset) => new()
    {
        BufferOffset = new Brutal.ByteSize64((ulong)offset),
        ImageSubresource = new VkImageSubresourceLayers { AspectMask = AspectOf(entry), MipLevel = mip, LayerCount = entry.Description.ArrayLayers },
        ImageExtent = new VkExtent3D { Width = entry.Description.Width >> mip, Height = entry.Description.Height >> mip, Depth = 1 },
    };

    private TextureFactory.Entry Entry(ulong texture) => Textures.Table.TryGet(texture, out TextureFactory.Entry entry) ? entry : throw new InvalidOperationException();

    private VkBuffer BufferHandle(ulong id) => Buffers.Table.TryGet(id, out BufferFactory.Entry entry) ? entry.Buffer : throw new InvalidOperationException();

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
