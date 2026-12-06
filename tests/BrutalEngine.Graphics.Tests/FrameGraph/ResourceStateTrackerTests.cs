using System;
using System.Collections.Generic;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using Xunit;
using static BrutalEngine.Graphics.Tests.FrameGraph.TransitionText;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// The tracker's transition rule (docs/design/graphics.md section 10): per buffer state sets, per texture subresource
/// states, ranges merged, working state committed only on success.
/// </summary>
public sealed class ResourceStateTrackerTests
{
    private const ShaderStages F = ShaderStages.Fragment;
    private const ShaderStages C = ShaderStages.Compute;
    private const ShaderStages V = ShaderStages.Vertex;

    private readonly ResourceStateTracker _tracker = new();

    public ResourceStateTrackerTests()
    {
        _tracker.AddBuffer(1);
        _tracker.AddTexture(5, 3, 2, "five");
        _tracker.BeginFrame();
    }

    [Fact]
    public void FirstUse_TransitionsFromUndefined()
    {
        Assert.Equal(["b1 Undefined>VertexBuffer"], Pass(Buffer(ResourceState.VertexBuffer)));
    }

    [Fact]
    public void RepeatedRead_SameState_NoTransition()
    {
        _ = Pass(Buffer(ResourceState.UniformRead, V));

        Assert.Empty(Pass(Buffer(ResourceState.UniformRead, V)));
    }

    [Fact]
    public void NewReadState_Buffer_TransitionsFromLowestAndKeepsBoth()
    {
        _ = Pass(Buffer(ResourceState.VertexBuffer));

        Assert.Equal(["b1 VertexBuffer>UniformRead@V"], Pass(Buffer(ResourceState.UniformRead, V)));
        Assert.Empty(Pass(Buffer(ResourceState.VertexBuffer)));
        Assert.Empty(Pass(Buffer(ResourceState.UniformRead, V)));
    }

    [Fact]
    public void WriteAfterReads_Buffer_TransitionsFromEveryReadState()
    {
        _ = Pass(Buffer(ResourceState.VertexBuffer), Buffer(ResourceState.UniformRead, V));

        Assert.Equal(["b1 VertexBuffer>StorageReadWrite@C", "b1 UniformRead@V>StorageReadWrite@C"], Pass(Buffer(ResourceState.StorageReadWrite, C)));
    }

    [Fact]
    public void WriteAfterWrite_SameState_Transitions()
    {
        _ = Pass(Buffer(ResourceState.CopyDestination));

        Assert.Equal(["b1 CopyDestination>CopyDestination"], Pass(Buffer(ResourceState.CopyDestination)));
    }

    [Fact]
    public void CopyWithinBuffer_BothStatesThenEachToNext()
    {
        Assert.Equal(["b1 Undefined>CopySource", "b1 Undefined>CopyDestination"], Pass(Buffer(ResourceState.CopySource), Buffer(ResourceState.CopyDestination)));
        Assert.Equal(["b1 CopySource>VertexBuffer", "b1 CopyDestination>VertexBuffer"], Pass(Buffer(ResourceState.VertexBuffer)));
    }

    [Fact]
    public void WriteJoinsCoveredRead_LeavesReadToItselfOut()
    {
        _ = Pass(Buffer(ResourceState.CopySource));

        Assert.Equal(["b1 CopySource>CopyDestination"], Pass(Buffer(ResourceState.CopySource), Buffer(ResourceState.CopyDestination)));
    }

    [Fact]
    public void SameReadState_NewStages_WidensWithTransition()
    {
        _ = Pass(Texture(ResourceState.SampledRead, Whole, F));

        Assert.Equal(["t5[m0+3,l0+2] SampledRead@F>SampledRead@FC"], Pass(Texture(ResourceState.SampledRead, Whole, C)));
        Assert.Empty(Pass(Texture(ResourceState.SampledRead, Whole, F)));
    }

    [Fact]
    public void TextureReadToOtherRead_IsLayoutChange()
    {
        _ = Pass(Texture(ResourceState.SampledRead, Whole, F));

        Assert.Equal(["t5[m0+3,l0+2] SampledRead@F>StorageRead@C"], Pass(Texture(ResourceState.StorageRead, Whole, C)));
    }

    [Fact]
    public void TextureWriteAfterWrite_ColorTarget_Transitions()
    {
        _ = Pass(Texture(ResourceState.ColorTarget, Whole));

        Assert.Equal(["t5[m0+3,l0+2] ColorTarget>ColorTarget"], Pass(Texture(ResourceState.ColorTarget, Whole)));
    }

