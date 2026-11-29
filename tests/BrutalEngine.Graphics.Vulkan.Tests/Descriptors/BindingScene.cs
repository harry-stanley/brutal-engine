using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;
using Resource = BrutalEngine.Graphics.Vulkan.Descriptors.BindGroupWriter.Resource;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// Everything bindings.slang's compute entry point reads, made through the backend's own factories on one device: the
/// two set layouts, the pipeline layout with 8 bytes of push constants, the module, and per binding a real resource, with
/// the entries that bind them (set 0: output, a 512-byte range at offset 256 of the input, two sampled textures, a
/// sampler and a storage image; set 1: 16 bytes of the uniform buffer).
/// </summary>
internal sealed class BindingScene : IDisposable
{
    public static readonly BindGroupLayoutEntry[] Set0 =
    [
        new(0, ShaderStages.Compute, BindingType.StorageBuffer),
        new(1, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
        new(2, ShaderStages.Compute, BindingType.SampledTexture, 2),
        new(3, ShaderStages.Compute, BindingType.Sampler),
        new(4, ShaderStages.Compute, BindingType.StorageTexture),
    ];

    public static readonly BindGroupLayoutEntry[] Set1 = [new(0, ShaderStages.Compute, BindingType.UniformBuffer)];

    private readonly ulong[] _buffers;
    private readonly ulong[] _textures;
    private readonly ulong[] _views;
    private readonly ulong[] _setLayouts;
    private readonly ulong _sampler;
    private readonly ulong _pipelineLayout;
    private readonly ulong _module;

    public BindingScene(GpuResourceFixture.Gpu gpu)
    {
        Buffers = new BufferFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Textures = new TextureFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Views = new ViewFactory(gpu.Core, gpu.Gate);
        Samplers = new SamplerFactory(gpu.Core, gpu.Gate);
        Sets = new SetLayoutFactory(gpu.Core, gpu.Gate);
        Layouts = new PipelineLayoutFactory(gpu.Core, Sets.Table, gpu.Gate);
        Modules = new ShaderModuleFactory(gpu.Core, gpu.Gate);
        _buffers = [Buffer(BufferUsage.Storage, 1024), Buffer(BufferUsage.Storage, 1024), Buffer(BufferUsage.Uniform, 256)];
        _textures = [Texture(TextureUsage.Sampled), Texture(TextureUsage.Sampled), Texture(TextureUsage.Storage)];
        _views = Array.ConvertAll(_textures, View);
        _sampler = Samplers.Create(new SamplerDescription()).Value;
        _setLayouts = [Sets.Create(new BindGroupLayoutDescription { Entries = Set0 }).Value, Sets.Create(new BindGroupLayoutDescription { Entries = Set1 }).Value];
        _pipelineLayout = Layouts.Create(new PipelineLayoutDescription { BindGroupLayouts = new BindGroupLayoutHandle[2], PushConstants = new PushConstantRange(ShaderStages.Compute, 8) }, _setLayouts).Value;
        _module = Modules.Create(TestShaders.Module(TestShaders.Compute)).Value;
        Set0Entries =
        [
            new(BindGroupEntryKind.Buffer, 0, 0, _buffers[0]),
            new(BindGroupEntryKind.Buffer, 1, 0, _buffers[1], 256, 512),
            new(BindGroupEntryKind.Texture, 2, 0, _views[0]),
            new(BindGroupEntryKind.Texture, 2, 1, _views[1]),
            new(BindGroupEntryKind.Sampler, 3, 0, _sampler),
            new(BindGroupEntryKind.Texture, 4, 0, _views[2]),
        ];
        Set1Entries = [new(BindGroupEntryKind.Buffer, 0, 0, _buffers[2], 0, 16)];
    }

    public BufferFactory Buffers { get; }

    public TextureFactory Textures { get; }

    public ViewFactory Views { get; }

    public SamplerFactory Samplers { get; }

    public SetLayoutFactory Sets { get; }

    public PipelineLayoutFactory Layouts { get; }

    public ShaderModuleFactory Modules { get; }

    public Resource[] Set0Entries { get; }

    public Resource[] Set1Entries { get; }

    public BindGroupWriter.Tables Tables => new(Buffers.Table, Views.Table, Samplers.Table);

    public VkDescriptorSetLayout SetLayout(int set) => Sets.Table.TryGet(_setLayouts[set], out SetLayoutFactory.Entry entry) ? entry.Layout : throw new InvalidOperationException();

    public VkPipelineLayout PipelineLayout => Layouts.Table.TryGet(_pipelineLayout, out PipelineLayoutFactory.Entry entry) ? entry.Layout : throw new InvalidOperationException();

    public VkShaderModule Module => Modules.Table.TryGet(_module, out ShaderModuleFactory.Entry entry) ? entry.Module : throw new InvalidOperationException();

    /// <summary>Gets texture <paramref name="index"/>'s image: the two sampled ones, then the storage one.</summary>
    public VkImage Image(int index) => Textures.Table.TryGet(_textures[index], out TextureFactory.Entry entry) ? entry.Image : throw new InvalidOperationException();

    public VkBuffer Buffer(int index) => Buffers.Table.TryGet(_buffers[index], out BufferFactory.Entry entry) ? entry.Buffer : throw new InvalidOperationException();

    public VkImageView ViewHandle(int index) => Views.Table.TryGet(_views[index], out ViewFactory.Entry entry) ? entry.View : throw new InvalidOperationException();

    public VkSampler SamplerHandle => Samplers.Table.TryGet(_sampler, out SamplerFactory.Entry entry) ? entry.Sampler : throw new InvalidOperationException();

    public void Dispose()
    {
        Assert.True(Modules.Destroy(_module) && Layouts.Destroy(_pipelineLayout) && Sets.Destroy(_setLayouts[0]) && Sets.Destroy(_setLayouts[1]));
        Assert.True(Samplers.Destroy(_sampler));
        Assert.True(Array.TrueForAll(_views, Views.Destroy) && Array.TrueForAll(_textures, Textures.Destroy) && Array.TrueForAll(_buffers, Buffers.Destroy));
    }

    private ulong Buffer(BufferUsage usage, int size) => Created(Buffers.Create(new BufferDescription { Size = size, Usage = usage }, BackendMemory.DeviceLocal)).Id;

    private ulong Texture(TextureUsage usage) => Created(Textures.Create(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 64, Height = 1, Usage = usage }));

    private ulong View(ulong texture)
    {
        Assert.True(Textures.Table.TryGet(texture, out TextureFactory.Entry entry));
        return Created(Views.Create(new TextureViewDescription { Texture = default, Dimension = TextureViewDimension.Texture2D }, entry));
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
