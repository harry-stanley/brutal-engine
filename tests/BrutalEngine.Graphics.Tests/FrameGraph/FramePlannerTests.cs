using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Recording;
using BrutalEngine.Graphics.Tests.Frames;
using Xunit;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// The planner's plans (docs/design/graphics.md section 10): barriers before the passes that need them, uploads first
/// behind one batch, state across frames, and acquired images from undefined to present.
/// </summary>
public sealed partial class FramePlannerTests : IDisposable
{
    private const ShaderStages F = ShaderStages.Fragment;
    private const ShaderStages C = ShaderStages.Compute;

    private readonly PlannerKit _kit = new();

    public FramePlannerTests()
    {
        // Buffers 1 and 2 are registered; 90 is a staging block. Texture 5 (view 15) and 6 (view 16) are color targets,
        // texture 7 (view 17) is sampled and stored, texture 8 (view 18) is an acquired image.
        _kit.Planner.States.AddBuffer(1);
        _kit.Planner.States.AddBuffer(2);
        _kit.Texture(5, 15);
        _kit.Texture(6, 16);
        _kit.Texture(7, 17, mips: 2);
        _kit.Texture(8, 18);
        _kit.Group(40, ResourceUse.Buffer(1, ResourceState.StorageReadWrite, C));
        _kit.Group(41, ResourceUse.Texture(7, ResourceState.SampledRead, new SubresourceRange(0, 2, 0, 1), F));
        _kit.Group(42, ResourceUse.Texture(7, ResourceState.StorageReadWrite, new SubresourceRange(0, 2, 0, 1), C));
        _kit.Group(43, ResourceUse.Texture(7, ResourceState.StorageRead, new SubresourceRange(1, 1, 0, 1), F));
    }

    private CommandWriter Commands => _kit.Commands;

    public static TheoryData<string, string> HazardKinds() => new()
    {
        { "write then read", "b1 StorageReadWrite@C>VertexBuffer" },
        { "read then write", "b1 VertexBuffer>StorageReadWrite@C" },
        { "write then write", "t7[m0+2,l0+1] StorageReadWrite@C>StorageReadWrite@C" },
        { "layout change", "t7[m0+2,l0+1] SampledRead@F>StorageReadWrite@C" },
    };