    [Fact]
    public void TextureMipWritten_ThenWholeRead_OneTransitionPerMipRun()
    {
        _ = Pass(Texture(ResourceState.CopyDestination, new SubresourceRange(1, 1, 0, 2)));

        Assert.Equal(
            ["t5[m0+1,l0+2] Undefined>SampledRead@F", "t5[m1+1,l0+2] CopyDestination>SampledRead@F", "t5[m2+1,l0+2] Undefined>SampledRead@F"],
            Pass(Texture(ResourceState.SampledRead, Whole, F)));
    }

    [Fact]
    public void TextureLayerWritten_ThenWholeRead_RunsPerLayerFoldedOverMips()
    {
        // Layer 1 of every mip written: each mip gives runs [layer 0] and [layer 1], which alternate, so none folds over mips.
        _ = Pass(Texture(ResourceState.CopyDestination, new SubresourceRange(0, 3, 1, 1)));

        Assert.Equal(
            ["t5[m0+1,l0+1] Undefined>ColorTarget", "t5[m0+1,l1+1] CopyDestination>ColorTarget", "t5[m1+1,l0+1] Undefined>ColorTarget", "t5[m1+1,l1+1] CopyDestination>ColorTarget", "t5[m2+1,l0+1] Undefined>ColorTarget", "t5[m2+1,l1+1] CopyDestination>ColorTarget"],
            Pass(Texture(ResourceState.ColorTarget, Whole)));
    }

    [Fact]
    public void TextureSubRange_TransitionsOnlyThatRange()
    {
        Assert.Equal(["t5[m1+2,l1+1] Undefined>ColorTarget"], Pass(Texture(ResourceState.ColorTarget, new SubresourceRange(1, 2, 1, 1))));
        Assert.Equal((1 << (int)ResourceState.ColorTarget, ShaderStages.None), Commit(true, 5, 2, 1));
        Assert.Equal((0, ShaderStages.None), Commit(true, 5, 0, 1));
    }

    [Fact]
    public void SameStateTwiceInPass_MergesStages()
    {
        Assert.Equal(["t5[m0+3,l0+2] Undefined>SampledRead@VF"], Pass(Texture(ResourceState.SampledRead, Whole, F), Texture(ResourceState.SampledRead, Whole, V)));
    }

    [Fact]
    public void Need_SubresourceInTwoStates_ReportsConflict()
    {
        _tracker.BeginPass();
        Assert.True(_tracker.Need(Texture(ResourceState.SampledRead, new SubresourceRange(0, 2, 0, 1), F), out _, out _, out _));
        Assert.True(_tracker.Need(Texture(ResourceState.StorageReadWrite, new SubresourceRange(2, 1, 0, 2), C), out _, out _, out _));

        bool ok = _tracker.Need(Texture(ResourceState.StorageRead, new SubresourceRange(1, 2, 0, 1), C), out ResourceState held, out int mip, out int layer);

        Assert.False(ok);
        Assert.Equal((ResourceState.SampledRead, 1, 0), (held, mip, layer));
    }

    [Fact]
    public void Need_SameSubresourceInOtherPass_IsNoConflict()
    {
        _ = Pass(Texture(ResourceState.SampledRead, Whole, F));
        _tracker.BeginPass();

        Assert.True(_tracker.Need(Texture(ResourceState.ColorTarget, Whole), out _, out _, out _));
    }

    [Fact]
    public void WorkingState_CarriesAcrossPassesBeforeCommit()
    {
        _ = Pass(Buffer(ResourceState.CopyDestination));

        Assert.Equal(["b1 CopyDestination>VertexBuffer"], Pass(Buffer(ResourceState.VertexBuffer)));
        Assert.Equal((0, ShaderStages.None), _tracker.Committed(false, 1)!.Value);
    }

    [Fact]
    public void FrameWithoutCommit_LeavesCommittedState()
    {
        _ = Pass(Buffer(ResourceState.CopyDestination), Texture(ResourceState.ColorTarget, Whole));
        _tracker.Commit();
        _tracker.BeginFrame();
        _ = Pass(Buffer(ResourceState.VertexBuffer), Texture(ResourceState.SampledRead, Whole, F));

        // No commit: the next frame starts from the committed states again.
        _tracker.BeginFrame();

        Assert.Equal(["b1 CopyDestination>VertexBuffer", "t5[m0+3,l0+2] ColorTarget>SampledRead@F"], Pass(Buffer(ResourceState.VertexBuffer), Texture(ResourceState.SampledRead, Whole, F)));
    }

    [Fact]
    public void Commit_StateCarriesToNextFrame()
    {
        _ = Pass(Buffer(ResourceState.CopyDestination));
        _tracker.Commit();
        _tracker.EndFrame();
        _tracker.BeginFrame();

        Assert.Equal(["b1 CopyDestination>VertexBuffer"], Pass(Buffer(ResourceState.VertexBuffer)));
    }

