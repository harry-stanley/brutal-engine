using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

// docs/design/graphics-vulkan.md section 5 (frames) and section 8 (bind groups), and the recording rule for bind groups
// across pipelines (section 10, "Bind groups and pipeline layouts").
public sealed partial class VulkanDeviceTests
{
    // The dispatch shader's storage buffer: 8 words of push constants and padding, then one word per group of a 4x4x2 grid.
    private const int DispatchWords = 8 + 32;
    private const int DispatchBytes = DispatchWords * 4;

    // Two compute pipelines whose layouts differ only in their push-constant range, so Vulkan treats a set bound with one
    // as disturbed by binding the other: each dispatch's group must be set again after its pipeline (the rule the front
    // end enforces). Group A is persistent, group B a frame group; each dispatch writes its own buffer, and both buffers
    // are copied to a readback buffer, so the frame's host-read barrier makes them readable.
    [Fact]
    public void Frames_RealDevice_ComputeFrameWithBothGroupLifetimes()
    {
        OnEveryAdapter(d =>
        {
            using DispatchScene scene = new(d);
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.BeginFrame(0).IsSuccess, d.Name);
            ulong frameGroup = scene.Group(scene.B, BindGroupLifetime.Frame);
            using PlanBuilder plan = new();
            scene.Barrier(plan, ResourceState.Undefined, ResourceState.StorageReadWrite);
            plan.Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = -1 });
            DispatchScene.Dispatch(plan, scene.First, scene.PersistentGroup, 1, 11);
            DispatchScene.Dispatch(plan, scene.Second, frameGroup, 2, 21);
            plan.Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });
            scene.Barrier(plan, ResourceState.StorageReadWrite, ResourceState.CopySource);
            scene.CopyToReadback(plan);

            Result executed = d.Device.Execute(GraphicsInternals.NewFramePlan(0, 1, plan.Commands, []));

            Assert.True(executed.IsSuccess, $"{d.Name}: {executed}");
            Assert.True(d.Device.WaitForFrame(0).IsSuccess, d.Name);
            Assert.True(d.Device.IsFrameComplete(0).Value, d.Name);
            uint[] words = scene.ReadBack();
            Assert.Equal(new uint[] { 11, 12, 13, 14, 15, 0x80000000u }, new[] { words[0], words[1], words[2], words[3], words[4], words[8] });
            Assert.Equal(new uint[] { 21, 22, 23, 24, 25, 0x80000000u, 0x80000001u }, new[] { words[DispatchWords], words[DispatchWords + 1], words[DispatchWords + 2], words[DispatchWords + 3], words[DispatchWords + 4], words[DispatchWords + 8], words[DispatchWords + 9] });
        });
    }

    // The front end rejects a bind group before any pipeline; the recorder's own guard fails the frame instead of letting
    // the driver see it, and the slot stays usable: its fence is still signalled and the next frame runs.
    [Fact]
    public void BindGroups_SetBeforePipeline_ExecuteFailsWithNoPipeline()
    {
        OnEveryAdapter(d =>
        {
            using DispatchScene scene = new(d);
            Assert.True(d.Device.BeginFrame(0).IsSuccess, d.Name);
            using PlanBuilder plan = new();
            plan.Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = -1 })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = scene.PersistentGroup })
                .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 });

            Result failed = d.Device.Execute(GraphicsInternals.NewFramePlan(0, 1, plan.Commands, []));

            Assert.Equal((ErrorKind.Native, DrawRecorder.NoPipeline), (failed.Error.Kind, failed.Error.Message));
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.BeginFrame(0).IsSuccess, d.Name);
            Assert.True(d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitForFrame(0).IsSuccess, d.Name);
        });
    }

    // Frame groups belong to the slot open when they were made: another slot's BeginFrame keeps them, their own slot's
    // next BeginFrame forgets them; a persistent group stays.
    [Fact]
    public void BindGroups_FrameGroup_ForgottenAtItsSlotsNextBeginFrame()
    {
        OnEveryAdapter(d =>
        {
            using DispatchScene scene = new(d);
            Assert.True(d.Device.BeginFrame(0).IsSuccess, d.Name);
            ulong first = scene.Group(scene.A, BindGroupLifetime.Frame);
            ulong second = scene.Group(scene.B, BindGroupLifetime.Frame);
            Assert.True(d.Device.Execute(Empty(0)).IsSuccess, d.Name);

            Assert.True(d.Device.BeginFrame(1).IsSuccess, d.Name);
            ulong other = scene.Group(scene.A, BindGroupLifetime.Frame);
            Assert.True(d.Device.Context.BindGroups.TryGet(first, out _) && d.Device.Context.BindGroups.TryGet(second, out _), d.Name);
            Assert.True(d.Device.Execute(Empty(1)).IsSuccess, d.Name);
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.BeginFrame(0).IsSuccess, d.Name);

            Assert.False(d.Device.Context.BindGroups.TryGet(first, out _));
            Assert.False(d.Device.Context.BindGroups.TryGet(second, out _));
            Assert.True(d.Device.Context.BindGroups.TryGet(other, out _) && d.Device.Context.BindGroups.TryGet(scene.PersistentGroup, out _), d.Name);
            Assert.True(d.Device.Execute(Empty(0)).IsSuccess && d.Device.WaitIdle().IsSuccess, d.Name);
        });
    }

    // Destroy frees a persistent group's set: freeing the same handle again is then an error the layer reports. Its own
    // loop, because the row expects that deliberate error on each adapter.
    [Fact]
    public unsafe void BindGroups_DestroyPersistent_FreesItsSet()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter);
            using DispatchScene scene = new(d);
            ulong group = scene.Group(scene.A, BindGroupLifetime.Persistent);
            Assert.True(d.Device.Context.BindGroups.TryGet(group, out PersistentPools.PooledSet set));
            long errors = fixture.Raw.Instance.ValidationErrors;

            d.Device.Destroy(BackendObjectKind.BindGroup, group);

            Assert.False(d.Device.Context.BindGroups.TryGet(group, out _));
            Assert.Equal(errors, fixture.Raw.Instance.ValidationErrors);
            Device device = d.Core.Device;
            VkDescriptorSet handle = set.Set;

            int start = fixture.Sink.Entries.Count;

            // Sound: the pool is alive and the handle a local; freeing an already freed set is the deliberate error.
            _ = device.PInvoke.vkFreeDescriptorSets.Invoke(device.Handle, set.Pool, 1, &handle);
            Assert.True(fixture.Raw.Instance.ValidationErrors > errors, $"{d.Name}: freeing the destroyed group's set again went unreported");
            Assert.Contains(fixture.Sink.Entries.Skip(start), e => e.Message.Contains("VkDescriptorSet", StringComparison.Ordinal));
        }
    }

    // 40 entries need two slices of the writer's 32: a stale sampler as the last entry, in the second slice, fails the
    // group, so the second slice was written (and resolved) too. Then 40-entry frame groups, made each frame, allocate no
    // managed memory, nor do the frame calls around them; only every 10th frame waits for the device to go idle, so the
    // window's frames wait on frames still in flight.
    [Fact]
    public void BindGroups_FortyEntries_SlicedAndFrameGroupsAllocateNothing()
    {
        OnEveryAdapter(d =>
        {
            const int Count = 40;
            ulong layout = d.Created(d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.Sampler, Count) } }));
            ulong sampler = d.Created(d.Device.CreateSampler(new SamplerDescription()));
            ulong destroyed = d.Created(d.Device.CreateSampler(new SamplerDescription()));
            SamplerHandle live = d.Handles.Sampler(sampler);
            SamplerHandle stale = d.Handles.Sampler(destroyed);
            d.Device.Destroy(BackendObjectKind.Sampler, destroyed);
            var entries = new BindGroupEntry[Count];
            for (int i = 0; i < Count; i++)
            {
                entries[i] = BindGroupEntry.FromSampler(0, live, i);
            }

            BindGroupLayoutHandle handle = d.Handles.GroupLayout(layout);
            BindGroupEntry[] staleLast = [.. entries[..^1], BindGroupEntry.FromSampler(0, stale, Count - 1)];
            Result<ulong> failed = d.Device.CreateBindGroup(new BindGroupDescription { Layout = handle, Entries = staleLast });
            Assert.Equal((ErrorKind.Native, BindGroupWriter.StaleResource), (failed.Error.Kind, failed.Error.Message));
            Assert.Equal(0, d.Device.Context.BindGroups.Count);

            for (int frame = 0; frame < 8; frame++)
            {
                RunFrameWithGroup(d, handle, entries, frame);
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 8; frame < 108; frame++)
            {
                RunFrameWithGroup(d, handle, entries, frame);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes over 100 frames");
            Assert.True(d.Device.WaitIdle().IsSuccess, d.Name);
            d.Device.Destroy(BackendObjectKind.Sampler, sampler);
            d.Device.Destroy(BackendObjectKind.BindGroupLayout, layout);
        });
    }

    // Frame groups come from the open slot's chain only, for every slot at 3 frames in flight: 300 of them, past one pool's
    // 256 sets, after BeginFrame(slot) grow that slot's chain, while every other slot's chain and the persistent chain
    // stay as they were.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void BindGroups_FrameGroups_ComeFromTheOpenSlotsChainOnly(int slot)
    {
        const int Slots = 3;
        OnEveryAdapter(
            d =>
            {
                using DispatchScene scene = new(d);
                Assert.True(d.Device.BeginFrame(slot).IsSuccess, d.Name);
                int[] before = [.. Enumerable.Range(0, Slots).Select(d.Device.FramePools.PoolCount)];
                int persistent = d.Device.PersistentPools.PoolCount;

                for (int i = 0; i < 300; i++)
                {
                    _ = scene.Group(scene.B, BindGroupLifetime.Frame);
                }

                int[] after = [.. Enumerable.Range(0, Slots).Select(d.Device.FramePools.PoolCount)];
                Assert.True(after[slot] > before[slot], $"{d.Name}: slot {slot}'s chain didn't grow");
                Assert.Equal(before.Where((_, s) => s != slot), after.Where((_, s) => s != slot));
                Assert.Equal(persistent, d.Device.PersistentPools.PoolCount);
                Assert.True(d.Device.Execute(Empty(slot)).IsSuccess && d.Device.WaitIdle().IsSuccess, d.Name);
            },
            Slots);
    }

    // A layout id that isn't live is the internal error StaleLayout, with no driver call and no group.
    [Fact]
    public void BindGroups_DestroyedLayout_ReturnsStaleLayoutWithoutDriverCall()
    {
        OnEveryAdapter(d =>
        {
            ulong layout = d.Created(d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.StorageBuffer) } }));
            ulong buffer = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Storage }, BackendMemory.DeviceLocal)).Id;
            BindGroupLayoutHandle handle = d.Handles.GroupLayout(layout);
            d.Device.Destroy(BackendObjectKind.BindGroupLayout, layout);
            BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(d.Handles.Buffer(buffer)))];
            VulkanFaultInjector faults = ArmEveryCall(d);

            Result<ulong> stale = d.Device.CreateBindGroup(new BindGroupDescription { Layout = handle, Entries = entries });

            VulkanCall[] made = [.. Enum.GetValues<VulkanCall>().Where(call => !StillArmed(faults, call))];
            d.Gate.Faults = null;
            Assert.Equal((ErrorKind.Native, VulkanDevice.StaleLayout), (stale.Error.Kind, stale.Error.Message));
            Assert.True(made.Length == 0, $"{d.Name}: called {string.Join(", ", made)}");
            Assert.Equal(0, d.Device.Context.BindGroups.Count);
            d.Device.Destroy(BackendObjectKind.Buffer, buffer);
        });
    }

    [Fact]
    public void Frames_RealDevice_NewSlotsCompleteAndWaitIdleWaits()
    {
        OnEveryAdapter(d =>
        {
            Assert.True(d.Device.IsFrameComplete(1).Value, d.Name);
            Assert.True(d.Device.WaitForFrame(1).IsSuccess, d.Name);
            Assert.True(d.Device.BeginFrame(1).IsSuccess && d.Device.Execute(Empty(1)).IsSuccess, d.Name);
            Assert.True(d.Device.WaitIdle().IsSuccess, d.Name);
            Assert.True(d.Device.IsFrameComplete(1).Value, d.Name);
        });
    }

    // GpuTimeout has no upper bound: TimeSpan.MaxValue saturates instead of wrapping to a negative wait, which the frame
    // slots would refuse with an exception.
    [Fact]
    public void Frames_MaxTimeout_Saturates()
    {
        foreach (GpuDevices.Adapter adapter in fixture.Raw.Presenting())
        {
            using TestDevice d = new(fixture.Raw.Instance, adapter, timeout: TimeSpan.MaxValue);

            Assert.True(d.Device.BeginFrame(0).IsSuccess && d.Device.Execute(Empty(0)).IsSuccess, d.Name);
            Assert.True(d.Device.WaitForFrame(0).IsSuccess && d.Device.WaitIdle().IsSuccess, d.Name);
        }
    }

    [Theory]
    [InlineData(5_000_000_000L / 100, 5_000_000_000L)]
    [InlineData(1L, 100L)]
    [InlineData(long.MaxValue / 100, long.MaxValue / 100 * 100)]
    [InlineData((long.MaxValue / 100) + 1, long.MaxValue)]
    [InlineData(long.MaxValue, long.MaxValue)]
    public void ToNanoseconds_Ticks_SaturatesAtLongMax(long ticks, long nanoseconds)
    {
        Assert.Equal(unchecked((nint)nanoseconds), VulkanDevice.ToNanoseconds(TimeSpan.FromTicks(ticks)));
    }

    private static FramePlan Empty(int slot) => GraphicsInternals.NewFramePlan(slot, 0, [], []);

    private static void RunFrameWithGroup(TestDevice d, BindGroupLayoutHandle layout, BindGroupEntry[] entries, int frame)
    {
        int slot = frame % TestDevice.FramesInFlight;
        bool ok = d.Device.WaitForFrame(slot).IsSuccess;
        ok &= d.Device.BeginFrame(slot).IsSuccess;
        ok &= d.Device.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = entries, Lifetime = BindGroupLifetime.Frame }).IsSuccess;
        ok &= d.Device.Execute(GraphicsInternals.NewFramePlan(slot, frame, [], [])).IsSuccess;
        ok &= d.Device.IsFrameComplete(slot).IsSuccess;

        // Only every 10th frame drains the device, so the others wait on a frame still in flight.
        if (frame % 10 == 9)
        {
            ok &= d.Device.WaitIdle().IsSuccess;
        }

        if (!ok)
        {
            Assert.Fail($"{d.Name}: frame {frame} failed");
        }
    }

    // The dispatch shader on two layouts that differ in their push-constant range, two storage buffers and a readback.
    private sealed class DispatchScene : IDisposable
    {
        private readonly TestDevice _d;
        private readonly ulong _groupLayout;
        private readonly ulong _layout1;
        private readonly ulong _layout2;
        private readonly ulong _module;
        private readonly BackendBuffer _readback;

        public DispatchScene(TestDevice d)
        {
            _d = d;
            _groupLayout = d.Created(d.Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.StorageBuffer) } }));
            BindGroupLayoutHandle[] groups = [d.Handles.GroupLayout(_groupLayout)];
            _layout1 = d.Created(d.Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = groups, PushConstants = new(ShaderStages.Compute, 20) }));
            _layout2 = d.Created(d.Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = groups, PushConstants = new(ShaderStages.Compute, 32) }));
            _module = d.Created(d.Device.CreateShaderModule(TestShaders.Module(TestShaders.Dispatch)));
            ShaderModuleHandle module = d.Handles.Module(_module);
            First = d.Created(d.Device.CreateComputePipeline(new ComputePipelineDescription { Layout = d.Handles.PipelineLayout(_layout1), Compute = new ShaderStage(module, "main") }));
            Second = d.Created(d.Device.CreateComputePipeline(new ComputePipelineDescription { Layout = d.Handles.PipelineLayout(_layout2), Compute = new ShaderStage(module, "main") }));
            A = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = DispatchBytes, Usage = BufferUsage.Storage | BufferUsage.CopySource }, BackendMemory.DeviceLocal)).Id;
            B = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = DispatchBytes, Usage = BufferUsage.Storage | BufferUsage.CopySource }, BackendMemory.DeviceLocal)).Id;
            _readback = d.Created(d.Device.CreateBuffer(new BufferDescription { Size = 2 * DispatchBytes, Usage = BufferUsage.CopyDestination }, BackendMemory.HostReadback));
            PersistentGroup = Group(A, BindGroupLifetime.Persistent);
        }

        public ulong First { get; }

        public ulong Second { get; }

        public ulong A { get; }

        public ulong B { get; }

        public ulong PersistentGroup { get; }

        public ulong Group(ulong buffer, BindGroupLifetime lifetime)
        {
            BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(_d.Handles.Buffer(buffer)))];
            return _d.Created(_d.Device.CreateBindGroup(new BindGroupDescription { Layout = _d.Handles.GroupLayout(_groupLayout), Entries = entries, Lifetime = lifetime }));
        }

        public void Barrier(PlanBuilder plan, ResourceState before, ResourceState after)
        {
            ResourceTransition[] transitions =
            [
                new() { Resource = A, Before = before, BeforeStages = ShaderStages.Compute, After = after, AfterStages = ShaderStages.Compute },
                new() { Resource = B, Before = before, BeforeStages = ShaderStages.Compute, After = after, AfterStages = ShaderStages.Compute },
                new() { Resource = _readback.Id, Before = ResourceState.Undefined, After = ResourceState.CopyDestination },
            ];
            plan.Add(CommandKind.Barrier, new BarrierCommand { Count = transitions.Length }, (ReadOnlySpan<ResourceTransition>)transitions);
        }

        // The pipeline, then its group (set again after every pipeline), five push-constant words from a base, a dispatch.
        public static void Dispatch(PlanBuilder plan, ulong pipeline, ulong group, int groups, uint baseWord)
        {
            uint[] words = [baseWord, baseWord + 1, baseWord + 2, baseWord + 3, baseWord + 4];
            plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = pipeline, IsCompute = true })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = group })
                .Add(CommandKind.PushConstants, new PushConstantsCommand { Stages = ShaderStages.Compute, Offset = 0, Size = 20 }, (ReadOnlySpan<byte>)System.Runtime.InteropServices.MemoryMarshal.AsBytes(words.AsSpan()))
                .Add(CommandKind.Dispatch, new DispatchCommand { GroupCountX = groups, GroupCountY = 1, GroupCountZ = 1 });
        }

        public void CopyToReadback(PlanBuilder plan) =>
            plan.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = A, Destination = _readback.Id, Size = DispatchBytes })
                .Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = B, Destination = _readback.Id, DestinationOffset = DispatchBytes, Size = DispatchBytes });

        public unsafe uint[] ReadBack() =>

            // Sound: the readback buffer is mapped persistently, 2 * DispatchBytes long, and the frame has completed.
            new ReadOnlySpan<uint>((void*)_readback.MappedPointer, 2 * DispatchWords).ToArray();

        public void Dispose()
        {
            Assert.True(_d.Device.WaitIdle().IsSuccess, _d.Name);
            _d.Device.Destroy(BackendObjectKind.BindGroup, PersistentGroup);
            _d.Device.Destroy(BackendObjectKind.ComputePipeline, First);
            _d.Device.Destroy(BackendObjectKind.ComputePipeline, Second);
            _d.Device.Destroy(BackendObjectKind.ShaderModule, _module);
            _d.Device.Destroy(BackendObjectKind.PipelineLayout, _layout1);
            _d.Device.Destroy(BackendObjectKind.PipelineLayout, _layout2);
            _d.Device.Destroy(BackendObjectKind.BindGroupLayout, _groupLayout);
            _d.Device.Destroy(BackendObjectKind.Buffer, A);
            _d.Device.Destroy(BackendObjectKind.Buffer, B);
            _d.Device.Destroy(BackendObjectKind.Buffer, _readback.Id);
        }
    }
}
