using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <content>
/// Compute pass and debug-group rules past the single-pass rows: a pipeline doesn't carry from a render pass into a
/// compute pass or back, the pass checks come before the label checks, one open frame group is enough to refuse
/// SubmitFrame, and groups nest past the label stack's first capacity.
/// </content>
public sealed partial class PassEncodingTests
{
    private const int DeepGroups = 20;

    private static readonly Dictionary<string, Row> _computeRows = new()
    {
        // A pass of the other kind starts with no pipeline, whatever the pass before it set.
        ["Dispatch_AfterRenderPassPipeline"] = Rule("no pipeline is set", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.SetPipeline(f.Kit.Pipeline); f.Render.End(); f.Compute = f.Commands.BeginComputePass(); }, f => f.Compute.Dispatch(1), f => f.Compute.End()),
        ["Draw_AfterComputePassPipeline"] = Rule("no pipeline is set", f => { f.Compute = f.Commands.BeginComputePass(); f.Compute.SetPipeline(f.Kit.Compute); f.Compute.End(); f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); }, f => f.Render.Draw(new DrawArguments(3)), f => f.Render.End()),

        // The pass checks come before the label checks.
        ["BeginComputePass_WhileRenderPassOpen_StaleLabel"] = Rule("pass 0 is open", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Commands.BeginComputePass(new DebugLabel(new Handle(40, 1))), f => f.Render.End()),
        ["CommandListPush_WhilePassOpen_NullLabel"] = Rule("pass 0 is open", f => f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()), f => f.Commands.PushDebugGroup(default), f => f.Render.End()),
        ["EncoderPush_EndedPass_NullLabel"] = Rule("pass 0 has ended", f => { f.Render = f.Commands.BeginRenderPass(f.Kit.Pass()); f.Render.End(); }, f => f.Render.PushDebugGroup(default), f => { }),

        // One open frame group is enough to refuse SubmitFrame.
        ["SubmitFrame_OneFrameGroupOpen"] = Rule("1 debug group(s) pushed in the frame", f => f.Commands.PushDebugGroup(f.Kit.Label), f => f.Device.SubmitFrame(f.Commands), f => f.Commands.PopDebugGroup()),
    };

    public static TheoryData<string> ComputeRules() => [.. _computeRows.Keys];

    [Theory]
    [MemberData(nameof(ComputeRules))]
    public void ComputeRules_Table(string name) => CheckRow(_computeRows[name]);

    [Fact]
    public void DebugGroups_NestPastFirstCapacity()
    {
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        DebugLabel[] labels = DeepLabels(device);

        _ = device.BeginFrame(out CommandList commands);
        RecordDeepGroups(commands, kit, labels);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        // Each pop names the innermost open group: the pass's groups last pushed first, then the frame's.
        Assert.Equal(labels.Select(label => label.Value), Records<DebugGroupCommand>(CommandKind.PushDebugGroup).Select(push => push.Label.Value));
        Assert.Equal(Enumerable.Reverse(labels).Select(label => label.Value), Records<DebugGroupCommand>(CommandKind.PopDebugGroup).Select(pop => pop.Label.Value));
    }

    [Fact]
    public void DebugGroups_AtAnEarlierDepth_DoNotAllocate()
    {
        _fixture.Script.RecordPlans = false;
        _fixture.Script.RecordCalls = false;
        GraphicsDevice device = _fixture.Create();
        var kit = new PassKit(device);
        DebugLabel[] labels = DeepLabels(device);

        // A frame in every slot (at most 3) reaches the depth first; a frame at that depth then allocates nothing.
        for (int i = 0; i < 4; i++)
        {
            _ = device.BeginFrame(out CommandList warmUp);
            RecordDeepGroups(warmUp, kit, labels);
            _ = device.SubmitFrame(warmUp);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        _ = device.BeginFrame(out CommandList commands);
        RecordDeepGroups(commands, kit, labels);
        _ = device.SubmitFrame(commands);

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static DebugLabel[] DeepLabels(GraphicsDevice device)
    {
        var labels = new DebugLabel[2 * DeepGroups];
        for (int i = 0; i < labels.Length; i++)
        {
            labels[i] = device.CreateDebugLabel(i < DeepGroups ? $"frame group {i}" : $"pass group {i - DeepGroups}");
        }

        return labels;
    }

    // Pushes the first half of the labels as frame groups, then the second half inside a render pass, and pops them all.
    private static void RecordDeepGroups(CommandList commands, PassKit kit, DebugLabel[] labels)
    {
        for (int i = 0; i < DeepGroups; i++)
        {
            commands.PushDebugGroup(labels[i]);
        }

        RenderPassEncoder render = commands.BeginRenderPass(kit.Pass());
        for (int i = DeepGroups; i < labels.Length; i++)
        {
            render.PushDebugGroup(labels[i]);
        }

        for (int i = DeepGroups; i < labels.Length; i++)
        {
            render.PopDebugGroup();
        }

        render.End();
        for (int i = 0; i < DeepGroups; i++)
        {
            commands.PopDebugGroup();
        }
    }
}
