using System;
using System.Linq;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Descriptors;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// The frame recorder's loop (docs/design/graphics-vulkan.md section 10, "Barriers and layouts", its "Render passes"
/// bullet, and section 13, rule 3): kinds it doesn't record stop it with the internal error and nothing after them,
/// resolved acquired images must match the plan's, an empty plan records nothing, a malformed stream throws, and neither
/// successes nor failures allocate; and on every suitable real adapter of one shared validated
/// instance passes that clear the target and draw the triangles, validation-clean and read back, and 1,000 frames of 100
/// draws that allocate nothing.
/// </summary>
public sealed unsafe class FrameRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly VkCommandBuffer _commands = new(0x7200);

    private static nint Timeout => unchecked((nint)WaitNanoseconds);

    /// <summary>The kinds this recorder records.</summary>
    internal static readonly CommandKind[] Handled =
    [
        CommandKind.BeginRenderPass, CommandKind.EndRenderPass, CommandKind.SetPipeline, CommandKind.SetBindGroup, CommandKind.SetVertexBuffer,
        CommandKind.SetIndexBuffer, CommandKind.SetViewport, CommandKind.SetScissor, CommandKind.Draw, CommandKind.DrawIndexed,
        CommandKind.BeginComputePass, CommandKind.EndComputePass, CommandKind.PushConstants, CommandKind.Dispatch, CommandKind.PushDebugGroup,
        CommandKind.PopDebugGroup, CommandKind.CopyBufferToBuffer, CommandKind.CopyBufferToTexture, CommandKind.CopyTextureToBuffer,
        CommandKind.CopyTextureToTexture, CommandKind.Barrier,
    ];

    /// <summary>Every kind but the ones this recorder records.</summary>
    public static TheoryData<CommandKind> UnhandledKinds => new(Enum.GetValues<CommandKind>().Except(Handled));

    // AC5: inside an open pass, an unhandled record stops the recording with the internal error; the pass's begin was
    // recorded, and neither that record nor the end after it was.
    [Theory]
    [MemberData(nameof(UnhandledKinds))]
    public void UnhandledKind_Fails(CommandKind kind)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]).AddDefault(kind).EndPass();
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, FrameRecorder.UnhandledKind), (result.Error.Kind, result.Error.Message));
        Assert.Equal([typeof(RecordingCommands.Begin), typeof(RecordingCommands.Viewport), typeof(RecordingCommands.Scissor)], native.Calls.Select(c => c.GetType()));
    }

    // The theory's table is what a later issue records: the swapchain clear.
    [Fact]
    public void UnhandledKinds_AreTheIssuesList()
    {
        Assert.Equal([CommandKind.ClearSwapchainImage], UnhandledKinds.Select(row => row.Data));
        Assert.Equal(22, Enum.GetValues<CommandKind>().Length);
    }

    // The resolved images must match the plan's acquired list one to one; a mismatch throws before anything is recorded
    // and leaves the readback flag as the last call set it.
    [Fact]
    public void Record_AcquiredLengthMismatch_ThrowsBeforeRecording()
    {
        FakeObjects objects = new();
        ulong readback = objects.AddBuffer(0x3402, BackendMemory.HostReadback);
        using PlanBuilder copy = new();
        copy.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = objects.AddBuffer(0x3401), Destination = readback, Size = 4 });
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);
        Assert.True(recorder.Record(_commands, copy.Plan, objects.Context).IsSuccess);
        native.Calls.Clear();
        FrameRecorder.AcquiredImage image = new(new VkImage(0x4100), new VkImageView(0x5100), new VkExtent2D(8, 8));
        byte[] stream = copy.Commands.ToArray();

        ArgumentException none = Assert.Throws<ArgumentException>(() => recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, [new SwapchainImageUse(1, 0)]), objects.Context));
        ArgumentException extra = Assert.Throws<ArgumentException>(() => recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), objects.Context, [image]));

        Assert.Equal(("acquired", "acquired"), (none.ParamName, extra.ParamName));
        Assert.Empty(native.Calls);
        Assert.True(recorder.WroteHostReadback);
    }

    [Fact]
    public void Record_EmptyPlan_RecordsNothing()
    {
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, default(FramePlan), new FakeObjects().Context).IsSuccess);

        Assert.Empty(native.Calls);
    }

    // A truncated record is the reader's InvalidOperationException, after the records before it were recorded.
    [Fact]
    public void Record_MalformedStream_ThrowsAfterEarlierRecords()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]).EndPass();
        byte[] stream = [.. plan.Commands, 1, 2, 3, 4];
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);

        Assert.Throws<InvalidOperationException>(() => recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), objects.Context));

        Assert.Equal(4, native.Calls.Count);
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new FrameRecorder((FrameRecorder.INative)null!)).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new FrameRecorder((Vulkan.Devices.VulkanDeviceCore)null!)).ParamName);
    }

    // A pass with only a clear, through the real seam: the begin's clear fills the whole target and the end lets the copy
    // and the submit run validation-clean. Without the begin nothing clears the target; without the end the copy runs
    // inside the pass, which validation reports.
    [Fact]
    [Trait("Category", "Gpu")]
    public void ClearPass_RecordsAndClears()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using PlanBuilder plan = new();
            plan.BeginPass([scene.Attachment]).EndPass();
            FrameRecorder recorder = new(gpu.Core);

            uint[] pixels = scene.Render(commands => Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess));

            Assert.True(Array.TrueForAll(pixels, p => p == TriangleScene.Clear), $"{gpu.Name}: {pixels.Count(p => p != TriangleScene.Clear)} pixels aren't the clear color");
        });
    }

    // The real seam's pass calls observed through the driver: the begin's clear fills the corners, the reset viewport and
    // scissor let the raw draw run validation-clean (a draw with either dynamic state unset is a validation error) and put
    // the triangle where the flipped full viewport puts it, and the end lets the copy and the submit run clean.
    [Fact]
    [Trait("Category", "Gpu")]
    public void ClearPass_WithRawDraw_RecordsAndRendersCleanly()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using PlanBuilder begin = new();
            using PlanBuilder end = new();
            begin.BeginPass([scene.Attachment]);
            end.EndPass();
            FrameRecorder recorder = new(gpu.Core);

            uint[] pixels = scene.Render(commands =>
            {
                Assert.True(recorder.Record(commands, begin.Plan, scene.Context).IsSuccess);
                scene.DrawRaw(commands);
                Assert.True(recorder.Record(commands, end.Plan, scene.Context).IsSuccess);
            });

            AssertTriangle(gpu, pixels, red: true, green: false);
        });
    }

    // AC1: a whole frame through the recorder and the real seam. The red triangle is a draw of the vertex buffer bound at
    // its vertices' offset (offset 0 holds zeros, which draw nothing visible); the green one an indexed draw through the
    // 16-bit indices at their offset (offset 0 holds index 0 three times), after a full viewport and a scissor ending at
    // row 48. Validation reports a draw with no vertex buffer, index buffer, viewport or scissor bound; a pipeline that
    // writes no color is bound (raw) before the frame, so a pipeline record that binds nothing leaves the triangles out.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Triangle_RecordsAndRendersCleanly()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using PlanBuilder plan = new();
            plan.BeginPass([scene.Attachment])
                .Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = scene.Pipeline })
                .Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Slot = 0, Buffer = scene.VertexBuffer, Offset = TriangleScene.VertexOffset })
                .Add(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3) })
                .Add(CommandKind.SetViewport, new SetViewportCommand { Viewport = new Viewport(0, 0, TriangleScene.Size, TriangleScene.Size) })
                .Add(CommandKind.SetScissor, new SetScissorCommand { Scissor = new ScissorRect(0, 0, TriangleScene.Size, 48) })
                .Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = IndexFormat.Uint16, Buffer = scene.IndexBuffer, Offset = TriangleScene.IndexOffset })
                .Add(CommandKind.DrawIndexed, new DrawIndexedCommand { Arguments = new DrawIndexedArguments(3) })
                .EndPass();
            FrameRecorder recorder = new(gpu.Core);

            uint[] pixels = scene.Render(commands =>
            {
                scene.BindSilentRaw(commands);
                Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess);
            });

            AssertTriangle(gpu, pixels, red: true, green: true, greenScissored: true);
        });
    }

    // AC4: 1,000 frames of 100 draws (50 of each kind) with every recorded kind, through the real seam: a compute
    // pipeline and its two bind groups, then a pass with the triangle pipeline, both buffers, a viewport and a scissor.
    // The two warm-up frames are the measured frame once per slot (the JIT, the slots' first use).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Record_DoesNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            using TriangleScene scene = new(gpu);
            using BindingScene bindings = new(gpu);
            using PersistentPools pools = new(gpu.Core, gpu.Gate);
            BindGroupWriter writer = new(gpu.Core);
            PersistentPools.PooledSet set0 = pools.Allocate(bindings.SetLayout(0)).Value;
            PersistentPools.PooledSet set1 = pools.Allocate(bindings.SetLayout(1)).Value;
            Assert.True(writer.Write(set0.Set, BindingScene.Set0, bindings.Set0Entries, bindings.Tables).IsSuccess && writer.Write(set1.Set, BindingScene.Set1, bindings.Set1Entries, bindings.Tables).IsSuccess);
            ObjectTable<PipelineCache.Entry> compute = new();
            ObjectTable<PersistentPools.PooledSet> groups = new();
            ulong pipeline = compute.Add(new PipelineCache.Entry(DrawRecorderTests.CreatePipeline(gpu.Core.Device, bindings), bindings.PipelineLayout, null));
            RecorderContext context = scene.Context with { ComputePipelines = compute, BindGroups = groups };
            using PlanBuilder plan = new();
            plan.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = pipeline, IsCompute = true })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 0, BindGroup = groups.Add(set0) })
                .Add(CommandKind.SetBindGroup, new SetBindGroupCommand { Index = 1, BindGroup = groups.Add(set1) })
                .BeginPass([scene.Attachment])
                .Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = scene.Pipeline })
                .Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Buffer = scene.VertexBuffer, Offset = TriangleScene.VertexOffset })
                .Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Format = IndexFormat.Uint16, Buffer = scene.IndexBuffer, Offset = TriangleScene.IndexOffset })
                .Add(CommandKind.SetViewport, new SetViewportCommand { Viewport = new Viewport(0, 0, TriangleScene.Size, TriangleScene.Size) })
                .Add(CommandKind.SetScissor, new SetScissorCommand { Scissor = new ScissorRect(0, 0, TriangleScene.Size, TriangleScene.Size) });
            for (int i = 0; i < 50; i++)
            {
                plan.Add(CommandKind.Draw, new DrawCommand { Arguments = new DrawArguments(3) })
                    .Add(CommandKind.DrawIndexed, new DrawIndexedCommand { Arguments = new DrawIndexedArguments(3) });
            }

            plan.EndPass();
            FrameRecorder recorder = new(gpu.Core);
            FramePlan frame = plan.Plan;
            bool ok = true;
            long start = 0;
            for (int i = 0; i < 1_002; i++)
            {
                if (i == 2)
                {
                    start = GC.GetAllocatedBytesForCurrentThread();
                }

                int slot = i % 2;
                ok &= scene.Slots.Wait(slot, Timeout).IsSuccess;
                ok &= scene.Slots.Begin(slot).IsSuccess;
                Result<CommandBuffer> commands = scene.Slots.BeginRecording(slot);
                ok &= commands.IsSuccess;
                VkCommandBuffer handle = commands.IsSuccess ? commands.Value.Handle : default;
                scene.PrepareTarget(handle);
                ok &= recorder.Record(handle, frame, context).IsSuccess;
                ok &= scene.Slots.Submit(slot, [], []).IsSuccess;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            Assert.True(ok, $"{gpu.Name}: a frame failed");
            Assert.True(allocated == 0, $"{gpu.Name}: 1,000 frames allocated {allocated} bytes");
            Assert.True(scene.Slots.WaitIdle(Timeout).IsSuccess);
            Assert.True(compute.TryRemove(pipeline, out PipelineCache.Entry entry));
            gpu.Core.Device.PInvoke.vkDestroyPipeline.Invoke(gpu.Core.Device.Handle, entry.Pipeline, null);
            Assert.True(pools.Free(set0).IsSuccess && pools.Free(set1).IsSuccess);
        });
    }

    // The documented allocation-free failures, and successes over every recorded kind, on the host with a seam that does
    // nothing and labels on: each stream is recorded once to warm up, then 100 times in the measured window.
    [Fact]
    public void Record_SuccessAndFailures_DoNotAllocate()
    {
        FakeObjects objects = new();
        (ulong view, _, ulong texture) = objects.AddView(8, 8);
        AttachmentCommand color = PassRecorderTests.Color(view);
        ulong readback = objects.AddBuffer(0x3402, BackendMemory.HostReadback);
        ulong pipeline = objects.AddPipeline(false, 0x3001, 0x3101);
        ulong compute = objects.AddPipeline(true, 0x3002, 0x3102);
        ulong group = objects.AddBindGroup(0x3201, 0x3301);
        ulong buffer = objects.AddBuffer(0x3401);
        PushConstantsCommand push = new() { Stages = ShaderStages.Compute, Size = 4 };
        DebugGroupCommand group1 = new() { Label = GraphicsInternals.AddLabel(objects.Objects, 1, "Frame ü") };
        CopyBufferTextureCommand rows = new() { Buffer = readback, BytesPerRow = 256, Texture = texture, Region = new TextureRegion(0, 0, 8, 8) };
        const int Successes = 4;
        byte[][] streams =
        [
            Stream(p => p.BeginPass([color], color).Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = pipeline }).Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = group })
                .Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Buffer = buffer }).Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Buffer = buffer })
                .AddDefault(CommandKind.SetViewport).AddDefault(CommandKind.SetScissor).AddDefault(CommandKind.Draw).AddDefault(CommandKind.DrawIndexed).EndPass()),
            Stream(p => p.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = compute, IsCompute = true }).AddDefault(CommandKind.BeginComputePass)
                .Add(CommandKind.PushConstants, push, (ReadOnlySpan<byte>)[1, 2, 3, 4]).AddDefault(CommandKind.Dispatch).AddDefault(CommandKind.EndComputePass)),
            Stream(p => p.Add(CommandKind.PushDebugGroup, group1).Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = 1, Label = group1.Label }, (ReadOnlySpan<AttachmentCommand>)[color])
                .AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.PopDebugGroup).EndPass().Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = group1.Label })
                .AddDefault(CommandKind.EndComputePass).Add(CommandKind.PopDebugGroup, group1)),
            Stream(p => p.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = buffer, Destination = readback, Size = 4 }).Add(CommandKind.CopyBufferToTexture, rows)
                .Add(CommandKind.CopyTextureToBuffer, rows).Add(CommandKind.CopyTextureToTexture, new CopyTextureToTextureCommand { Source = texture, Destination = texture, SourceRegion = new TextureRegion(0, 0, 1, 1) })),
            Stream(p => p.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = buffer, Destination = 999 })),
            Stream(p => p.Add(CommandKind.CopyTextureToBuffer, rows with { Texture = 999 })),
            Stream(p => p.AddDefault(CommandKind.Dispatch)),
            Stream(p => p.Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = 2 }, (ReadOnlySpan<AttachmentCommand>)[color])),
            Stream(p => p.BeginPass([color with { View = 999 }])),
            Stream(p => p.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = 999 })),
            Stream(p => p.Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = group })),
            Stream(p => p.AddDefault(CommandKind.Draw)),
            Stream(p => p.AddDefault(CommandKind.DrawIndexed)),
            Stream(p => p.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = pipeline }).Add(CommandKind.SetBindGroup, new SetBindGroupCommand { BindGroup = 999 })),
            Stream(p => p.Add(CommandKind.SetVertexBuffer, new SetVertexBufferCommand { Buffer = 999 })),
            Stream(p => p.Add(CommandKind.SetIndexBuffer, new SetIndexBufferCommand { Buffer = 999 })),
            Stream(p => p.AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.Dispatch)),
            Stream(p => p.AddDefault(CommandKind.EndComputePass)),
            Stream(p => p.Add(CommandKind.PushConstants, push, (ReadOnlySpan<byte>)[1, 2, 3, 4])),
            Stream(p => p.Add(CommandKind.SetPipeline, new SetPipelineCommand { Pipeline = compute, IsCompute = true }).Add(CommandKind.PushConstants, push, (ReadOnlySpan<byte>)[1, 2])),
            Stream(p => p.AddDefault(CommandKind.PopDebugGroup)),
            Stream(p => p.Add(CommandKind.PushDebugGroup, group1)),
            Stream(p => p.AddDefault(CommandKind.BeginComputePass).Add(CommandKind.PushDebugGroup, group1).AddDefault(CommandKind.EndComputePass)),
            Stream(p => p.BeginPass([color]).Add(CommandKind.PushDebugGroup, group1).EndPass()),
        ];
        FrameRecorder recorder = new(new NullCommands(), labels: true);
        RecorderContext context = objects.Context;
        int failures = 0;
        foreach (byte[] stream in streams)
        {
            failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), context).IsFailure ? 1 : 0;
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            foreach (byte[] stream in streams)
            {
                failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, []), context).IsFailure ? 1 : 0;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
        Assert.Equal(101 * (streams.Length - Successes), failures);
    }

    private static byte[] Stream(Func<PlanBuilder, PlanBuilder> build)
    {
        using PlanBuilder plan = new();
        return build(plan).Commands.ToArray();
    }

    // The red triangle (left half, apex up) and the green one (right half), each checked inside and at a point outside
    // it, mirrored top to bottom, so a viewport that isn't flipped fails; the corners and the top middle are the clear color.
    // A scissor ending at row 48 clears the green triangle's lower point (40, 56).
    internal static void AssertTriangle(Gpu gpu, uint[] pixels, bool red, bool green, bool greenScissored = false)
    {
        (int X, int Y, uint Expected)[] samples =
        [
            (0, 0, TriangleScene.Clear), (63, 0, TriangleScene.Clear), (0, 63, TriangleScene.Clear), (63, 63, TriangleScene.Clear), (32, 2, TriangleScene.Clear),
            (16, 40, red ? TriangleScene.Red : TriangleScene.Clear), (8, 56, red ? TriangleScene.Red : TriangleScene.Clear), (8, 7, TriangleScene.Clear),
            (48, 40, green ? TriangleScene.Green : TriangleScene.Clear), (40, 56, green && !greenScissored ? TriangleScene.Green : TriangleScene.Clear), (40, 7, TriangleScene.Clear),
        ];
        foreach ((int x, int y, uint expected) in samples)
        {
            uint actual = TriangleScene.Pixel(pixels, x, y);
            Assert.True(expected == actual, $"{gpu.Name}: pixel ({x}, {y}) is 0x{actual:X8}, expected 0x{expected:X8}");
        }
    }

    /// <summary>A seam that does nothing, for the host allocation rows.</summary>
    internal sealed class NullCommands : FrameRecorder.INative
    {
        public void BeginRendering(VkCommandBuffer commands, VkRenderingInfo* info)
        {
        }

        public void EndRendering(VkCommandBuffer commands)
        {
        }

        public void SetViewport(VkCommandBuffer commands, VkViewport* viewport)
        {
        }

        public void SetScissor(VkCommandBuffer commands, VkRect2D* scissor)
        {
        }

        public void BindPipeline(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipeline pipeline)
        {
        }

        public void BindDescriptorSet(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipelineLayout layout, int index, VkDescriptorSet* set)
        {
        }

        public void BindVertexBuffer(VkCommandBuffer commands, int slot, VkBuffer* buffer, Brutal.ByteSize64* offset)
        {
        }

        public void BindIndexBuffer(VkCommandBuffer commands, VkBuffer buffer, Brutal.ByteSize64 offset, VkIndexType type)
        {
        }

        public void Draw(VkCommandBuffer commands, int vertexCount, int instanceCount, int firstVertex, int firstInstance)
        {
        }

        public void DrawIndexed(VkCommandBuffer commands, int indexCount, int instanceCount, int firstIndex, int vertexOffset, int firstInstance)
        {
        }

        public void PushConstants(VkCommandBuffer commands, VkPipelineLayout layout, VkShaderStageFlags stages, int offset, int size, byte* values)
        {
        }

        public void Dispatch(VkCommandBuffer commands, int groupCountX, int groupCountY, int groupCountZ)
        {
        }

        public void BeginLabel(VkCommandBuffer commands, VkDebugUtilsLabelEXT* label)
        {
        }

        public void EndLabel(VkCommandBuffer commands)
        {
        }

        public void CopyBuffer(VkCommandBuffer commands, VkCopyBufferInfo2* info)
        {
        }

        public void CopyBufferToImage(VkCommandBuffer commands, VkCopyBufferToImageInfo2* info)
        {
        }

        public void CopyImageToBuffer(VkCommandBuffer commands, VkCopyImageToBufferInfo2* info)
        {
        }

        public void CopyImage(VkCommandBuffer commands, VkCopyImageInfo2* info)
        {
        }

        public void PipelineBarrier(VkCommandBuffer commands, VkDependencyInfo* dependency)
        {
        }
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
