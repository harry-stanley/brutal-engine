using System;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using Xunit;
using static BrutalEngine.Graphics.Tests.FrameGraph.TransitionText;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>A bind group's use list, registered by the group's backend id.</summary>
public sealed class BindGroupUsesTests
{
    private const ulong BufferId = 11;

    [Fact]
    public void Get_PersistentGroup_ReturnsItsUses()
    {
        var groups = new BindGroupUses();
        groups.AddPersistent(51, [ResourceUse.Buffer(BufferId, ResourceState.UniformRead, ShaderStages.Vertex)]);

        Assert.Equal(["b11 UniformRead@V"], Texts(groups.Get(51)));
    }

    [Fact]
    public void Get_Unregistered_Throws()
    {
        var groups = new BindGroupUses();
        groups.AddPersistent(51, []);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => groups.Get(52).Length);

        Assert.Contains("bind group with backend id 52", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveAndClear_DropEntries()
    {
        var groups = new BindGroupUses();
        groups.AddPersistent(1, []);
        groups.AddPersistent(2, []);

        groups.Remove(1);
        groups.Remove(99);

        Assert.Equal(1, groups.Count);
        groups.Clear();
        Assert.Equal(0, groups.Count);
    }
}