    [Theory]
    [MemberData(nameof(HazardKinds))]
    public void Hazards_EmitTransitions(string hazard, string expected)
    {
        switch (hazard)
        {
            case "write then read":
                CommandRecords.ComputePass(Commands, 40);
                CommandRecords.RenderPass(Commands, [15], vertex: 1);
                break;
            case "read then write":
                CommandRecords.RenderPass(Commands, [15], vertex: 1);
                CommandRecords.ComputePass(Commands, 40);
                break;
            case "write then write":
                CommandRecords.ComputePass(Commands, 42);
                CommandRecords.ComputePass(Commands, 42);
                break;
            default:
                CommandRecords.RenderPass(Commands, [15], groups: [41]);
                CommandRecords.ComputePass(Commands, 42);
                break;
        }

        List<string> barriers = [.. _kit.Frame().Where(l => l.StartsWith("Barrier", StringComparison.Ordinal))];

        Assert.Equal(2, barriers.Count);
        Assert.Contains(expected, barriers[1], StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatedReads_NoTransition()
    {
        CommandRecords.RenderPass(Commands, [15], groups: [41], vertex: 1);
        CommandRecords.RenderPass(Commands, [16], groups: [41], vertex: 1);

        List<string> plan = _kit.Frame();

        Assert.Equal("Barrier: t5[m0+1,l0+1] Undefined>ColorTarget; t7[m0+2,l0+1] Undefined>SampledRead@F; b1 Undefined>VertexBuffer", plan[0]);
        Assert.Equal("Barrier: t6[m0+1,l0+1] Undefined>ColorTarget", plan[7]);
        Assert.Equal(14, plan.Count);
    }

    [Fact]
    public void Plan_OneRenderPass_BarrierThenPassRecordsInOrder()
    {
        CommandRecords.RenderPass(Commands, [15], groups: [41], vertex: 1);

        Assert.Equal(
            ["Barrier: t5[m0+1,l0+1] Undefined>ColorTarget; t7[m0+2,l0+1] Undefined>SampledRead@F; b1 Undefined>VertexBuffer", "BeginRenderPass", "SetPipeline", "SetBindGroup", "SetVertexBuffer", "Draw", "EndRenderPass"],
            _kit.Frame());
    }

    [Fact]
    public void StateCarriesAcrossFrames()
    {
        CommandRecords.CopyBuffer(Commands, 2, 1);
        CommandRecords.RenderPass(Commands, [15]);
        _ = _kit.Frame();

        CommandRecords.RenderPass(Commands, [15], groups: [41], vertex: 1);

        Assert.Equal("Barrier: t5[m0+1,l0+1] ColorTarget>ColorTarget; t7[m0+2,l0+1] Undefined>SampledRead@F; b1 CopyDestination>VertexBuffer", _kit.Frame()[0]);
    }

    [Fact]
    public void SwapchainImage_UndefinedToPresent()
    {
        CommandRecords.RenderPass(Commands, [18]);
        List<string> first = _kit.Frame(new AcquiredTexture(8, Clear: false));
        CommandRecords.RenderPass(Commands, [18]);

        List<string> second = _kit.Frame(new AcquiredTexture(8, Clear: false));

        string[] expected = ["Barrier: t8[m0+1,l0+1] Undefined>ColorTarget", "BeginRenderPass", "SetPipeline", "Draw", "EndRenderPass", "Barrier: t8[m0+1,l0+1] ColorTarget>Present"];
        Assert.Equal(expected, first);
        Assert.Equal(expected, second);
    }

    [Fact]
    public void ClearSwapchainImage_BetweenColorTargets()
    {
        CommandRecords.RenderPass(Commands, [18]);

        List<string> plan = _kit.Frame(new AcquiredTexture(8, Clear: false), new AcquiredTexture(8, Clear: true));

        Assert.Equal(
            ["Barrier: t8[m0+1,l0+1] Undefined>ColorTarget", "BeginRenderPass", "SetPipeline", "Draw", "EndRenderPass", "Barrier: t8[m0+1,l0+1] ColorTarget>ColorTarget", "ClearSwapchainImage", "Barrier: t8[m0+1,l0+1] ColorTarget>Present"],
            plan);
    }

    [Fact]
    public void ClearSwapchainImage_NothingRecorded_OnlyClearAndPresent()
    {
        _kit.Planner.States.AddTexture(9, 1, 1, "second image");

        List<string> plan = _kit.Frame(new AcquiredTexture(8, Clear: true), new AcquiredTexture(9, Clear: true));

        Assert.Equal(
            ["Barrier: t8[m0+1,l0+1] Undefined>ColorTarget", "ClearSwapchainImage", "Barrier: t9[m0+1,l0+1] Undefined>ColorTarget", "ClearSwapchainImage", "Barrier: t8[m0+1,l0+1] ColorTarget>Present; t9[m0+1,l0+1] ColorTarget>Present"],
            plan);
    }

    [Fact]
    public void ClearSwapchainImage_IndexIsAcquiredPosition()
    {
        _kit.Planner.States.AddTexture(9, 1, 1, "second image");

        FramePlan plan = _kit.Planner.Plan(0, 0, _kit.Uploads, _kit.Commands, [new AcquiredTexture(8, Clear: false), new AcquiredTexture(9, Clear: true)]);

        var reader = new CommandReader(plan.Commands);
        while (reader.MoveNext() && reader.Kind != CommandKind.ClearSwapchainImage)
        {
            // Skips the records before the clear.
        }

        Assert.Equal(1, reader.Payload<ClearSwapchainImageCommand>().AcquiredIndex);
    }

    [Fact]
    public void Uploads_FirstBehindOneBatch()
    {
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 1);
        CommandRecords.CopyToTexture(_kit.Uploads, 90, 7, mip: 1);
        CommandRecords.CopyBuffer(_kit.Uploads, 91, 2);
        CommandRecords.RenderPass(Commands, [15], vertex: 1);

        List<string> plan = _kit.Frame();

        Assert.Equal(
            ["Barrier: b90 Undefined>CopySource; b1 Undefined>CopyDestination; t7[m1+1,l0+1] Undefined>CopyDestination; b91 Undefined>CopySource; b2 Undefined>CopyDestination", "CopyBufferToBuffer", "CopyBufferToTexture", "CopyBufferToBuffer", "Barrier: t5[m0+1,l0+1] Undefined>ColorTarget; b1 CopyDestination>VertexBuffer"],
            plan.Take(5));
    }

    [Fact]
    public void Uploads_SecondWriteOfDestination_TransitionsBeforeIt()
    {
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 1);
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 2);
        CommandRecords.CopyBuffer(_kit.Uploads, 91, 1);
        CommandRecords.CopyToTexture(_kit.Uploads, 90, 7, mip: 1);
        CommandRecords.CopyToTexture(_kit.Uploads, 90, 7, mip: 0);
        CommandRecords.CopyToTexture(_kit.Uploads, 91, 7, mip: 1);

