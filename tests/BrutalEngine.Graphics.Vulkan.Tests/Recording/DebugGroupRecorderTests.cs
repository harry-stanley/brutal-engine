using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// Debug groups and pass labels (docs/design/graphics-vulkan.md section 11, "Timestamps", its "Labels" bullet) over the
/// recording seam: with labels on, every group and every labelled pass becomes a begin and an end label with its name,
/// NUL-terminated and cut at a character; with labels off, nothing; unbalanced groups are the internal error either way; and on every suitable
/// real adapter of one shared validated instance, the labels through the real seam are validation-clean, and labels are
/// on exactly for a device that can name objects.
/// </summary>
public sealed class DebugGroupRecorderTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private static readonly VkCommandBuffer _commands = new(0x7500);

    // AC3: a group around everything, a render pass with a non-ASCII label holding an unnamed group, a labelled compute
    // pass, then an unlabelled one. On, each group and labelled pass is a begin label (its UTF-8 name, nothing chained) and
    // an end label, the pass's around its rendering; off, only the rendering calls remain.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Labels_OnAndOff(bool on)
    {
        FakeObjects objects = new();
        DebugLabel frame = GraphicsInternals.AddLabel(objects.Objects, 1, "Frame");
        DebugLabel shadows = GraphicsInternals.AddLabel(objects.Objects, 2, "Schatten ü 影");
        DebugLabel compute = GraphicsInternals.AddLabel(objects.Objects, 3, "Compute");
        using PlanBuilder plan = new();
        plan.Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = frame })
            .Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = 1, Label = shadows }, (ReadOnlySpan<AttachmentCommand>)[PassRecorderTests.Color(objects.AddView(8, 8).Id)])
            .AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.PopDebugGroup).EndPass()
            .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = compute }).AddDefault(CommandKind.EndComputePass)
            .AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.EndComputePass)
            .Add(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = frame });
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native, on).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        string[] expected = on
            ? ["label Frame", "label Schatten ü 影", "begin", "viewport", "scissor", "label ", "end label", "end", "end label", "label Compute", "end label", "end label"]
            : ["begin", "viewport", "scissor", "end"];
        Assert.Equal(expected, Names(native.Calls));
    }

    // AC3: groups the front end would have rejected are the internal error, labels on or off: a pop with no group open, a
    // pop in a pass of a group opened outside it, a pass ending with a group opened inside it still open (render and
    // compute), and a frame ending with a group open. The calls before the failing record were made; it made none (the
    // open frame fails after its last record).
    [Theory]
    [InlineData("PopWithNoGroup", true, 0)]
    [InlineData("PopWithNoGroup", false, 0)]
    [InlineData("PopOfAGroupOutsideThePass", true, 1)]
    [InlineData("PopOfAGroupOutsideThePass", false, 0)]
    [InlineData("RenderPassEndsWithGroupOpen", true, 4)]
    [InlineData("RenderPassEndsWithGroupOpen", false, 3)]
    [InlineData("ComputePassEndsWithGroupOpen", true, 1)]
    [InlineData("ComputePassEndsWithGroupOpen", false, 0)]
    [InlineData("FrameEndsWithGroupOpen", true, 3)]
    [InlineData("FrameEndsWithGroupOpen", false, 0)]
    public void Unbalanced_Fails(string stream, bool on, int calls)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        _ = stream switch
        {
            "PopWithNoGroup" => plan.AddDefault(CommandKind.PopDebugGroup),
            "PopOfAGroupOutsideThePass" => plan.AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.PopDebugGroup),
            "RenderPassEndsWithGroupOpen" => plan.BeginPass([PassRecorderTests.Color(objects.AddView(8, 8).Id)]).AddDefault(CommandKind.PushDebugGroup).EndPass(),
            "ComputePassEndsWithGroupOpen" => plan.AddDefault(CommandKind.BeginComputePass).AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.EndComputePass),
            _ => plan.AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.PopDebugGroup),
        };
        RecordingCommands native = new();

        Result result = new FrameRecorder(native, on).Record(_commands, plan.Plan, objects.Context);

        Assert.Equal((ErrorKind.Native, DebugGroupRecorder.Unbalanced), (result.Error.Kind, result.Error.Message));
        Assert.Equal(calls, native.Calls.Count);
        Assert.DoesNotContain(native.Calls, c => c is RecordingCommands.End);
    }

    // A name longer than the 255 bytes the stack buffer keeps is cut before the character the cut lands in: 200 two-byte
    // characters (400 bytes) arrive as 127 of them (254 bytes) and the NUL.
    [Fact]
    public void Labels_LongName_AreCutAtACharacter()
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        DebugLabel label = GraphicsInternals.AddLabel(objects.Objects, 1, new string('é', 200));
        plan.Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = label }).Add(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = label });
        RecordingCommands native = new();

        Assert.True(new FrameRecorder(native, true).Record(_commands, plan.Plan, objects.Context).IsSuccess);

        Assert.Equal(new string('é', 127), Assert.IsType<RecordingCommands.BeginLabelCall>(native.Calls[0]).Name);
    }

    // AC3: labels only for records that are recorded. With labels on, a labelled render pass that fails its checks (a
    // color count its attachments don't match, a view that isn't live) is its error with no call at all: the begin label
    // comes after the checks.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Labels_LabelledRenderPassFailingItsChecks_MakeNoCall(bool staleView)
    {
        FakeObjects objects = new();
        DebugLabel label = GraphicsInternals.AddLabel(objects.Objects, 1, "Pass");
        AttachmentCommand color = PassRecorderTests.Color(staleView ? 999 : objects.AddView(8, 8).Id);
        using PlanBuilder plan = new();
        plan.Add(CommandKind.BeginRenderPass, new BeginRenderPassCommand { ColorCount = staleView ? 1 : 2, Label = label }, (ReadOnlySpan<AttachmentCommand>)[color]).EndPass();
        RecordingCommands native = new();

        Result result = new FrameRecorder(native, true).Record(_commands, plan.Plan, objects.Context);

        Assert.True(result.IsFailure);
        Assert.Equal((ErrorKind.Native, staleView ? PassRecorder.StaleAttachment : PassRecorder.MalformedPass), (result.Error.Kind, result.Error.Message));
        Assert.Empty(native.Calls);
    }

    // A label the handle table never interned is a front-end bug: on, the table throws before any call; off, labels
    // aren't read at all.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Labels_NeverInterned_ThrowOnlyWhenOn(bool on)
    {
        FakeObjects objects = new();
        using PlanBuilder plan = new();
        DebugLabel stale = GraphicsInternals.NewDebugLabel(new Handle(9, 1));
        plan.Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = stale }).AddDefault(CommandKind.EndComputePass);
        RecordingCommands native = new();
        FrameRecorder recorder = new(native, on);

        if (on)
        {
            Assert.Throws<StaleHandleException>(() => recorder.Record(_commands, plan.Plan, objects.Context));
        }
        else
        {
            Assert.True(recorder.Record(_commands, plan.Plan, objects.Context).IsSuccess);
        }

        Assert.Empty(native.Calls);
    }

    // The real label calls observed through the driver: a group around a labelled compute pass holding an unnamed group,
    // through the recorder (forwarded by a recording seam to the real one, labels on as the device says), submitted and
    // completed validation-clean. Validation reports an end label with no begin label open.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Labels_OnTheDevice_AreValidationClean()
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            using (ComputeScene scene = new(gpu))
            {
                DebugLabel frame = GraphicsInternals.AddLabel(scene.Objects, 1, "Frame");
                using PlanBuilder plan = new();
                plan.Add(CommandKind.PushDebugGroup, new DebugGroupCommand { Label = frame })
                    .Add(CommandKind.BeginComputePass, new BeginComputePassCommand { Label = GraphicsInternals.AddLabel(scene.Objects, 2, "Compute"), TimestampQueryIndex = -1 })
                    .AddDefault(CommandKind.PushDebugGroup).AddDefault(CommandKind.PopDebugGroup)
                    .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = -1 })
                    .Add(CommandKind.PopDebugGroup, new DebugGroupCommand { Label = frame });
                RecordingCommands native = new() { Inner = new FrameRecorder.NativeCommands(gpu.Core.Device) };
                FrameRecorder recorder = new(native, FrameRecorder.LabelsEnabled(gpu.Core));

                _ = scene.Run(commands => Assert.True(recorder.Record(commands, plan.Plan, scene.Context).IsSuccess));

                Assert.Equal(["label Frame", "label Compute", "label ", "end label", "end label", "end label"], Names(native.Calls));
            }

            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }

    // Labels are on for a device whose instance enabled VK_EXT_debug_utils (every validated device), and off for one
    // created as if the instance lacked it; a recorder of the device takes that.
    [Fact]
    [Trait("Category", "Gpu")]
    public void LabelsEnabled_FollowsTheDevice()
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            Assert.True(FrameRecorder.LabelsEnabled(gpu.Core), gpu.Name);
            Assert.True(new FrameRecorder(gpu.Core).Labels, gpu.Name);
        }

        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            using VulkanDeviceCore core = GpuDevices.Create(fixture.Instance, adapter, new VulkanDeviceCore.AdapterFactory(adapter.Device), new VulkanCallGate(), null).Value;

            Assert.False(FrameRecorder.LabelsEnabled(core), adapter.Candidate.Name);
            Assert.False(new FrameRecorder(core).Labels, adapter.Candidate.Name);
        }
    }

    // Each call as a short name: label calls with their names, the pass calls by kind.
    private static IEnumerable<string> Names(List<object> calls) => calls.Select(c => c switch
    {
        RecordingCommands.BeginLabelCall b => (b.NullNext ? "label " : "chained label ") + b.Name,
        RecordingCommands.EndLabelCall => "end label",
        RecordingCommands.Begin => "begin",
        RecordingCommands.Viewport => "viewport",
        RecordingCommands.Scissor => "scissor",
        RecordingCommands.End => "end",
        _ => c.GetType().Name,
    });
}
