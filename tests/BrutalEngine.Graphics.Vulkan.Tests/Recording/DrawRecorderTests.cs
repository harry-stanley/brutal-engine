using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Descriptors;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The state and draw records (docs/design/graphics-vulkan.md section 10, and section 13, rule 3) over the recording seam
/// and made-up tables: each kind's one call with its payload's values, the pipeline table its kind names, the bind group
/// on the last pipeline's layout and bind point, and the ids that aren't live; and on every suitable real adapter of one
/// shared validated instance the bind group binds a dispatch of the cooked bindings shader reads, validation-clean.
/// </summary>
public sealed unsafe class DrawRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);
    private static readonly VkCommandBuffer _commands = new(0x7300);

    public static TheoryData<string> Kinds => new("GraphicsPipeline", "ComputePipeline", "GraphicsBindGroup", "ComputeBindGroup", "VertexBuffer", "IndexBuffer16", "IndexBuffer32", "Viewport", "Scissor", "Draw", "DrawIndexed");

    // AC2: each kind's record becomes its one call with the payload's values (after the pipeline record a bind group or a
    // draw needs). Bind points GRAPHICS 0, COMPUTE 1; index types UINT16 0, UINT32 1 (the Vulkan specification's values). The
    // viewport is flipped: y = 2 + 40, height = -40.
    [Theory]
    [MemberData(nameof(Kinds))]
    public void EachKind_RecordsPayload(string kind)
    {
        FakeObjects objects = new();
        ulong graphics = objects.AddPipeline(compute: false, 0x3001, 0x3101);
        ulong compute = objects.AddPipeline(compute: true, 0x3002, 0x3102);
        ulong group = objects.AddBindGroup(0x3201, 0x3301);
        ulong buffer = objects.AddBuffer(0x3401);
        using PlanBuilder plan = new();
        (Action Add, object Expected) row = kind switch
        {
            "GraphicsPipeline" => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = graphics }), new RecordingCommands.Pipeline(_commands, VkPipelineBindPoint.Graphics, new VkPipeline(0x3001))),
            "ComputePipeline" => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = compute, IsCompute = true }), new RecordingCommands.Pipeline(_commands, VkPipelineBindPoint.Compute, new VkPipeline(0x3002))),
            "GraphicsBindGroup" => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = graphics }).Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 2, BindGroup = group }), new RecordingCommands.Set(_commands, VkPipelineBindPoint.Graphics, new VkPipelineLayout(0x3101), 2, new VkDescriptorSet(0x3301))),
            "ComputeBindGroup" => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = compute, IsCompute = true }).Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 1, BindGroup = group }), new RecordingCommands.Set(_commands, VkPipelineBindPoint.Compute, new VkPipelineLayout(0x3102), 1, new VkDescriptorSet(0x3301))),
            "VertexBuffer" => (() => plan.Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = 3, Buffer = buffer, Offset = 48 }), new RecordingCommands.VertexBuffer(_commands, 3, new VkBuffer(0x3401), 48)),
            "IndexBuffer16" => (() => plan.Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = IndexFormat.Uint16, Buffer = buffer, Offset = 64 }), new RecordingCommands.IndexBuffer(_commands, new VkBuffer(0x3401), 64, 0)),
            "IndexBuffer32" => (() => plan.Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = IndexFormat.Uint32, Buffer = buffer, Offset = 128 }), new RecordingCommands.IndexBuffer(_commands, new VkBuffer(0x3401), 128, 1)),
            "Viewport" => (() => plan.Add(CommandKind.SetViewport, new SetViewportCommand { Viewport = new Viewport(1, 2, 30, 40, 0.25f, 0.75f) }), (1f, 42f, 30f, -40f, 0.25f, 0.75f)),
            "Scissor" => (() => plan.Add(CommandKind.SetScissor, new SetScissorCommand { Scissor = new ScissorRect(5, 6, 7, 8) }), (5, 6, 7, 8)),
            "Draw" => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = graphics }).Add(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3, 2, 1, 4) }), new RecordingCommands.DrawCall(_commands, 3, 2, 1, 4)),
            _ => (() => plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = graphics }).Add(CommandKind.DrawIndexed, new DrawIndexedCommand { Arguments = new DrawIndexedArguments(6, 2, 3, -5, 7) }), new RecordingCommands.DrawIndexedCall(_commands, 6, 2, 3, -5, 7)),
        };
        row.Add();
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        object call = native.Calls[^1];
        object actual = call switch
        {
            RecordingCommands.Viewport v when v.Commands.Equals(_commands) => PassRecorderTests.Values(v.Value),
            RecordingCommands.Scissor r when r.Commands.Equals(_commands) => PassRecorderTests.Values(r.Value),
            _ => call,
        };
        Assert.Equal(row.Expected, actual);
        Assert.Equal(kind.Contains("BindGroup", StringComparison.Ordinal) || kind.StartsWith("Draw", StringComparison.Ordinal) ? 2 : 1, native.Calls.Count);
    }

    [Fact]
    public void IndexFormat_HasTwoMembers()
    {
        Assert.Equal([IndexFormat.Uint16, IndexFormat.Uint32], Enum.GetValues<IndexFormat>());
    }

    // A pipeline id not live in the table its kind names (a graphics id read as compute, a compute id read as graphics,
    // a removed id of either kind) is the internal error with no call.
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void SetPipeline_NotLiveInItsTable_IsNativeWithNoCall(bool liveInCompute, bool isCompute)
    {
        FakeObjects objects = new();
        ulong id = objects.AddPipeline(liveInCompute, 0x3001, 0x3101);
        if (liveInCompute == isCompute)
        {
            Assert.True((isCompute ? objects.ComputePipelines : objects.GraphicsPipelines).TryRemove(id, out _));
        }

        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = id, IsCompute = isCompute }).AddDefault(CommandKind.Draw);
        AssertFails(objects, plan, DrawRecorder.StalePipeline);
    }

    // The last pipeline record sets the layout and bind point a later bind group uses: after a compute pipeline and then
    // a graphics one (each with its own layout), the set binds at GRAPHICS on the graphics layout; in the reverse order at
    // COMPUTE on the compute layout.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetBindGroup_AfterSecondPipeline_UsesItsLayoutAndBindPoint(bool computeFirst)
    {
        FakeObjects objects = new();
        ulong graphics = objects.AddPipeline(compute: false, 0x3001, 0x3101);
        ulong compute = objects.AddPipeline(compute: true, 0x3002, 0x3102);
        SetPipelineCommand first = computeFirst ? new() { Pipeline = compute, IsCompute = true } : new() { Pipeline = graphics };
        SetPipelineCommand second = computeFirst ? new() { Pipeline = graphics } : new() { Pipeline = compute, IsCompute = true };
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, first).Add(CommandKind.SetPipeline, second)
            .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 1, BindGroup = objects.AddBindGroup(0x3201, 0x3301) });
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        RecordingCommands.Set expected = computeFirst
            ? new(_commands, VkPipelineBindPoint.Graphics, new VkPipelineLayout(0x3101), 1, new VkDescriptorSet(0x3301))
            : new(_commands, VkPipelineBindPoint.Compute, new VkPipelineLayout(0x3102), 1, new VkDescriptorSet(0x3301));
        Assert.Equal(3, native.Calls.Count);
        Assert.Equal(expected, native.Calls[2]);
    }

    [Fact]
    public void SetBindGroup_BeforeAnyPipeline_IsNativeWithNoCall()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = objects.AddBindGroup(0x3201, 0x3301) });
        AssertFails(objects, plan, DrawRecorder.NoPipeline);
    }

    // The backend's own guard: a draw of either kind before any pipeline record is the internal error with no call, so
    // nothing reaches a driver that would crash on it.
    [Theory]
    [InlineData(CommandKind.Draw)]
    [InlineData(CommandKind.DrawIndexed)]
    public void Draw_BeforeAnyPipeline_IsNativeWithNoCall(CommandKind kind)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Buffer = objects.AddBuffer(0x3401) }).AddDefault(kind).AddDefault(CommandKind.Draw);
        AssertFails(objects, plan, DrawRecorder.NoPipeline, callsBefore: 1);
    }

    // The bound pipeline lasts for one Record call: the next call starts with none.
    [Fact]
    public void SetBindGroup_PipelineFromAnEarlierCall_IsNativeWithNoCall()
    {
        FakeObjects objects = new();
        using PlanBuilder first = new();
        using PlanBuilder second = new();
        first.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) });
        second.Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = objects.AddBindGroup(0x3201, 0x3301) });
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);
        Assert.True(recorder.Record(_commands, first.Plan, objects.Context).IsSuccess);

        Result result = recorder.Record(_commands, second.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, DrawRecorder.NoPipeline), (result.Error.Kind, result.Error.Message));
        Assert.IsType<RecordingCommands.Pipeline>(Assert.Single(native.Calls));
    }

    [Fact]
    public void SetBindGroup_NotLive_IsNativeWithNoCall()
    {
        FakeObjects objects = new();
        ulong group = objects.AddBindGroup(0x3201, 0x3301);
        Assert.True(objects.BindGroups.TryRemove(group, out _));
        using PlanBuilder plan = new();
        plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = objects.AddPipeline(false, 0x3001, 0x3101) }).Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = group }).AddDefault(CommandKind.Draw);
        AssertFails(objects, plan, DrawRecorder.StaleBindGroup, callsBefore: 1);
    }

    [Theory]
    [InlineData(CommandKind.SetVertexBuffer)]
    [InlineData(CommandKind.SetIndexBuffer)]
    public void SetBuffer_NotLive_IsNativeWithNoCall(CommandKind kind)
    {
        FakeObjects objects = new();
        ulong buffer = objects.AddBuffer(0x3401);
        Assert.True(objects.Buffers.TryRemove(buffer, out _));
        using PlanBuilder plan = new();
        if (kind == CommandKind.SetVertexBuffer)
        {
            plan.Add(kind, new SetVertexBufferCommand { Buffer = buffer });
        }
        else
        {
            plan.Add(kind, new SetIndexBufferCommand { Buffer = buffer });
        }

        plan.AddDefault(CommandKind.Draw);
        AssertFails(objects, plan, DrawRecorder.StaleBuffer);
    }

    // The real seam's bind group call observed through the driver: a pipeline record and two bind group records through
    // the recorder (forwarded by a recording seam to the real one), then (raw) the image layouts, the push constants and
    // one dispatch of the cooked bindings shader, which reads both sets. Validation reports a dispatch whose shader reads
    // a set that isn't bound.
    [Fact]
    [Trait("Category", "Gpu")]
    public void BindGroups_ForADispatch_AreValidationClean()
    {
        OnEveryGpu(gpu =>
        {
            using BindingScene scene = new(gpu);
            using PersistentPools pools = new(gpu.Core, gpu.Gate);
            FrameSlots slots = FrameSlots.Create(gpu.Core, 2, new HeapAllocator(), gpu.Gate).Value;
            BindGroupWriter writer = new(gpu.Core);
            PersistentPools.PooledSet set0 = pools.Allocate(scene.SetLayout(0)).Value;
            PersistentPools.PooledSet set1 = pools.Allocate(scene.SetLayout(1)).Value;
            Assert.True(writer.Write(set0.Set, BindingScene.Set0, scene.Set0Entries, scene.Tables).IsSuccess && writer.Write(set1.Set, BindingScene.Set1, scene.Set1Entries, scene.Tables).IsSuccess);
            ObjectTable<PipelineCache.Entry> compute = new();
            ObjectTable<PersistentPools.PooledSet> groups = new();
            VkPipeline handle = CreatePipeline(gpu.Core.Device, scene);
            ulong pipeline = compute.Add(new PipelineCache.Entry(handle, scene.PipelineLayout, null));
            using PlanBuilder plan = new();
            plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = pipeline, IsCompute = true })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 1, BindGroup = groups.Add(set1) })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = groups.Add(set0) });
            RecorderContext context = new(new BackendObjectTable(), scene.Textures.Table, scene.Views.Table, scene.Buffers.Table, new ObjectTable<PipelineCache.Entry>(), compute, groups);

            try
            {
                Assert.True(slots.Wait(0, _timeout).IsSuccess && slots.Begin(0).IsSuccess);
                VkCommandBuffer commands = slots.BeginRecording(0).Value.Handle;
                long errors = fixture.Instance.ValidationErrors;
                PrepareImages(gpu.Core.Device, commands, scene);
                gpu.Core.Device.PInvoke.vkCmdBindPipeline.Invoke(commands, VkPipelineBindPoint.Compute, handle);
                RecordingCommands native = new() { Inner = new FrameRecorder.NativeCommands(gpu.Core.Device) };
                Assert.True(new FrameRecorder(native).Record(commands, plan.Plan, context).IsSuccess);

                // The seam saw the three calls before the dispatch relies on them. The pipeline is also bound raw before
                // the recording, so a pipeline record that binds nothing can't leave the dispatch without one, which
                // crashes drivers rather than failing validation; the triangle row observes the pipeline record.
                Assert.Equal([typeof(RecordingCommands.Pipeline), typeof(RecordingCommands.Set), typeof(RecordingCommands.Set)], native.Calls.Select(c => c.GetType()));
                Dispatch(gpu.Core.Device, commands, scene);

                // Validation reports an unbound set when the dispatch is recorded; stop before the submit, because a
                // driver may crash executing it.
                Assert.True(errors == fixture.Instance.ValidationErrors, $"{gpu.Name}: {string.Join(" | ", fixture.Sink.Entries.TakeLast(2))}");
                Assert.True(slots.Submit(0, [], []).IsSuccess);
            }
            finally
            {
                Assert.True(slots.WaitIdle(_timeout).IsSuccess);
                slots.Dispose();
                gpu.Core.Device.PInvoke.vkDestroyPipeline.Invoke(gpu.Core.Device.Handle, handle, null);
            }

            Assert.True(pools.Free(set0).IsSuccess && pools.Free(set1).IsSuccess);
        });
    }

    private static void AssertFails(FakeObjects objects, PlanBuilder plan, string message, int callsBefore = 0)
    {
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, message), (result.Error.Kind, result.Error.Message));
        Assert.Equal(callsBefore, native.Calls.Count);
    }

    // A compute pipeline from the cooked module on the scene's layout. Slang names every entry point it emits "main".
    internal static VkPipeline CreatePipeline(Device device, BindingScene scene)
    {
        // Sound: the name is a UTF-8 literal with its NUL, and the create info a local, both valid for the call.
        fixed (byte* entry = "main\0"u8)
        {
            VkComputePipelineCreateInfo info = new()
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = scene.Module, Name = entry },
                Layout = scene.PipelineLayout,
            };
            VkPipeline pipeline = default;
            Assert.Equal(VkResult.Success, device.PInvoke.vkCreateComputePipelines.Invoke(device.Handle, default, 1, &info, null, &pipeline));
            return pipeline;
        }
    }

    // The scene's images into the layouts its writes name (contents discarded): the two sampled ones, then the storage one.
    private static void PrepareImages(Device device, VkCommandBuffer commands, BindingScene scene)
    {
        VkImageMemoryBarrier2* images = stackalloc VkImageMemoryBarrier2[3];
        for (int i = 0; i < 3; i++)
        {
            images[i] = new VkImageMemoryBarrier2
            {
                DstStageMask = VkPipelineStageFlags2.ComputeShaderBit,
                DstAccessMask = i == 2 ? VkAccessFlags2.ShaderStorageReadBit | VkAccessFlags2.ShaderStorageWriteBit : VkAccessFlags2.ShaderSampledReadBit,
                OldLayout = VkImageLayout.Undefined,
                NewLayout = i == 2 ? VkImageLayout.General : VkImageLayout.ShaderReadOnlyOptimal,
                SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                Image = scene.Image(i),
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
        }

        VkDependencyInfo dependency = new() { ImageMemoryBarrierCount = 3, ImageMemoryBarriers = images };

        // Sound: the barriers and the dependency are stack locals; the command copies them.
        device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, &dependency);
    }

    // Pushes count 64 and scale 1, then dispatches one group of 64.
    private static void Dispatch(Device device, VkCommandBuffer commands, BindingScene scene)
    {
        uint* push = stackalloc uint[2];
        push[0] = 64;
        push[1] = BitConverter.SingleToUInt32Bits(1f);

        // Sound: the push constants are a stack local; the command copies them.
        device.PInvoke.vkCmdPushConstants.Invoke(commands, scene.PipelineLayout, VkShaderStageFlags.ComputeBit, 0, 8, push);
        device.PInvoke.vkCmdDispatch.Invoke(commands, 1, 1, 1);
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
}
