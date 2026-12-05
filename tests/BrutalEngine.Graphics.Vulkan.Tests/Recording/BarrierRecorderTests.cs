using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Barriers, the swapchain clear and the host-read barrier (docs/design/graphics-vulkan.md sections 5 and 10): over the
/// recording seam, every state's stages, access and layout, the batches of 64, the acquired-image stage rules, the clear's
/// pass, the host-read barrier only after a readback copy, the failures with no call, and recording without allocating;
/// and on every suitable real adapter of one shared validated instance, an upload and readback through barrier records
/// whose values the CPU reads after the fence, validation-clean.
/// </summary>
public sealed unsafe class BarrierRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private const VkPipelineStageFlags2 Attachment = VkPipelineStageFlags2.ColorAttachmentOutputBit;
    private const VkPipelineStageFlags2 Shaders = VkPipelineStageFlags2.VertexShaderBit | VkPipelineStageFlags2.FragmentShaderBit;
    private const VkPipelineStageFlags2 Tests = VkPipelineStageFlags2.EarlyFragmentTestsBit | VkPipelineStageFlags2.LateFragmentTestsBit;
    private static readonly VkCommandBuffer _commands = new(0x7200);
    private static readonly VkExtent2D _extent = new(40, 24);

    /// <summary>The state table of section 10, written from the note, with the shader states used by vertex and fragment shaders.</summary>
    public static TheoryData<ResourceState, VkPipelineStageFlags2, VkAccessFlags2, VkImageLayout> Table => new()
    {
        { ResourceState.Undefined, VkPipelineStageFlags2.None, VkAccessFlags2.None, VkImageLayout.Undefined },
        { ResourceState.CopySource, VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit, VkImageLayout.TransferSrcOptimal },
        { ResourceState.CopyDestination, VkPipelineStageFlags2.CopyBit | VkPipelineStageFlags2.ClearBit | VkPipelineStageFlags2.BlitBit, VkAccessFlags2.TransferWriteBit, VkImageLayout.TransferDstOptimal },
        { ResourceState.VertexBuffer, VkPipelineStageFlags2.VertexAttributeInputBit, VkAccessFlags2.VertexAttributeReadBit, VkImageLayout.Undefined },
        { ResourceState.IndexBuffer, VkPipelineStageFlags2.IndexInputBit, VkAccessFlags2.IndexReadBit, VkImageLayout.Undefined },
        { ResourceState.IndirectBuffer, VkPipelineStageFlags2.DrawIndirectBit, VkAccessFlags2.IndirectCommandReadBit, VkImageLayout.Undefined },
        { ResourceState.UniformRead, Shaders, VkAccessFlags2.UniformReadBit, VkImageLayout.Undefined },
        { ResourceState.StorageRead, Shaders, VkAccessFlags2.ShaderStorageReadBit, VkImageLayout.General },
        { ResourceState.StorageReadWrite, Shaders, VkAccessFlags2.ShaderStorageReadBit | VkAccessFlags2.ShaderStorageWriteBit, VkImageLayout.General },
        { ResourceState.SampledRead, Shaders, VkAccessFlags2.ShaderSampledReadBit, VkImageLayout.ShaderReadOnlyOptimal },
        { ResourceState.ColorTarget, Attachment, VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit, VkImageLayout.ColorAttachmentOptimal },
        { ResourceState.DepthRead, Tests, VkAccessFlags2.DepthStencilAttachmentReadBit, VkImageLayout.DepthStencilReadOnlyOptimal },
        { ResourceState.DepthReadWrite, Tests, VkAccessFlags2.DepthStencilAttachmentReadBit | VkAccessFlags2.DepthStencilAttachmentWriteBit, VkImageLayout.DepthStencilAttachmentOptimal },
        { ResourceState.Present, VkPipelineStageFlags2.None, VkAccessFlags2.None, VkImageLayout.PresentSrcKHR },
    };

    // AC1: one record of a texture leaving the state and a buffer entering it is one call: the image's source side and old
    // layout, and the buffer's destination side, are the table's; the other sides are CopySource's and CopyDestination's.
    // The image covers the transition's mips and layers (not 0) in the color aspect, the buffer all of itself; every
    // barrier ignores queue families and has no chain, and the call has no flags or memory barriers.
    [Theory]
    [MemberData(nameof(Table))]
    public void Record_MapsTable(ResourceState state, VkPipelineStageFlags2 stages, VkAccessFlags2 access, VkImageLayout layout)
    {
        FakeObjects objects = new();
        const ShaderStages Used = ShaderStages.Vertex | ShaderStages.Fragment;
        ResourceTransition[] transitions =
        [
            new() { Resource = objects.AddTexture(0x4001), IsTexture = true, Before = state, BeforeStages = Used, After = ResourceState.CopySource, BaseMipLevel = 1, MipLevelCount = 2, BaseArrayLayer = 2, ArrayLayerCount = 1 },
            new() { Resource = objects.AddBuffer(0x3401), Before = ResourceState.CopyDestination, After = state, AfterStages = Used },
        ];

        (Result result, RecordingCommands native) = Record(objects, transitions);

        Assert.True(result.IsSuccess, result.ToString());
        RecordingCommands.BarrierCall call = Assert.IsType<RecordingCommands.BarrierCall>(Assert.Single(native.Calls));
        Assert.Equal((_commands, (VkDependencyFlags)0, true, 0), (call.Commands, call.Flags, call.NullNext, call.Memory.Length));
        VkImageMemoryBarrier2 image = Assert.Single(call.Images);
        Assert.Equal((stages, access, layout), (image.SrcStageMask, image.SrcAccessMask, image.OldLayout));
        Assert.Equal((VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit, VkImageLayout.TransferSrcOptimal), (image.DstStageMask, image.DstAccessMask, image.NewLayout));
        Assert.Equal(((nint)0x4001, -1, -1, true), (image.Image.VkHandle, image.SrcQueueFamilyIndex, image.DstQueueFamilyIndex, image.Next == null));
        VkImageSubresourceRange range = image.SubresourceRange;
        Assert.Equal((VkImageAspectFlags.ColorBit, 1, 2, 2, 1), (range.AspectMask, range.BaseMipLevel, range.LevelCount, range.BaseArrayLayer, range.LayerCount));
        VkBufferMemoryBarrier2 buffer = Assert.Single(call.Buffers);
        Assert.Equal((VkPipelineStageFlags2.CopyBit | VkPipelineStageFlags2.ClearBit | VkPipelineStageFlags2.BlitBit, VkAccessFlags2.TransferWriteBit), (buffer.SrcStageMask, buffer.SrcAccessMask));
        Assert.Equal((stages, access), (buffer.DstStageMask, buffer.DstAccessMask));
        Assert.Equal(((nint)0x3401, 0UL, ulong.MaxValue, -1, -1, true), (buffer.Buffer.VkHandle, buffer.Offset.Value, buffer.Size.Value, buffer.SrcQueueFamilyIndex, buffer.DstQueueFamilyIndex, buffer.Next == null));
    }

    // A shader state's stages are each side's own: a texture sampled by the fragment shader before and by compute after.
    [Fact]
    public void Record_ShaderStates_UseEachSidesStages()
    {
        FakeObjects objects = new();
        ResourceTransition transition = new() { Resource = objects.AddTexture(0x4001), IsTexture = true, Before = ResourceState.SampledRead, BeforeStages = ShaderStages.Fragment, After = ResourceState.StorageRead, AfterStages = ShaderStages.Compute, MipLevelCount = 1, ArrayLayerCount = 1 };

        VkImageMemoryBarrier2 image = Assert.Single(Single(Record(objects, [transition])).Images);

        Assert.Equal((VkPipelineStageFlags2.FragmentShaderBit, VkPipelineStageFlags2.ComputeShaderBit), (image.SrcStageMask, image.DstStageMask));
    }

    // Depth formats take the depth aspect (0x2); Record_MapsTable pins the color aspect for a color format.
    [Theory]
    [InlineData(TextureFormat.Depth16Unorm)]
    [InlineData(TextureFormat.Depth32Float)]
    public void Record_DepthTexture_UsesDepthAspect(TextureFormat format)
    {
        FakeObjects objects = new();
        ResourceTransition transition = new() { Resource = objects.AddTexture(0x4001, format), IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.DepthReadWrite, MipLevelCount = 1, ArrayLayerCount = 1 };

        VkImageMemoryBarrier2 image = Assert.Single(Single(Record(objects, [transition])).Images);

        Assert.Equal(VkImageAspectFlags.DepthBit, image.SubresourceRange.AspectMask);
    }

    // AC1: 65 transitions, buffers and textures alternating, are two calls: the first 64 in order, then the 65th.
    [Fact]
    public void Record_65Transitions_Batches()
    {
        FakeObjects objects = new();
        ResourceTransition[] transitions = Mixed(objects, 65);

        List<RecordingCommands.BarrierCall> calls = Calls(Record(objects, transitions));

        Assert.Equal(2, calls.Count);
        AssertBatches(transitions, calls);
        Assert.Equal((nint)(0x3400 + 64), Assert.Single(calls[1].Buffers).Buffer.VkHandle);
    }

    // The batch bound is inclusive: 64 transitions are one call, 128 two, 129 three; each call holds its 64 in order.
    [Theory]
    [InlineData(1, 1)]
    [InlineData(64, 1)]
    [InlineData(128, 2)]
    [InlineData(129, 3)]
    public void Record_TransitionCounts_BatchBy64(int count, int calls)
    {
        FakeObjects objects = new();
        ResourceTransition[] transitions = Mixed(objects, count);

        List<RecordingCommands.BarrierCall> recorded = Calls(Record(objects, transitions));

        Assert.Equal(calls, recorded.Count);
        AssertBatches(transitions, recorded);
    }

    // AC2: on the second acquired image (not the first), a transition out of Undefined starts at COLOR_ATTACHMENT_OUTPUT
    // and one to Present ends there with no access, whatever the other state is; a transition touching neither keeps the
    // table. The same transitions on a texture that isn't acquired keep the table: NONE for Undefined and Present.
    [Fact]
    public void AcquiredImage_StageRules()
    {
        FakeObjects objects = new();
        ulong acquired = objects.AddTexture(0x4002);
        ulong other = objects.AddTexture(0x4001);
        (ResourceState Before, ResourceState After)[] pairs =
        [
            (ResourceState.Undefined, ResourceState.ColorTarget), (ResourceState.ColorTarget, ResourceState.Present), (ResourceState.Undefined, ResourceState.CopyDestination),
            (ResourceState.CopyDestination, ResourceState.Present), (ResourceState.Undefined, ResourceState.Present), (ResourceState.ColorTarget, ResourceState.CopySource),
        ];
        ResourceTransition[] transitions = [.. new[] { acquired, other }.SelectMany(id => pairs.Select(p => new ResourceTransition { Resource = id, IsTexture = true, Before = p.Before, After = p.After, MipLevelCount = 1, ArrayLayerCount = 1 }))];
        FrameRecorder.AcquiredImage[] images = [Image(0x4009, 0x5009), Image(0x4002, 0x5002)];

        VkImageMemoryBarrier2[] barriers = Single(Record(objects, transitions, images)).Images;

        const VkPipelineStageFlags2 None = VkPipelineStageFlags2.None;
        const VkPipelineStageFlags2 Copy = VkPipelineStageFlags2.CopyBit | VkPipelineStageFlags2.ClearBit | VkPipelineStageFlags2.BlitBit;
        const VkAccessFlags2 Write = VkAccessFlags2.TransferWriteBit;
        const VkAccessFlags2 Color = VkAccessFlags2.ColorAttachmentReadBit | VkAccessFlags2.ColorAttachmentWriteBit;
        (VkPipelineStageFlags2, VkAccessFlags2, VkPipelineStageFlags2, VkAccessFlags2)[] expected =
        [
            (Attachment, 0, Attachment, Color), (Attachment, Color, Attachment, 0), (Attachment, 0, Copy, Write),
            (Copy, Write, Attachment, 0), (Attachment, 0, Attachment, 0), (Attachment, Color, VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit),
            (None, 0, Attachment, Color), (Attachment, Color, None, 0), (None, 0, Copy, Write),
            (Copy, Write, None, 0), (None, 0, None, 0), (Attachment, Color, VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferReadBit),
        ];
        Assert.Equal(expected, barriers.Select(b => (b.SrcStageMask, b.SrcAccessMask, b.DstStageMask, b.DstAccessMask)));
        Assert.Equal(Enumerable.Repeat(0x4002, 6).Concat(Enumerable.Repeat(0x4001, 6)), barriers.Select(b => (int)b.Image.VkHandle));
        Assert.Equal((VkImageLayout.ColorAttachmentOptimal, VkImageLayout.PresentSrcKHR), (barriers[1].OldLayout, barriers[1].NewLayout));
    }

    // A count below 1 or different from the trailing part is malformed, with no call.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(2, 1)]
    [InlineData(1, 2)]
    public void Record_MalformedCount_FailsWithNoCall(int count, int trailing)
    {
        FakeObjects objects = new();
        ResourceTransition[] transitions = Mixed(objects, trailing);
        using PlanBuilder plan = new();
        plan.Add(CommandKind.Barrier, new BarrierCommand { Count = count }, (ReadOnlySpan<ResourceTransition>)transitions);
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, BarrierRecorder.MalformedBarrier), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // A stale id in the 65th transition (the second batch's) fails the record before its first call.
    [Theory]
    [InlineData(true, BarrierRecorder.StaleTexture)]
    [InlineData(false, BarrierRecorder.StaleBuffer)]
    public void Record_StaleId_FailsWithNoCall(bool texture, string message)
    {
        FakeObjects objects = new();
        ResourceTransition[] transitions = Mixed(objects, 65);
        transitions[64] = transitions[64] with { Resource = 999, IsTexture = texture };

        (Result result, RecordingCommands native) = Record(objects, transitions);

        Assert.Equal((ErrorKind.Native, message), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // Undefined states and stages, and a shader state without stages, in the 65th transition throw before any call.
    [Fact]
    public void Record_InvalidStateOrStages_ThrowsBeforeAnyCall()
    {
        FakeObjects objects = new();
        ResourceTransition[] transitions = Mixed(objects, 65);
        ResourceTransition last = transitions[64];

        Assert.Equal("state", Throws<ArgumentOutOfRangeException>(objects, transitions, last with { Before = (ResourceState)14 }).ParamName);
        Assert.Equal("state", Throws<ArgumentOutOfRangeException>(objects, transitions, last with { After = (ResourceState)(-1) }).ParamName);
        Assert.Equal("stages", Throws<ArgumentOutOfRangeException>(objects, transitions, last with { AfterStages = (ShaderStages)8 }).ParamName);
        Assert.Equal("stages", Throws<ArgumentException>(objects, transitions, last with { Before = ResourceState.SampledRead, BeforeStages = ShaderStages.None }).ParamName);
    }

    // The clear of the second acquired image: one empty pass over the whole image in COLOR_ATTACHMENT_OPTIMAL, cleared to
    // opaque black and stored, with no depth or stencil attachment, and no viewport, scissor or other call.
    [Fact]
    public void ClearSwapchainImage_ClearsWholeImageToBlack()
    {
        using PlanBuilder plan = new();
        plan.Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = 1 });
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, Acquiring(plan.Commands, 2), new FakeObjects().Context, [Image(0x4009, 0x5009), Image(0x4002, 0x5002)]);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal(2, native.Calls.Count);
        RecordingCommands.Begin begin = Assert.IsType<RecordingCommands.Begin>(native.Calls[0]);
        Assert.Equal(new RecordingCommands.End(_commands), native.Calls[1]);
        VkRenderingInfo info = begin.Info;
        Assert.Equal((_commands, 0, 0, 40, 24, 1, 0, 1), (begin.Commands, info.RenderArea.Offset.X, info.RenderArea.Offset.Y, info.RenderArea.Extent.Width, info.RenderArea.Extent.Height, info.LayerCount, info.ViewMask, info.ColorAttachmentCount));
        Assert.Null(begin.Depth);
        Assert.True(begin.NullStencil && info.Next == null);
        VkRenderingAttachmentInfo color = Assert.Single(begin.Colors);
        Assert.Equal(((nint)0x5002, VkImageLayout.ColorAttachmentOptimal, VkAttachmentLoadOp.Clear, VkAttachmentStoreOp.Store), (color.ImageView.VkHandle, color.ImageLayout, color.LoadOp, color.StoreOp));
        Assert.Equal(new float4(0, 0, 0, 1), color.ClearValue.Color.Float32);
    }

    // An index outside the acquired images is an error with no call, at each end.
    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MinValue)]
    public void ClearSwapchainImage_IndexOutsideAcquired_FailsWithNoCall(int index)
    {
        using PlanBuilder plan = new();
        plan.Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = index });
        RecordingCommands native = new();

        Result result = new FrameRecorder(native).Record(_commands, Acquiring(plan.Commands, 2), new FakeObjects().Context, [Image(0x4009, 0x5009), Image(0x4002, 0x5002)]);

        Assert.Equal((ErrorKind.Native, SwapchainClear.NoImage), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // AC4: a frame that copied into a readback buffer ends with exactly one barrier, after its later copies: one memory
    // barrier from COPY / TRANSFER_WRITE to HOST / HOST_READ, nothing else.
    [Fact]
    public void HostReadback_RecordsBarrierLast()
    {
        FakeObjects objects = new();
        ulong source = objects.AddBuffer(0x3401);
        using PlanBuilder plan = new();
        plan.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = source, Destination = objects.AddBuffer(0x3402, BackendMemory.HostReadback), Size = 4 })
            .Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = source, Destination = objects.AddBuffer(0x3403), Size = 4 });
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        Assert.Equal([typeof(RecordingCommands.CopyBufferCall), typeof(RecordingCommands.CopyBufferCall), typeof(RecordingCommands.BarrierCall)], native.Calls.Select(c => c.GetType()));
        var call = (RecordingCommands.BarrierCall)native.Calls[2];
        Assert.Equal((_commands, (VkDependencyFlags)0, true, 0, 0), (call.Commands, call.Flags, call.NullNext, call.Buffers.Length, call.Images.Length));
        VkMemoryBarrier2 barrier = Assert.Single(call.Memory);
        Assert.Equal((VkPipelineStageFlags2.CopyBit, VkAccessFlags2.TransferWriteBit, VkPipelineStageFlags2.HostBit, VkAccessFlags2.HostReadBit, true), (barrier.SrcStageMask, barrier.SrcAccessMask, barrier.DstStageMask, barrier.DstAccessMask, barrier.Next == null));
    }

    // AC4: no host-read barrier for a frame whose copies went to device-local memory, for the frame after a readback
    // frame, or for a frame that failed after a readback copy.
    [Fact]
    public void NoReadback_NoBarrier()
    {
        FakeObjects objects = new();
        ulong source = objects.AddBuffer(0x3401);
        CopyBufferToBufferCommand toReadback = new() { Source = source, Destination = objects.AddBuffer(0x3402, BackendMemory.HostReadback), Size = 4 };
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);
        using PlanBuilder local = new();
        local.Add(CommandKind.CopyBufferToBuffer, toReadback with { Destination = objects.AddBuffer(0x3403) });
        using PlanBuilder readback = new();
        readback.Add(CommandKind.CopyBufferToBuffer, toReadback);
        using PlanBuilder failing = new();
        failing.Add(CommandKind.CopyBufferToBuffer, toReadback).Add(CommandKind.CopyBufferToBuffer, toReadback with { Destination = 999 });

        Assert.True(recorder.Record(_commands, local.Plan, objects.Context).IsSuccess);
        Assert.True(recorder.Record(_commands, readback.Plan, objects.Context).IsSuccess);
        Assert.True(recorder.Record(_commands, local.Plan, objects.Context).IsSuccess);
        Assert.True(recorder.Record(_commands, failing.Plan, objects.Context).IsFailure);

        Assert.Equal(
            [typeof(RecordingCommands.CopyBufferCall), typeof(RecordingCommands.CopyBufferCall), typeof(RecordingCommands.BarrierCall), typeof(RecordingCommands.CopyBufferCall), typeof(RecordingCommands.CopyBufferCall)],
            native.Calls.Select(c => c.GetType()));
    }

    // AC4: a frame that copied into a readback buffer and then fails at its end (a debug group left open) records no
    // host-read barrier: only a successful end records it.
    [Fact]
    public void HostReadback_FrameEndFails_NoBarrier()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(CommandKind.CopyBufferToBuffer, new CopyBufferToBufferCommand { Source = objects.AddBuffer(0x3401), Destination = objects.AddBuffer(0x3402, BackendMemory.HostReadback), Size = 4 })
            .Add(CommandKind.PushDebugGroup, new DebugGroupCommand());
        RecordingCommands native = new();
        FrameRecorder recorder = new(native);

        Result result = recorder.Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, DebugGroupRecorder.Unbalanced), (result.Error.Kind, result.Error.Message));
        Assert.True(recorder.WroteHostReadback);
        Assert.Equal([typeof(RecordingCommands.CopyBufferCall)], native.Calls.Select(c => c.GetType()));
    }

    // AC4 through the real seam: barrier records move a texture to TRANSFER_DST, the upload lands, they move it to
    // TRANSFER_SRC, and the readback copy fills a HostReadback buffer; no raw barrier is recorded around the frame, so the
    // host-read barrier is the recorder's. The CPU reads the pattern after the fence, and validation (synchronization
    // validation included) reports nothing: without the barriers the copies use images in the wrong layout.
    [Fact]
    [Trait("Category", "Gpu")]
    public void HostReadback_BarrierAndValues()
    {
        const int Side = 64;
        const int Pitch = Side * 4;
        const int Size = Side * Pitch;
        OnEveryGpu(gpu =>
        {
            using CopyScene scene = new(gpu);
            BackendBuffer upload = scene.Buffer(Size, BackendMemory.HostUpload);
            BackendBuffer readback = scene.Buffer(Size, BackendMemory.HostReadback);
            ulong texture = scene.Texture(TextureFormat.Rgba8Unorm, Side);
            CopyBufferTextureCommand rows = new() { BytesPerRow = Pitch, Texture = texture, Region = new TextureRegion(0, 0, Side, Side) };
            ResourceTransition toDestination = new() { Resource = texture, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.CopyDestination, MipLevelCount = 1, ArrayLayerCount = 1 };
            using PlanBuilder plan = new();
            plan.Add(CommandKind.Barrier, new BarrierCommand { Count = 2 }, (ReadOnlySpan<ResourceTransition>)[toDestination, new ResourceTransition { Resource = readback.Id, Before = ResourceState.Undefined, After = ResourceState.CopyDestination }])
                .Add(CommandKind.CopyBufferToTexture, rows with { Buffer = upload.Id })
                .Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[toDestination with { Before = ResourceState.CopyDestination, After = ResourceState.CopySource }])
                .Add(CommandKind.CopyTextureToBuffer, rows with { Buffer = readback.Id });
            FrameRecorder recorder = new(gpu.Core);
            nint timeout = unchecked((nint)WaitNanoseconds);

            Assert.True(scene.Slots.Wait(0, timeout).IsSuccess && scene.Slots.Begin(0).IsSuccess);
            Result<CommandBuffer> commands = scene.Slots.BeginRecording(0);
            Assert.True(commands.IsSuccess, commands.ToString());
            Result recorded = recorder.Record(commands.Value.Handle, plan.Plan, scene.Context);
            Assert.True(recorded.IsSuccess && scene.Slots.Submit(0, [], []).IsSuccess && scene.Slots.Wait(0, timeout).IsSuccess, recorded.ToString());

            Assert.True(recorder.WroteHostReadback);
            byte[] expected = [.. Enumerable.Range(0, Size).Select(CopyScene.Pattern)];
            ReadOnlySpan<byte> actual = CopyScene.Bytes(readback, Size);
            int index = expected.AsSpan().CommonPrefixLength(actual);
            Assert.True(index == Size, $"{gpu.Name}: byte {index} differs");
        });
    }

    // AC5: recording barriers allocates nothing, on the host with a seam that does nothing: a 65-transition record with
    // an acquired image, every state on both sides, the clear, the host-read barrier, and each failure (malformed, stale
    // buffer, stale texture, a clear outside the acquired images). Each stream is recorded once to warm up, then 100
    // times in the measured window.
    [Fact]
    public void Record_DoesNotAllocate()
    {
        FakeObjects objects = new();
        ResourceTransition[] mixed = Mixed(objects, 65);
        ulong swapchain = objects.AddTexture(0x4002);
        mixed[0] = new ResourceTransition { Resource = swapchain, IsTexture = true, Before = ResourceState.Undefined, After = ResourceState.ColorTarget, MipLevelCount = 1, ArrayLayerCount = 1 };
        mixed[2] = mixed[0] with { Before = ResourceState.ColorTarget, After = ResourceState.Present };
        ResourceState[] states = Enum.GetValues<ResourceState>();
        ulong tableBuffer = objects.AddBuffer(0x3503);
        ResourceTransition[] table = [.. states.Select((s, i) => new ResourceTransition { Resource = tableBuffer, Before = s, BeforeStages = ShaderStages.Compute, After = states[(i + 1) % states.Length], AfterStages = ShaderStages.Vertex })];
        CopyBufferToBufferCommand toReadback = new() { Source = objects.AddBuffer(0x3501), Destination = objects.AddBuffer(0x3502, BackendMemory.HostReadback), Size = 4 };
        const int Successes = 4;
        byte[][] streams =
        [
            Stream(p => p.Add(CommandKind.Barrier, new BarrierCommand { Count = 65 }, (ReadOnlySpan<ResourceTransition>)mixed)),
            Stream(p => p.Add(CommandKind.Barrier, new BarrierCommand { Count = table.Length }, (ReadOnlySpan<ResourceTransition>)table)),
            Stream(p => p.Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand())),
            Stream(p => p.Add(CommandKind.CopyBufferToBuffer, toReadback)),
            Stream(p => p.Add(CommandKind.Barrier, new BarrierCommand { Count = 2 }, (ReadOnlySpan<ResourceTransition>)mixed.AsSpan(0, 1))),
            Stream(p => p.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[mixed[4] with { Resource = 999 }])),
            Stream(p => p.Add(CommandKind.Barrier, new BarrierCommand { Count = 1 }, (ReadOnlySpan<ResourceTransition>)[mixed[1] with { Resource = 999 }])),
            Stream(p => p.Add(CommandKind.ClearSwapchainImage, new ClearSwapchainImageCommand { AcquiredIndex = 1 })),
        ];
        SwapchainImageUse[] uses = [new(1, 0)];
        FrameRecorder.AcquiredImage[] images = [Image(0x4002, 0x5002)];
        FrameRecorder recorder = new(new FrameRecorderTests.NullCommands());
        RecorderContext context = objects.Context;
        int failures = 0;
        foreach (byte[] stream in streams)
        {
            failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, uses), context, images).IsFailure ? 1 : 0;
        }

        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            foreach (byte[] stream in streams)
            {
                failures += recorder.Record(_commands, GraphicsInternals.NewFramePlan(0, 0, stream, uses), context, images).IsFailure ? 1 : 0;
            }
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, allocated);
        Assert.Equal(101 * (streams.Length - Successes), failures);
    }

    private static FrameRecorder.AcquiredImage Image(nint image, nint view) => new(new VkImage(image), new VkImageView(view), _extent);

    // A plan over a stream with the given number of acquired images (of swapchain 1, images 0, 1, ...).
    private static FramePlan Acquiring(ReadOnlySpan<byte> commands, int count)
    {
        SwapchainImageUse[] uses = [.. Enumerable.Range(0, count).Select(i => new SwapchainImageUse(1, i))];
        return GraphicsInternals.NewFramePlan(0, 0, commands, uses);
    }

    // Transitions alternating between buffers (even positions, handle 0x3400 + position) and layers of one texture (odd
    // positions, base layer = position), each from CopyDestination to CopySource.
    private static ResourceTransition[] Mixed(FakeObjects objects, int count)
    {
        ulong texture = objects.AddTexture(0x4001);
        var transitions = new ResourceTransition[count];
        for (int i = 0; i < count; i++)
        {
            transitions[i] = i % 2 == 0
                ? new ResourceTransition { Resource = objects.AddBuffer(0x3400 + i), Before = ResourceState.CopyDestination, After = ResourceState.CopySource }
                : new ResourceTransition { Resource = texture, IsTexture = true, Before = ResourceState.CopyDestination, After = ResourceState.CopySource, BaseArrayLayer = i, MipLevelCount = 1, ArrayLayerCount = 1 };
        }

        return transitions;
    }

    // Each call holds the next 64 transitions (fewer in the last), buffers and images each in the record's order.
    private static void AssertBatches(ResourceTransition[] transitions, List<RecordingCommands.BarrierCall> calls)
    {
        for (int c = 0; c < calls.Count; c++)
        {
            ResourceTransition[] batch = [.. transitions.Skip(c * 64).Take(64)];
            Assert.Equal(batch.Where(t => !t.IsTexture).Select(t => 0x3400 + Array.IndexOf(transitions, t)), calls[c].Buffers.Select(b => (int)b.Buffer.VkHandle));
            Assert.Equal(batch.Where(t => t.IsTexture).Select(t => t.BaseArrayLayer), calls[c].Images.Select(b => b.SubresourceRange.BaseArrayLayer));
        }
    }

    private static (Result Result, RecordingCommands Native) Record(FakeObjects objects, ResourceTransition[] transitions, FrameRecorder.AcquiredImage[]? images = null)
    {
        using PlanBuilder plan = new();
        plan.Add(CommandKind.Barrier, new BarrierCommand { Count = transitions.Length }, (ReadOnlySpan<ResourceTransition>)transitions);
        RecordingCommands native = new();
        images ??= [];
        Result result = new FrameRecorder(native).Record(_commands, Acquiring(plan.Commands, images.Length), objects.Context, images);
        return (result, native);
    }

    private static RecordingCommands.BarrierCall Single((Result Result, RecordingCommands Native) recorded) => Assert.Single(Calls(recorded));

    private static List<RecordingCommands.BarrierCall> Calls((Result Result, RecordingCommands Native) recorded)
    {
        Assert.True(recorded.Result.IsSuccess, recorded.Result.ToString());
        Assert.All(recorded.Native.Calls, c => Assert.IsType<RecordingCommands.BarrierCall>(c));
        return [.. recorded.Native.Calls.Cast<RecordingCommands.BarrierCall>()];
    }

    // Replaces the 65th transition, records, and returns the exception after checking no call was made.
    private static T Throws<T>(FakeObjects objects, ResourceTransition[] transitions, ResourceTransition last)
        where T : Exception
    {
        ResourceTransition[] changed = [.. transitions[..64], last];
        RecordingCommands? native = null;
        T thrown = Assert.Throws<T>(() =>
        {
            using PlanBuilder plan = new();
            plan.Add(CommandKind.Barrier, new BarrierCommand { Count = changed.Length }, (ReadOnlySpan<ResourceTransition>)changed);
            native = new RecordingCommands();
            _ = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context);
        });
        Assert.Empty(native!.Calls);
        return thrown;
    }

    private static byte[] Stream(Func<PlanBuilder, PlanBuilder> build)
    {
        using PlanBuilder plan = new();
        return build(plan).Commands.ToArray();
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