    [Fact]
    public void Discard_StartsTextureUndefinedThisFrame()
    {
        _ = Pass(Texture(ResourceState.ColorTarget, Whole));
        _tracker.Commit();
        _tracker.BeginFrame();

        _tracker.Discard(5);

        Assert.Equal(["t5[m0+3,l0+2] Undefined>ColorTarget"], Pass(Texture(ResourceState.ColorTarget, Whole)));
    }

    [Fact]
    public void Discard_UnusedThisFrame_CommitsUndefined()
    {
        _ = Pass(Texture(ResourceState.ColorTarget, Whole));
        _tracker.Commit();
        _tracker.BeginFrame();

        _tracker.Discard(5);

        Assert.Equal((0, ShaderStages.None), Commit(true, 5, mip: 2, layer: 1));
    }

    [Fact]
    public void EndFrame_DropsUnregisteredBuffersOnly()
    {
        _ = Pass(Buffer(ResourceState.CopySource), ResourceUse.Buffer(9, ResourceState.CopySource));
        _tracker.Commit();
        Assert.NotNull(_tracker.Committed(false, 9));

        _tracker.EndFrame();

        Assert.Null(_tracker.Committed(false, 9));
        Assert.Equal((1 << (int)ResourceState.CopySource, ShaderStages.None), Commit(false, 1));
        _tracker.BeginFrame();
        Assert.Equal(["b9 Undefined>CopySource"], Pass(ResourceUse.Buffer(9, ResourceState.CopySource)));
    }

    [Fact]
    public void RemoveAndClear_DropStates()
    {
        _ = Pass(Buffer(ResourceState.CopySource), Texture(ResourceState.ColorTarget, Whole));
        _tracker.Commit();

        _tracker.Remove(isTexture: false, 1);
        _tracker.Remove(isTexture: true, 77);

        Assert.Null(_tracker.Committed(false, 1));
        Assert.NotNull(_tracker.Committed(true, 5));
        _tracker.Clear();
        Assert.Null(_tracker.Committed(true, 5));
        Assert.Throws<InvalidOperationException>(() => _tracker.Discard(5));
    }

    [Fact]
    public void UnregisteredTexture_Throws()
    {
        _tracker.BeginPass();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _tracker.Need(ResourceUse.Texture(6, ResourceState.ColorTarget, Whole), out _, out _, out _));

