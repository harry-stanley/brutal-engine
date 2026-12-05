using System;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// How push-constant matrices arrive in a shader cooked with the cook tool's default matrix layout (column-major,
/// docs/design/cook.md, "Command line"): matrices.slang copies what it sees of a System.Numerics <see cref="Matrix4x4"/>
/// and <see cref="Matrix3x2"/>, pushed through the recorder as their 88 bytes in memory, into a storage buffer, and each
/// row compares element by element. The matrices are non-symmetric with distinct elements, so a transposed or shifted
/// read shows. Observed on every adapter the same way (the layout is in the SPIR-V's decorations): the shader sees each
/// matrix transposed, <c>transform[r][c]</c> is <c>M(c+1)(r+1)</c>, so engine shaders declare a <see cref="Matrix4x4"/>
/// as <c>float4x4</c> and a <see cref="Matrix3x2"/> as <c>float2x3</c>, and apply them as <c>mul(m, v)</c>
/// (docs/design/graphics-vulkan.md section 9).
/// </summary>
public sealed unsafe class PushConstantLayoutTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private static readonly Matrix4x4 _transform = new(11, 12, 13, 14, 21, 22, 23, 24, 31, 32, 33, 34, 41, 42, 43, 44);
    private static readonly Matrix3x2 _affine = new(51, 52, 61, 62, 71, 72);

    // The shader's transform[r][c], at word r * 4 + c, is the matrix's element at row c, column r.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Matrix4x4_RoundTrip()
    {
        float[] expected = new float[16];
        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                expected[(r * 4) + c] = _transform[c, r];
            }
        }

        OnEveryGpu(gpu => AssertSeen(gpu, "transform", expected, Run(gpu).AsSpan(0, 16)));
    }

    // The shader's affine (a float2x3), at word 16 + r * 3 + c, is the matrix's element at row c, column r.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Matrix3x2_RoundTrip()
    {
        float[] expected = new float[6];
        for (int r = 0; r < 2; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                expected[(r * 3) + c] = _affine[c, r];
            }
        }

        OnEveryGpu(gpu => AssertSeen(gpu, "affine", expected, Run(gpu).AsSpan(16, 6)));
    }

    private static void AssertSeen(Gpu gpu, string name, float[] expected, ReadOnlySpan<float> seen) =>
        Assert.True(expected.AsSpan().SequenceEqual(seen), $"{gpu.Name}: the shader's {name} read {string.Join(", ", seen.ToArray())}, expected {string.Join(", ", expected)}");

    // Pushes both matrices, as their bytes in memory, through the recorder and returns the words the shader wrote.
    private static float[] Run(Gpu gpu)
    {
        using MatrixScene scene = new(gpu);
        using PlanBuilder plan = new();
        byte[] bytes = [.. MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in _transform)), .. MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix3x2>(in _affine))];
        Assert.Equal(MatrixScene.PushBytes, bytes.Length);
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = scene.Pipeline, IsCompute = true })
            .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = scene.BindGroup })
            .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = -1 })
            .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Size = bytes.Length }, (ReadOnlySpan<byte>)bytes)
            .Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = 1, GroupCountY = 1, GroupCountZ = 1 })
            .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });
        FrameRecorder recorder = new(gpu.Core);
        return scene.Run(commands => Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess, gpu.Name));
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }

    /// <summary>
    /// matrices.slang on one device, made through the backend's factories: a readback storage buffer of
    /// <see cref="Words"/> floats and its bind group, a layout with <see cref="PushBytes"/> bytes of compute push constants,
    /// the compute pipeline in <see cref="Context"/>'s table, and one frame slot.
    /// </summary>
    private sealed class MatrixScene : IDisposable
    {
        /// <summary>A <see cref="Matrix4x4"/> then a <see cref="Matrix3x2"/>, as the shader's push block declares them.</summary>
        public const int PushBytes = 64 + 24;

        /// <summary>The words the shader writes: 16 for the 4x4 matrix, then 6 for the 3x2 one.</summary>
        public const int Words = 16 + 6;

        private const long WaitNanoseconds = 5_000_000_000;
        private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);

        private readonly Gpu _gpu;
        private readonly BufferFactory _buffers;
        private readonly SetLayoutFactory _sets;
        private readonly PipelineLayoutFactory _layouts;
        private readonly ShaderModuleFactory _modules;
        private readonly BackendBuffer _output;
        private readonly ulong _setLayout;
        private readonly ulong _layout;
        private readonly ulong _module;
        private readonly PersistentPools _pools;
        private readonly PersistentPools.PooledSet _set;
        private readonly VkPipeline _pipeline;
        private readonly FrameSlots _slots;
        private readonly ObjectTable<PipelineCache.Entry> _pipelines = new();
        private readonly ObjectTable<PersistentPools.PooledSet> _bindGroups = new();

        public MatrixScene(Gpu gpu)
        {
            _gpu = gpu;
            _buffers = new BufferFactory(gpu.Core, gpu.Vma, gpu.Gate, default);
            _sets = new SetLayoutFactory(gpu.Core, gpu.Gate);
            _layouts = new PipelineLayoutFactory(gpu.Core, _sets.Table, gpu.Gate);
            _modules = new ShaderModuleFactory(gpu.Core, gpu.Gate);
            BindGroupLayoutEntry[] entries = [new(0, ShaderStages.Compute, BindingType.StorageBuffer)];
            _output = Created(_buffers.Create(new BufferDescription { Size = Words * 4, Usage = BufferUsage.Storage | BufferUsage.CopyDestination }, BackendMemory.HostReadback));
            _setLayout = Created(_sets.Create(new BindGroupLayoutDescription { Entries = entries }));
            _layout = Created(_layouts.Create(new PipelineLayoutDescription { BindGroupLayouts = new BindGroupLayoutHandle[1], PushConstants = new PushConstantRange(ShaderStages.Compute, PushBytes) }, [_setLayout]));
            _module = Created(_modules.Create(TestShaders.Module(TestShaders.Matrices)));
            _pools = new PersistentPools(gpu.Core, gpu.Gate);
            Assert.True(_sets.Table.TryGet(_setLayout, out SetLayoutFactory.Entry setLayout));
            _set = Created(_pools.Allocate(setLayout.Layout));
            Assert.True(new BindGroupWriter(gpu.Core).Write(_set.Set, entries, [new(BindGroupEntryKind.Buffer, 0, 0, _output.Id)], new BindGroupWriter.Tables(_buffers.Table, new(), new())).IsSuccess);
            _pipeline = CreatePipeline();
            Pipeline = _pipelines.Add(new PipelineCache.Entry(_pipeline, PipelineLayout, null));
            BindGroup = _bindGroups.Add(_set);
            _slots = Created(FrameSlots.Create(gpu.Core, 1, new HeapAllocator(), gpu.Gate));
        }

        /// <summary>Gets the compute pipeline's id in the context's compute table.</summary>
        public ulong Pipeline { get; }

        /// <summary>Gets the storage buffer's bind group's id in the context's bind group table.</summary>
        public ulong BindGroup { get; }

        public RecorderContext Context => new(new BackendObjectTable(), new(), new(), _buffers.Table, new(), _pipelines, _bindGroups);

        private VkPipelineLayout PipelineLayout => _layouts.Table.TryGet(_layout, out PipelineLayoutFactory.Entry entry) ? entry.Layout : throw new InvalidOperationException();

        /// <summary>
        /// Records a frame: the buffer filled with NaN bits (so a word the shader didn't write shows), the caller's
        /// commands, then a barrier to host reads; submits it, waits, and returns the buffer's floats.
        /// </summary>
        public float[] Run(Action<VkCommandBuffer> record)
        {
            Assert.True(_slots.Wait(0, _timeout).IsSuccess && _slots.Begin(0).IsSuccess);
            Result<CommandBuffer> commands = _slots.BeginRecording(0);
            Assert.True(commands.IsSuccess, commands.ToString());
            VkCommandBuffer handle = commands.Value.Handle;
            Device device = _gpu.Core.Device;
            Assert.True(_buffers.Table.TryGet(_output.Id, out BufferFactory.Entry output));
            device.PInvoke.vkCmdFillBuffer.Invoke(handle, output.Buffer, default, new Brutal.ByteSize64(Words * 4), unchecked((int)0xFFFFFFFF));
            Barrier(handle, VkPipelineStageFlags2.ClearBit, VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.ComputeShaderBit, VkAccessFlags2.ShaderStorageWriteBit);
            record(handle);
            Barrier(handle, VkPipelineStageFlags2.ComputeShaderBit, VkAccessFlags2.ShaderStorageWriteBit, VkPipelineStageFlags2.HostBit, VkAccessFlags2.HostReadBit);
            Assert.True(_slots.Submit(0, [], []).IsSuccess);
            Assert.True(_slots.Wait(0, _timeout).IsSuccess);
            // Sound: the output buffer is HostReadback, mapped persistently for its whole life, at least Words floats
            // long, and alive until Dispose; the wait above and the host-read barrier make the GPU's writes visible, and
            // ToArray copies them before the call returns.
            return new ReadOnlySpan<float>((void*)_output.MappedPointer, Words).ToArray();
        }

        public void Dispose()
        {
            Assert.True(_slots.WaitIdle(_timeout).IsSuccess);
            _slots.Dispose();
            _gpu.Core.Device.PInvoke.vkDestroyPipeline.Invoke(_gpu.Core.Device.Handle, _pipeline, null);
            Assert.True(_pools.Free(_set).IsSuccess);
            _pools.Dispose();
            Assert.True(_modules.Destroy(_module) && _layouts.Destroy(_layout) && _sets.Destroy(_setLayout) && _buffers.Destroy(_output.Id));
        }

        private static T Created<T>(Result<T> result)
        {
            Assert.True(result.IsSuccess, result.ToString());
            return result.Value;
        }

        // A compute pipeline from the cooked module on the scene's layout. Slang names every entry point it emits "main".
        private VkPipeline CreatePipeline()
        {
            Assert.True(_modules.Table.TryGet(_module, out ShaderModuleFactory.Entry module));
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
    }
}
