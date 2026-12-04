using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Everything a frame needs to run dispatch.slang on one device, made through the backend's own factories: a
/// <see cref="Words"/>-word storage buffer in readback memory, its set layout and bind group, a pipeline layout with 20
/// bytes of compute push constants, the module, a compute pipeline in <see cref="Context"/>'s compute table, and two frame
/// slots. <see cref="Run"/> records a frame around a caller's commands and reads the buffer back.
/// </summary>
internal sealed unsafe class ComputeScene : IDisposable
{
    /// <summary>The storage buffer's words: 5 push-constant words, 3 unused, then one per group of a 4 x 4 x 2 grid.</summary>
    public const int Words = 8 + 32;

    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);

    private readonly Gpu _gpu;
    private readonly BackendBuffer _output;
    private readonly ulong _setLayout;
    private readonly ulong _layout;
    private readonly ulong _module;
    private readonly PersistentPools _pools;
    private readonly PersistentPools.PooledSet _set;
    private readonly VkPipeline _pipeline;

    public ComputeScene(Gpu gpu)
    {
        _gpu = gpu;
        Buffers = new BufferFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
        Sets = new SetLayoutFactory(gpu.Core, gpu.Gate);
        Layouts = new PipelineLayoutFactory(gpu.Core, Sets.Table, gpu.Gate);
        Modules = new ShaderModuleFactory(gpu.Core, gpu.Gate);
        BindGroupLayoutEntry[] entries = [new(0, ShaderStages.Compute, BindingType.StorageBuffer)];
        _output = Created(Buffers.Create(new BufferDescription { Size = Words * 4, Usage = BufferUsage.Storage | BufferUsage.CopyDestination }, BackendMemory.HostReadback));
        _setLayout = Created(Sets.Create(new BindGroupLayoutDescription { Entries = entries }));
        _layout = Created(Layouts.Create(new PipelineLayoutDescription { BindGroupLayouts = new BindGroupLayoutHandle[1], PushConstants = new PushConstantRange(ShaderStages.Compute, 20) }, [_setLayout]));
        _module = Created(Modules.Create(TestShaders.Module(TestShaders.Dispatch)));
        _pools = new PersistentPools(gpu.Core, gpu.Gate);
        Assert.True(Sets.Table.TryGet(_setLayout, out SetLayoutFactory.Entry setLayout));
        _set = Created(_pools.Allocate(setLayout.Layout));
        Assert.True(new BindGroupWriter(gpu.Core).Write(_set.Set, entries, [new(BindGroupEntryKind.Buffer, 0, 0, _output.Id)], new BindGroupWriter.Tables(Buffers.Table, new(), new())).IsSuccess);
        _pipeline = CreatePipeline();
        Pipeline = ComputePipelines.Add(new PipelineCache.Entry(_pipeline, PipelineLayout, null));
        BindGroup = BindGroups.Add(_set);
        Slots = Created(FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate));
    }

    public BufferFactory Buffers { get; }

    public SetLayoutFactory Sets { get; }

    public PipelineLayoutFactory Layouts { get; }

    public ShaderModuleFactory Modules { get; }

    public FrameSlots Slots { get; }

    public BackendObjectTable Objects { get; } = new();

    public ObjectTable<PipelineCache.Entry> ComputePipelines { get; } = new();

    public ObjectTable<PersistentPools.PooledSet> BindGroups { get; } = new();

    /// <summary>Gets the compute pipeline's id in <see cref="ComputePipelines"/>.</summary>
    public ulong Pipeline { get; }

    /// <summary>Gets the storage buffer's bind group's id in <see cref="BindGroups"/>.</summary>
    public ulong BindGroup { get; }

    public VkPipelineLayout PipelineLayout => Layouts.Table.TryGet(_layout, out PipelineLayoutFactory.Entry entry) ? entry.Layout : throw new InvalidOperationException();

    public RecorderContext Context => new(Objects, new(), new(), Buffers.Table, new(), ComputePipelines, BindGroups);

    /// <summary>
    /// Records a frame in slot 0: the buffer zeroed, the pipeline and the bind group bound with raw commands (so a record
    /// that binds nothing can't leave a dispatch without them, which crashes drivers), the caller's commands, then a
    /// barrier to host reads; submits it, waits, and returns the buffer's words.
    /// </summary>
    public uint[] Run(Action<VkCommandBuffer> record)
    {
        Assert.True(Slots.Wait(0, _timeout).IsSuccess && Slots.Begin(0).IsSuccess);
        Result<CommandBuffer> commands = Slots.BeginRecording(0);
        Assert.True(commands.IsSuccess, commands.ToString());
        VkCommandBuffer handle = commands.Value.Handle;
        Prepare(handle);
        record(handle);
        Barrier(handle, VkPipelineStageFlags2.ComputeShaderBit, VkAccessFlags2.ShaderStorageWriteBit, VkPipelineStageFlags2.HostBit, VkAccessFlags2.HostReadBit);
        Assert.True(Slots.Submit(0, [], []).IsSuccess);
        Assert.True(Slots.Wait(0, _timeout).IsSuccess);
        return new ReadOnlySpan<uint>((void*)_output.MappedPointer, Words).ToArray();
    }

    /// <summary>Records the buffer's zero fill after any earlier frame's shader writes, its barrier to this frame's, and the raw binds.</summary>
    public void Prepare(VkCommandBuffer commands)
    {
        Device device = _gpu.Core.Device;
        VkDescriptorSet set = _set.Set;
        Assert.True(Buffers.Table.TryGet(_output.Id, out BufferFactory.Entry output));
        Barrier(commands, VkPipelineStageFlags2.ComputeShaderBit, VkAccessFlags2.ShaderStorageWriteBit, VkPipelineStageFlags2.ClearBit, VkAccessFlags2.TransferWriteBit);
        device.PInvoke.vkCmdFillBuffer.Invoke(commands, output.Buffer, default, new Brutal.ByteSize64((ulong)(Words * 4)), 0);
        Barrier(commands, VkPipelineStageFlags2.ClearBit, VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.ComputeShaderBit, VkAccessFlags2.ShaderStorageWriteBit);
        device.PInvoke.vkCmdBindPipeline.Invoke(commands, VkPipelineBindPoint.Compute, _pipeline);

        // Sound: the set is a local; the command copies it.
        device.PInvoke.vkCmdBindDescriptorSets.Invoke(commands, VkPipelineBindPoint.Compute, PipelineLayout, 0, 1, &set, 0, null);
    }

    public void Dispose()
    {
        Assert.True(Slots.WaitIdle(_timeout).IsSuccess);
        Slots.Dispose();
        _gpu.Core.Device.PInvoke.vkDestroyPipeline.Invoke(_gpu.Core.Device.Handle, _pipeline, null);
        Assert.True(_pools.Free(_set).IsSuccess);
        _pools.Dispose();
        Assert.True(Modules.Destroy(_module) && Layouts.Destroy(_layout) && Sets.Destroy(_setLayout) && Buffers.Destroy(_output.Id));
    }

    // A compute pipeline from the cooked module on the scene's layout. Slang names every entry point it emits "main".
    private VkPipeline CreatePipeline()
    {
        Assert.True(Modules.Table.TryGet(_module, out ShaderModuleFactory.Entry module));
        Device device = _gpu.Core.Device;

        // Sound: the name is a UTF-8 literal with its NUL, and the create info a local, both valid for the call.
        fixed (byte* entry = "main\0"u8)
        {
            VkComputePipelineCreateInfo info = new()
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = module.Module, Name = entry },
                Layout = PipelineLayout,
            };
            VkPipeline pipeline = default;
            Assert.Equal(VkResult.Success, device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, default, 1, &info, null, &pipeline));
            return pipeline;
        }
    }

    private void Barrier(VkCommandBuffer commands, VkPipelineStageFlags2 srcStage, VkAccessFlags2 srcAccess, VkPipelineStageFlags2 dstStage, VkAccessFlags2 dstAccess)
    {
        VkMemoryBarrier2 barrier = new() { SrcStageMask = srcStage, SrcAccessMask = srcAccess, DstStageMask = dstStage, DstAccessMask = dstAccess };
        VkDependencyInfo dependency = new() { MemoryBarrierCount = 1, MemoryBarriers = &barrier };

        // Sound: the barrier and the dependency are stack locals; the command copies them.
        _gpu.Core.Device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