        Assert.Contains("texture with backend id 6", error.Message, StringComparison.Ordinal);
        Assert.Equal("five", _tracker.NameOf(5));
        Assert.Null(_tracker.NameOf(6));
    }

    [Fact]
    public void Rewrite_SecondWriteInBatch_TransitionsDestination()
    {
        _tracker.AddTexture(6, 1, 1, null);
        _ = Pass(Buffer(ResourceState.CopyDestination), ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(0, 0)));

        Assert.Empty(Texts(_tracker.Rewrite(Buffer(ResourceState.CopyDestination))));
        Assert.Empty(Texts(_tracker.Rewrite(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(0, 0)))));
        Assert.Equal(["b1 CopyDestination>CopyDestination"], Texts(_tracker.Rewrite(Buffer(ResourceState.CopyDestination))));
        Assert.Equal(["t6[m0+1,l0+1] CopyDestination>CopyDestination"], Texts(_tracker.Rewrite(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(0, 0)))));
    }

    [Fact]
    public void Rewrite_DistinctSubresources_TrackedSeparately()
    {
        _tracker.AddTexture(6, 2, 2, null);
        _ = Pass(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(0, 1)), ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(1, 0)));

        Assert.Empty(Texts(_tracker.Rewrite(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(0, 1)))));
        Assert.Empty(Texts(_tracker.Rewrite(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(1, 0)))));
        Assert.Equal(["t6[m1+1,l0+1] CopyDestination>CopyDestination"], Texts(_tracker.Rewrite(ResourceUse.Texture(6, ResourceState.CopyDestination, SubresourceRange.Single(1, 0)))));
    }

    [Fact]
    public void Rewrite_NextBatch_StartsUnwritten()
    {
        _ = Pass(Buffer(ResourceState.CopyDestination));
        _ = _tracker.Rewrite(Buffer(ResourceState.CopyDestination));
        _ = Pass(Buffer(ResourceState.CopyDestination));

        Assert.Empty(Texts(_tracker.Rewrite(Buffer(ResourceState.CopyDestination))));
    }

    [Fact]
    public void ManyResourcesInOnePass_PastInitialRoom_EachTransitions()
    {
        // 40 buffers and 20 textures: past the 16-entry tables and lists.
        var uses = new List<ResourceUse>();
        for (ulong id = 100; id < 140; id++)
        {
            uses.Add(ResourceUse.Buffer(id, ResourceState.VertexBuffer));
        }

        for (ulong id = 200; id < 220; id++)
        {
            _tracker.AddTexture(id, 1, 1, null);
            uses.Add(ResourceUse.Texture(id, ResourceState.SampledRead, SubresourceRange.Single(0, 0), F));
        }

        List<string> transitions = Pass([.. uses]);
        _tracker.Commit();

        Assert.Equal(60, transitions.Count);
        Assert.Equal("b139 Undefined>VertexBuffer", transitions[39]);
        Assert.Equal("t219[m0+1,l0+1] Undefined>SampledRead@F", transitions[59]);
        Assert.Equal((1 << (int)ResourceState.SampledRead, F), Commit(true, 219));
        Assert.Equal((1 << (int)ResourceState.VertexBuffer, ShaderStages.None), Commit(false, 100));
    }

    [Fact]
    public void TextureLayersWithGap_OneTransitionPerRun()
    {
        _tracker.AddTexture(6, 1, 3, "six");

        Assert.Equal(
            ["t6[m0+1,l0+1] Undefined>ColorTarget", "t6[m0+1,l2+1] Undefined>ColorTarget"],
            Pass(ResourceUse.Texture(6, ResourceState.ColorTarget, new SubresourceRange(0, 1, 0, 1)), ResourceUse.Texture(6, ResourceState.ColorTarget, new SubresourceRange(0, 1, 2, 1))));
    }

    [Fact]
    public void TextureMipsWithGap_NotFolded()
    {
        Assert.Equal(
            ["t5[m0+1,l0+2] Undefined>ColorTarget", "t5[m2+1,l0+2] Undefined>ColorTarget"],
            Pass(Texture(ResourceState.ColorTarget, new SubresourceRange(0, 1, 0, 2)), Texture(ResourceState.ColorTarget, new SubresourceRange(2, 1, 0, 2))));
    }

    [Fact]
    public void NextMipOtherLayers_NotFolded()
    {
        Assert.Equal(
            ["t5[m0+1,l0+1] Undefined>ColorTarget", "t5[m1+1,l1+1] Undefined>ColorTarget"],
            Pass(Texture(ResourceState.ColorTarget, new SubresourceRange(0, 1, 0, 1)), Texture(ResourceState.ColorTarget, new SubresourceRange(1, 1, 1, 1))));
    }

    [Fact]
    public void WriteWithReadToItself_NewStages_TransitionsBoth()
    {
        // The read is in the current state but from a stage that hasn't seen the last access, so it isn't covered.
        _ = Pass(Buffer(ResourceState.UniformRead, V));

        Assert.Equal(
            ["b1 UniformRead@V>UniformRead@C", "b1 UniformRead@V>StorageReadWrite@C"],
            Pass(Buffer(ResourceState.UniformRead, C), Buffer(ResourceState.StorageReadWrite, C)));
    }

    [Fact]
    public void Need_ConflictPastRangeBase_ReportsIt()
    {
        _tracker.BeginPass();
        Assert.True(_tracker.Need(Texture(ResourceState.SampledRead, new SubresourceRange(2, 1, 1, 1), F), out _, out _, out _));

        bool ok = _tracker.Need(Texture(ResourceState.StorageRead, Whole, C), out ResourceState held, out int mip, out int layer);

        Assert.False(ok);
        Assert.Equal((ResourceState.SampledRead, 2, 1), (held, mip, layer));
    }

    [Fact]
    public void SameTextureTwiceInPass_OneMergedTransition()
    {
        Assert.Equal(
            ["t5[m0+2,l0+1] Undefined>ColorTarget"],
            Pass(Texture(ResourceState.ColorTarget, new SubresourceRange(0, 1, 0, 1)), Texture(ResourceState.ColorTarget, new SubresourceRange(1, 1, 0, 1))));
    }

    [Fact]
    public void NewReadState_TransitionsFromLowestCurrentState()
    {
        _ = Pass(Buffer(ResourceState.VertexBuffer), Buffer(ResourceState.UniformRead, V));

        Assert.Equal(["b1 VertexBuffer>StorageRead@VF"], Pass(Buffer(ResourceState.StorageRead, F)));
    }

    private static SubresourceRange Whole => new(0, 3, 0, 2);

    private static ResourceUse Buffer(ResourceState state, ShaderStages stages = ShaderStages.None) => ResourceUse.Buffer(1, state, stages);

    private static ResourceUse Texture(ResourceState state, SubresourceRange range, ShaderStages stages = ShaderStages.None) => ResourceUse.Texture(5, state, range, stages);

    private List<string> Pass(params ResourceUse[] uses)
    {
        _tracker.BeginPass();
        foreach (ResourceUse use in uses)
        {
            Assert.True(_tracker.Need(use, out _, out _, out _));
        }

        return Texts(_tracker.EndPass());
    }

    private (int States, ShaderStages Stages) Commit(bool isTexture, ulong id, int mip = 0, int layer = 0)
    {
        _tracker.Commit();
        return _tracker.Committed(isTexture, id, mip, layer)!.Value;
    }
}
