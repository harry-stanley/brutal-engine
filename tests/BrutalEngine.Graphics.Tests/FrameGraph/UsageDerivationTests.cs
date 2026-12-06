using System;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Recording;
using Xunit;
using static BrutalEngine.Graphics.Tests.FrameGraph.TransitionText;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>
/// The usage table of docs/design/graphics.md section 10: each recorded use derives its state at its stages, from the
/// backend ids in the stream and the registered views and bind groups.
/// </summary>
public sealed class UsageDerivationTests : IDisposable
{
    private readonly TrackingAllocator _allocator = new(new HeapAllocator(), "usage-derivation");
    private readonly CommandWriter _stream;
    private readonly UsageDerivation _derivation = new();

    public UsageDerivationTests()
    {
        _stream = new CommandWriter(_allocator);

        // Texture 20 with mips 0-3 and layers 0-1; view 30 sees mips 1-2 of layer 1, view 31 the whole texture.
        _derivation.AddView(30, 20, new SubresourceRange(1, 2, 1, 1));
        _derivation.AddView(31, 20, new SubresourceRange(0, 4, 0, 2));
        _derivation.AddView(32, 22, new SubresourceRange(0, 1, 0, 1));
        _derivation.Groups.AddPersistent(40, [ResourceUse.Buffer(10, ResourceState.UniformRead, ShaderStages.Vertex | ShaderStages.Compute)]);
        _derivation.Groups.AddPersistent(41, [ResourceUse.Buffer(10, ResourceState.StorageReadWrite, ShaderStages.Fragment | ShaderStages.Compute)]);
        _derivation.Groups.AddPersistent(42, [ResourceUse.Buffer(10, ResourceState.StorageRead, ShaderStages.Vertex | ShaderStages.Fragment)]);
        _derivation.Groups.AddPersistent(43, [ResourceUse.Texture(20, ResourceState.SampledRead, new SubresourceRange(1, 2, 1, 1), ShaderStages.Fragment)]);
        _derivation.Groups.AddPersistent(44, [ResourceUse.Texture(20, ResourceState.StorageReadWrite, new SubresourceRange(0, 4, 0, 2), ShaderStages.Compute)]);
        _derivation.Groups.AddPersistent(45, [ResourceUse.Texture(20, ResourceState.SampledRead, new SubresourceRange(1, 2, 1, 1), ShaderStages.Fragment)]);
    }

