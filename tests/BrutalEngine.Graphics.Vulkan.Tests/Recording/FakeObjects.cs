using Brutal.VulkanApi;
using Brutal.VulkanApi.Vma;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Made-up device tables for the recorder's rules over the recording seam: textures with made-up images, views with
/// made-up handles (from 0x5000), the front end's handle table mapping each view's texture handle to its texture's id,
/// and buffers, pipelines (each with a made-up layout) and bind groups with the made-up handles their callers give.
/// </summary>
internal sealed class FakeObjects
{
    private uint _nextHandle = 1;
    private nint _nextView = 0x5000;

    public BackendObjectTable Objects { get; } = new();

    public ObjectTable<TextureFactory.Entry> Textures { get; } = new();

    public ObjectTable<ViewFactory.Entry> Views { get; } = new();

    public ObjectTable<BufferFactory.Entry> Buffers { get; } = new();

    public ObjectTable<PipelineCache.Entry> GraphicsPipelines { get; } = new();

    public ObjectTable<PipelineCache.Entry> ComputePipelines { get; } = new();

    public ObjectTable<PersistentPools.PooledSet> BindGroups { get; } = new();

    public RecorderContext Context => new(Objects, Textures, Views, Buffers, GraphicsPipelines, ComputePipelines, BindGroups);

    public ulong AddBuffer(nint handle, BackendMemory memory = BackendMemory.DeviceLocal) => Buffers.Add(new BufferFactory.Entry(new VkBuffer(handle), default(VmaAllocation), memory, null));

    /// <summary>Adds a texture with a made-up image and no view or handle.</summary>
    public ulong AddTexture(nint image, TextureFormat format = TextureFormat.Rgba8Unorm) =>
        Textures.Add(new TextureFactory.Entry(new VkImage(image), default(VmaAllocation), new TextureDescription { Format = format, Width = 64, Height = 64, MipLevels = 4, ArrayLayers = 4, Usage = TextureUsage.CopySource | TextureUsage.CopyDestination }));

    public ulong AddPipeline(bool compute, nint pipeline, nint layout) =>
        (compute ? ComputePipelines : GraphicsPipelines).Add(new PipelineCache.Entry(new VkPipeline(pipeline), new VkPipelineLayout(layout), null));

    public ulong AddBindGroup(nint pool, nint set) => BindGroups.Add(new PersistentPools.PooledSet(new VkDescriptorPool(pool), new VkDescriptorSet(set)));

    /// <summary>
    /// Adds a texture of the given size and a view of it at a base mip level that keeps the texture's id, as the device's
    /// views do, and records the texture's handle in the handle table unless told not to; returns the view's id and handle
    /// and the texture's id.
    /// </summary>
    public (ulong Id, VkImageView Handle, ulong Texture) AddView(int width, int height, int baseMipLevel = 0, TextureFormat format = TextureFormat.Rgba8Unorm, bool recordHandle = true)
    {
        ulong texture = Textures.Add(new TextureFactory.Entry(new VkImage(0x4000 + (nint)_nextHandle), default(VmaAllocation), new TextureDescription { Format = format, Width = width, Height = height, MipLevels = 8, Usage = TextureUsage.ColorTarget }));
        Handle handle = new(_nextHandle++, 1);
        if (recordHandle)
        {
            GraphicsInternals.SetEntry(Objects, BackendObjectKind.Texture, handle, texture);
        }

        VkImageView view = new(_nextView++);
        ulong id = Views.Add(new ViewFactory.Entry(view, new TextureViewDescription { Texture = GraphicsInternals.NewTextureHandle(handle), BaseMipLevel = baseMipLevel }, texture));
        return (id, view, texture);
    }
}