        Assert.Equal(
            ["Barrier: b90 Undefined>CopySource; b1 Undefined>CopyDestination; b2 Undefined>CopyDestination; b91 Undefined>CopySource; t7[m0+2,l0+1] Undefined>CopyDestination", "CopyBufferToBuffer", "CopyBufferToBuffer", "Barrier: b1 CopyDestination>CopyDestination", "CopyBufferToBuffer", "CopyBufferToTexture", "CopyBufferToTexture", "Barrier: t7[m1+1,l0+1] CopyDestination>CopyDestination", "CopyBufferToTexture"],
            _kit.Frame());
    }

    [Fact]
    public void Copies_OutsidePasses_EachBehindItsBarrier()
    {
        CommandRecords.CopyBuffer(Commands, 2, 1);
        Commands.Append(CommandKind.PushDebugGroup, new DebugGroupCommand());
        CommandRecords.CopyBuffer(Commands, 1, 2);
        Commands.Append(CommandKind.PopDebugGroup, new DebugGroupCommand());

        Assert.Equal(
            ["Barrier: b2 Undefined>CopySource; b1 Undefined>CopyDestination", "CopyBufferToBuffer", "PushDebugGroup", "Barrier: b1 CopyDestination>CopySource; b2 CopySource>CopyDestination", "CopyBufferToBuffer", "PopDebugGroup"],
            _kit.Frame());
    }

    [Fact]
    public void EmptyFrame_EmptyPlan()
    {
        Assert.Empty(_kit.Frame());
    }

    [Fact]
    public void Plan_PassUsesSubresourceInTwoStates_ThrowsAndCommitsNothing()
    {
        CommandRecords.CopyBuffer(Commands, 2, 1);
        CommandRecords.RenderPass(Commands, [15]);
        CommandRecords.RenderPass(Commands, [16], groups: [41, 43]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _kit.Planner.Plan(0, 0, _kit.Uploads, Commands, []));

        Assert.Contains("pass 1 uses texture 'tex7' (mip 1, layer 0) as both SampledRead and StorageRead", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, _kit.Planner.States.Committed(false, 1)!.Value.States);
        Assert.Equal(0, _kit.Planner.States.Committed(true, 5)!.Value.States);
    }

    [Fact]
    public void Plan_CopyWithinOneSubresource_ThrowsNamingTheCopy()
    {
        CommandRecords.CopyTexture(Commands, 7, 7, sourceMip: 0, destinationMip: 1);
        CommandRecords.CopyTexture(Commands, 7, 7, sourceMip: 1, destinationMip: 1);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _kit.Planner.Plan(0, 0, _kit.Uploads, Commands, []));

        Assert.Contains("a CopyTextureToTexture record uses texture 'tex7' (mip 1, layer 0) as both CopySource and CopyDestination", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Plan_RefusedTextureWithoutName_NamesItsBackendId(string? name)
    {
        _kit.Planner.States.AddTexture(9, 1, 1, name);
        CommandRecords.CopyTexture(Commands, 9, 9);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _kit.Planner.Plan(0, 0, _kit.Uploads, Commands, []));

        Assert.Contains("a CopyTextureToTexture record uses texture with backend id 9 (mip 0, layer 0) as both CopySource and CopyDestination", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Forget_AfterNextPlan_KeepsStateUntilEndFrame()
    {
        CommandRecords.CopyBuffer(Commands, 2, 1);
        _ = _kit.Frame();

        _kit.Planner.Forget(BackendObjectKind.Buffer, 1, afterNextPlan: true);
        _kit.Planner.Forget(BackendObjectKind.Buffer, 2, afterNextPlan: false);

        Assert.NotNull(_kit.Planner.States.Committed(false, 1));
        Assert.Null(_kit.Planner.States.Committed(false, 2));
        CommandRecords.RenderPass(Commands, [15], vertex: 1);
        Assert.Equal("Barrier: t5[m0+1,l0+1] Undefined>ColorTarget; b1 CopyDestination>VertexBuffer", _kit.Frame()[0]);
        Assert.Null(_kit.Planner.States.Committed(false, 1));
    }

    [Fact]
    public void Forget_TwentyAfterNextPlan_EachDroppedAtEndFrame()
    {
        // 20 deferred removals: past the deferred list's initial room of 8.
        for (ulong id = 100; id < 120; id++)
        {
            _kit.Planner.States.AddBuffer(id);
            _kit.Planner.Forget(BackendObjectKind.Buffer, id, afterNextPlan: true);
        }

        for (ulong id = 100; id < 120; id++)
        {
            Assert.NotNull(_kit.Planner.States.Committed(false, id));
        }

        _kit.Planner.EndFrame();

        for (ulong id = 100; id < 120; id++)
        {
            Assert.Null(_kit.Planner.States.Committed(false, id));
        }
    }

    [Fact]
    public void Forget_EachKind_DropsItsEntry()
    {
        _kit.Planner.Forget(BackendObjectKind.Texture, 6, afterNextPlan: false);
        _kit.Planner.Forget(BackendObjectKind.TextureView, 17, afterNextPlan: false);
        _kit.Planner.Forget(BackendObjectKind.BindGroup, 40, afterNextPlan: false);
        _kit.Planner.Forget(BackendObjectKind.Sampler, 15, afterNextPlan: false);

        Assert.Null(_kit.Planner.States.Committed(true, 6));
        Assert.Throws<InvalidOperationException>(() => _kit.Planner.Uses.GetView(17, out _, out _));
        Assert.Throws<InvalidOperationException>(() => _kit.Planner.Uses.Groups.Get(40).Length);
        _kit.Planner.Uses.GetView(15, out ulong texture, out _);
        Assert.Equal(5UL, texture);
    }

    [Fact]
    public void EndFrame_DropsStagingStateAndKeepsPersistentGroups()
    {
        _kit.Planner.Uses.Groups.Reserve(false, 0);
        _kit.Planner.Uses.Groups.AddPersistent(44, []);
        CommandRecords.CopyBuffer(_kit.Uploads, 90, 1);
        FramePlan plan = _kit.Planner.Plan(0, 0, _kit.Uploads, Commands, []);
        Assert.False(plan.Commands.IsEmpty);
        Assert.NotNull(_kit.Planner.States.Committed(false, 90));

        _kit.Planner.EndFrame();

        Assert.Null(_kit.Planner.States.Committed(false, 90));
        Assert.Equal(5, _kit.Planner.Uses.Groups.Count);
    }

    [Fact]
    public void Clear_DropsEverything()
    {
        CommandRecords.CopyBuffer(Commands, 2, 1);
        _ = _kit.Frame();
        _kit.Planner.Forget(BackendObjectKind.Buffer, 2, afterNextPlan: true);

        _kit.Planner.Clear();

        Assert.Null(_kit.Planner.States.Committed(false, 1));
        Assert.Equal(0, _kit.Planner.Uses.Groups.Count);
        Assert.Throws<InvalidOperationException>(() => _kit.Planner.Uses.GetView(15, out _, out _));
        _kit.Planner.States.AddBuffer(2);
        _kit.Planner.EndFrame();
        Assert.NotNull(_kit.Planner.States.Committed(false, 2));
    }

    [Fact]
    public void Plan_BlockGrowthFails_ThrowsAndCommitsNothing()
    {
        var allocator = new FailingAllocator(_kit.Allocator);
        using var planner = new FramePlanner(allocator);
        planner.States.AddBuffer(1);
        CommandRecords.CopyBuffer(Commands, 2, 1);
        allocator.FailNext = true;

        Assert.ThrowsAny<OutOfMemoryException>(() => planner.Plan(0, 0, _kit.Uploads, Commands, []));

        Assert.Equal(0, planner.States.Committed(false, 1)!.Value.States);
        planner.EndFrame();
        Assert.Equal(["Barrier: b2 Undefined>CopySource; b1 Undefined>CopyDestination", "CopyBufferToBuffer"], TransitionText.Lines(planner.Plan(0, 0, _kit.Uploads, Commands, []).Commands));
    }

    [Fact]
    public void Plan_LargerThanBlock_GrowsAndKeepsRecords()
    {
        // 300 copies: far past the block's first 4 KiB.
        for (int i = 0; i < 300; i++)
        {
            CommandRecords.CopyBuffer(Commands, i % 2 == 0 ? 2UL : 1UL, i % 2 == 0 ? 1UL : 2UL);
        }

        List<string> plan = _kit.Frame();

        Assert.Equal(600, plan.Count);
        Assert.Equal("Barrier: b1 CopyDestination>CopySource; b2 CopySource>CopyDestination", plan[^2]);
        Assert.Equal("CopyBufferToBuffer", plan[^1]);
    }

    public void Dispose() => _kit.Dispose();
}