    public static TheoryData<string, string[]> Table() => new()
    {
        { "color attachment, Clear", ["t20[m1+2,l1+1] ColorTarget"] },
        { "color attachment, Load", ["t20[m1+2,l1+1] ColorTarget"] },
        { "color attachment, DontCare", ["t20[m1+2,l1+1] ColorTarget"] },
        { "two color attachments and depth", ["t20[m1+2,l1+1] ColorTarget", "t20[m0+4,l0+2] ColorTarget", "t22[m0+1,l0+1] DepthReadWrite"] },
        { "depth attachment only", ["t22[m0+1,l0+1] DepthReadWrite"] },
        { "uniform buffer group, render", ["t20[m1+2,l1+1] ColorTarget", "b10 UniformRead@V"] },
        { "storage buffer group, compute", ["b10 StorageReadWrite@C"] },
        { "read-only storage group, render", ["t20[m1+2,l1+1] ColorTarget", "b10 StorageRead@VF"] },
        { "sampled texture group, render", ["t22[m0+1,l0+1] DepthReadWrite", "t20[m1+2,l1+1] SampledRead@F"] },
        { "storage texture group, compute", ["t20[m0+4,l0+2] StorageReadWrite@C"] },
        { "vertex buffer", ["t20[m1+2,l1+1] ColorTarget", "b10 VertexBuffer"] },
        { "index buffer", ["t20[m1+2,l1+1] ColorTarget", "b11 IndexBuffer"] },
        { "buffer to buffer copy", ["b10 CopySource", "b11 CopyDestination"] },
        { "buffer to texture copy", ["b10 CopySource", "t20[m3+1,l1+1] CopyDestination"] },
        { "texture to buffer copy", ["b11 CopyDestination", "t20[m2+1,l0+1] CopySource"] },
        { "texture to texture copy", ["t20[m1+1,l1+1] CopySource", "t22[m2+1,l3+1] CopyDestination"] },
        { "debug group outside a pass", [] },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void EachRecordedUse_DerivesState(string row, string[] expected)
    {
        Record(row);
        var uses = new UseList();

        int end = _derivation.ForPass(_stream.Written, 0, uses);

        Assert.Equal(expected, Texts(uses.Items));
        Assert.Equal(_stream.Written.Length, end);
    }

    [Fact]
    public void ForPass_GroupSeenByNoStageOfPass_HasNoUse()
    {
        // Group 43 is visible to fragment only, bound in a compute pass; group 40 (vertex and compute) gives compute.
        ComputePass(43, 40);
        var uses = new UseList();

        _ = _derivation.ForPass(_stream.Written, 0, uses);

        Assert.Equal(["b10 UniformRead@C"], Texts(uses.Items));
    }

    [Fact]
    public void ForPass_SecondUnit_StartsAtOffsetAndEndsAtItsEnd()
    {
        CommandRecords.CopyBuffer(_stream, 10, 11);
        int first = _stream.Written.Length;
        RenderPass([30], 0, 40);
        CommandRecords.CopyBuffer(_stream, 12, 13);
        var uses = new UseList();

        int end = _derivation.ForPass(_stream.Written, first, uses);
        int next = _derivation.ForPass(_stream.Written, end, uses);

        Assert.Equal(["t20[m1+2,l1+1] ColorTarget", "b10 UniformRead@V", "b12 CopySource", "b13 CopyDestination"], Texts(uses.Items));
        Assert.Equal(_stream.Written.Length, next);
    }

    [Fact]
    public void ForPass_ManyUses_GrowsListAndKeepsOrder()
    {
        // 30 uses, past the list's initial 16, in one group's entry order.
        var groupUses = new ResourceUse[30];
        string[] expected = new string[30];
        for (int i = 0; i < groupUses.Length; i++)
        {
            groupUses[i] = ResourceUse.Buffer(100UL + (ulong)i, ResourceState.StorageReadWrite, ShaderStages.Compute);
            expected[i] = $"b{100 + i} StorageReadWrite@C";
        }

        _derivation.Groups.AddPersistent(60, groupUses);
        ComputePass(60);
        var uses = new UseList();

        _ = _derivation.ForPass(_stream.Written, 0, uses);

        Assert.Equal(expected, Texts(uses.Items));
    }

    [Fact]
    public void ForPass_UnregisteredView_Throws()
    {
        RenderPass([33]);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _derivation.ForPass(_stream.Written, 0, new UseList()));

        Assert.Contains("texture view with backend id 33", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ForPass_UnregisteredGroup_Throws()
    {
        ComputePass(46);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _derivation.ForPass(_stream.Written, 0, new UseList()));

        Assert.Contains("bind group with backend id 46", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveViewAndClear_DropEntries()
    {
        _derivation.RemoveView(30);
        _derivation.RemoveView(99);
        _derivation.GetView(31, out ulong texture, out SubresourceRange range);

        Assert.Equal((20UL, new SubresourceRange(0, 4, 0, 2)), (texture, range));
        Assert.Throws<InvalidOperationException>(() => _derivation.GetView(30, out _, out _));
        _derivation.Clear();
        Assert.Throws<InvalidOperationException>(() => _derivation.GetView(31, out _, out _));
        Assert.Equal(0, _derivation.Groups.Count);
    }

    public void Dispose()
    {
        _stream.Dispose();
        _allocator.ThrowIfLeaks();
    }

    private void Record(string row)
    {
        Action record = row switch
        {
            "color attachment, Clear" => () => RenderPass([30], load: LoadOp.Clear),
            "color attachment, Load" => () => RenderPass([30], load: LoadOp.Load),
            "color attachment, DontCare" => () => RenderPass([30], load: LoadOp.DontCare),
            "two color attachments and depth" => () => RenderPass([30, 31], depth: 32),
            "depth attachment only" => () => RenderPass([], depth: 32),
            "uniform buffer group, render" => () => RenderPass([30], 0, 40),
            "storage buffer group, compute" => () => ComputePass(41),
            "read-only storage group, render" => () => RenderPass([30], 0, 42),
            "sampled texture group, render" => () => RenderPass([], 32, 43),
            "storage texture group, compute" => () => ComputePass(44),
            "vertex buffer" => () => RenderPass([30], vertex: 10),
            "index buffer" => () => RenderPass([30], index: 11),
            "buffer to buffer copy" => () => CommandRecords.CopyBuffer(_stream, 10, 11),
            "buffer to texture copy" => () => CommandRecords.CopyToTexture(_stream, 10, 20, mip: 3, layer: 1),
            "texture to buffer copy" => () => CommandRecords.CopyToBuffer(_stream, 20, 11, mip: 2),
            "texture to texture copy" => () => CommandRecords.CopyTexture(_stream, 20, 22, sourceMip: 1, destinationMip: 2, sourceLayer: 1, destinationLayer: 3),
            _ => () => _stream.Append(CommandKind.PushDebugGroup, new DebugGroupCommand()),
        };
        record();
    }

    private void RenderPass(ulong[] colors, ulong depth = 0, ulong group = 0, LoadOp load = LoadOp.Clear, ulong vertex = 0, ulong index = 0) =>
        CommandRecords.RenderPass(_stream, colors, depth, load, group == 0 ? [] : [group], vertex, index);

    private void ComputePass(params ulong[] groups) => CommandRecords.ComputePass(_stream, groups);
}
