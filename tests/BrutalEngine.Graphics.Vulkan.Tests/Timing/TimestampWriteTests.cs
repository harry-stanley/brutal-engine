using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using Xunit;
using static BrutalEngine.Graphics.Vulkan.Tests.Recording.RecordingCommands;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// The frame recorder's timestamp writes (docs/design/graphics-vulkan.md section 11, "Writes") over the recording seam:
/// <c>TOP_OF_PIPE</c> into a pass's begin index before its label and rendering scope, <c>BOTTOM_OF_PIPE</c> into its end
/// index after them, nothing for index -1 or without a pool, and no end write when the end record fails.
/// </summary>
public sealed class TimestampWriteTests
{
    private static readonly VkCommandBuffer _commands = new(0x7400);
    private static readonly VkQueryPool _pool = new(0x5500);

    // A labelled render pass (indices 4 and 5), an unlabelled compute pass without queries, and a labelled compute pass
    // (indices 6 and 7): each write sits outside its pass's labels and rendering scope, at the right stage and index.
    [Fact]
    public void Writes_AroundPasses_OutsideLabelsAndRendering()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = Plan(objects);
        RecordingCommands native = new();

        Result recorded = new FrameRecorder(native, labels: true).Record(_commands, plan.Plan, objects.Context, timestamps: _pool);

        Assert.True(recorded.IsSuccess, recorded.ToString());
        object[] expected =
        [
            new TimestampCall(_commands, VkPipelineStageFlags2.TopOfPipeBit, _pool, 4),
            new BeginLabelCall(_commands, "render", true),
            "Begin",
            new End(_commands),
            new EndLabelCall(_commands),
            new TimestampCall(_commands, VkPipelineStageFlags2.BottomOfPipeBit, _pool, 5),
            new TimestampCall(_commands, VkPipelineStageFlags2.TopOfPipeBit, _pool, 6),
            new BeginLabelCall(_commands, "compute", true),
            new EndLabelCall(_commands),
            new TimestampCall(_commands, VkPipelineStageFlags2.BottomOfPipeBit, _pool, 7),
        ];
        Assert.Equal(expected, Shape(native));
    }

    // Without a pool (a device without timestamp queries) the same plan writes nothing.
    [Fact]
    public void Writes_NoPool_WritesNothing()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = Plan(objects);
        RecordingCommands native = new();

        Result recorded = new FrameRecorder(native, labels: true).Record(_commands, plan.Plan, objects.Context);

        Assert.True(recorded.IsSuccess, recorded.ToString());
        Assert.Empty(native.Calls.OfType<TimestampCall>());
        Assert.Equal(10 - 4, Shape(native).Length);
    }

    // An end record that fails (a debug group still open in the pass) writes no end timestamp; the start one stays.
    [Fact]
    public void Writes_EndFails_NoEndTimestamp()
    {
        FakeObjects objects = new();
        DebugLabel group = GraphicsInternals.AddLabel(objects.Objects, 3, "group");
        using PlanBuilder plan = new();
        plan.Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = 2 })
            .Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = group })
            .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = 3 });
        RecordingCommands native = new();

        Result recorded = new FrameRecorder(native, labels: true).Record(_commands, plan.Plan, objects.Context, timestamps: _pool);

        Assert.Equal(DebugGroupRecorder.Unbalanced, recorded.Error.Message);
        Assert.Equal([new TimestampCall(_commands, VkPipelineStageFlags2.TopOfPipeBit, _pool, 2)], native.Calls.OfType<TimestampCall>());
    }

    // A render pass whose begin record fails its checks keeps its start timestamp, as the recorder documents, and records
    // nothing else.
    [Fact]
    public void Writes_BeginFails_KeepsOnlyTheStartTimestamp()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        plan.Add(
            CommandKind.BeginRenderPass,
            new BeginRenderPassCommand { ColorCount = 1, TimestampQueryIndex = 8 },
            (ReadOnlySpan<AttachmentCommand>)[new AttachmentCommand { View = 0x99, Load = LoadOp.Clear, Store = StoreOp.Store }]);
        RecordingCommands native = new();

        Result recorded = new FrameRecorder(native).Record(_commands, plan.Plan, objects.Context, timestamps: _pool);

        Assert.Equal(PassRecorder.StaleAttachment, recorded.Error.Message);
        Assert.Equal([new TimestampCall(_commands, VkPipelineStageFlags2.TopOfPipeBit, _pool, 8)], native.Calls);
    }

    private static PlanBuilder Plan(FakeObjects objects)
    {
        DebugLabel render = GraphicsInternals.AddLabel(objects.Objects, 1, "render");
        DebugLabel compute = GraphicsInternals.AddLabel(objects.Objects, 2, "compute");
        ulong view = objects.AddView(16, 16).Id;
        PlanBuilder plan = new();
        plan.Add(
                CommandKind.BeginRenderPass,
                new BeginRenderPassCommand { ColorCount = 1, Label = render, TimestampQueryIndex = 4 },
                (ReadOnlySpan<AttachmentCommand>)[new AttachmentCommand { View = view, Load = LoadOp.Clear, Store = StoreOp.Store }])
            .Add(CommandKind.EndRenderPass, new EndPassCommand { TimestampQueryIndex = 5 })
            .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = -1 })
            .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 })
            .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = compute, TimestampQueryIndex = 6 })
            .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = 7 });
        return plan;
    }

    // The calls that matter for the order: timestamps, labels, and the rendering scope (a begin as "Begin"); the
    // viewport and scissor a pass starts with are left out.
    private static object[] Shape(RecordingCommands native) =>
        [.. native.Calls.Where(c => c is not RecordingCommands.Viewport and not RecordingCommands.Scissor).Select(c => c is Begin ? "Begin" : c)];
}
