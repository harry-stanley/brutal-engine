using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Real objects to create pipelines from on one device: the cooked test shaders' modules, an empty pipeline layout for
/// the triangle shaders, the bindings shader's layout (as <see cref="PipelineLayoutFactoryTests"/> builds it), and the
/// device's pipeline cache, over the real seam or an observing one. <see cref="Dispose"/> destroys them all, the cache
/// last.
/// </summary>
internal sealed class RealPipelines : IDisposable
{
    private readonly SetLayoutFactory _sets;
    private readonly ulong[] _setIds;

    public RealPipelines(VulkanDeviceCore core, VulkanCallGate gate, PipelineCache.INative? native = null)
    {
        // The cache first: when it fails, nothing else is left alive on the device.
        Core = core;
        Result<PipelineCache> cache = native is null ? PipelineCache.Create(core, gate) : PipelineCache.Create(native, core.Naming, gate);
        Assert.True(cache.IsSuccess, cache.ToString());
        Cache = cache.Value;
        _sets = new SetLayoutFactory(core, gate);
        Layouts = new PipelineLayoutFactory(core, _sets.Table, gate);
        Modules = new ShaderModuleFactory(core, gate);
        Vertex = Modules.Create(TestShaders.Module(TestShaders.Vertex, "triangle vertex")).Value;
        Fragment = Modules.Create(TestShaders.Module(TestShaders.Fragment, "triangle fragment")).Value;
        Compute = Modules.Create(TestShaders.Module(TestShaders.Compute, "bindings compute")).Value;

        // What bindings.slang declares: set 0 with every binding type but the uniform buffer, set 1 with the uniform
        // buffer, and 8 bytes of push constants, all in the compute stage.
        BindGroupLayoutEntry[] set0 =
        [
            new(0, ShaderStages.Compute, BindingType.StorageBuffer),
            new(1, ShaderStages.Compute, BindingType.ReadOnlyStorageBuffer),
            new(2, ShaderStages.Compute, BindingType.SampledTexture, 2),
            new(3, ShaderStages.Compute, BindingType.Sampler),
            new(4, ShaderStages.Compute, BindingType.StorageTexture),
        ];
        _setIds = [_sets.Create(new() { Entries = set0 }).Value, _sets.Create(new() { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.UniformBuffer) } }).Value];
        ComputeLayout = Layouts.Create(new() { BindGroupLayouts = new BindGroupLayoutHandle[2], PushConstants = new(ShaderStages.Compute, 8) }, _setIds).Value;
        GraphicsLayout = Layouts.Create(new() { BindGroupLayouts = ReadOnlyMemory<BindGroupLayoutHandle>.Empty }, []).Value;
    }

    public VulkanDeviceCore Core { get; }

    public PipelineCache Cache { get; }

    public ShaderModuleFactory Modules { get; }

    public PipelineLayoutFactory Layouts { get; }

    public ulong Vertex { get; }

    public ulong Fragment { get; }

    public ulong Compute { get; }

    public ulong ComputeLayout { get; }

    public ulong GraphicsLayout { get; }

    public ComputePipelineFactory ComputeFactory() => new(Cache, Modules.Table, Layouts.Table);

    /// <summary>Gets the ids of the empty layout and the triangle shaders' modules.</summary>
    public GraphicsPipelineFactory.Objects GraphicsObjects => new(GraphicsLayout, Vertex, Fragment);

    public GraphicsPipelineFactory GraphicsFactory() => new(Cache, Modules.Table, Layouts.Table, Core.Portability);

    public void Dispose()
    {
        Assert.True(Modules.Destroy(Vertex) && Modules.Destroy(Fragment) && Modules.Destroy(Compute));
        Assert.True(Layouts.Destroy(ComputeLayout) && Layouts.Destroy(GraphicsLayout));
        Assert.True(_sets.Destroy(_setIds[0]) && _sets.Destroy(_setIds[1]));
        Cache.Dispose();
    }
}
