using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using Xunit;
using static BrutalEngine.Graphics.Tests.FrameGraph.TransitionText;

namespace BrutalEngine.Graphics.Tests.FrameGraph;

/// <summary>A bind group's use list, recorded at creation from its description and layout.</summary>
public sealed class BindGroupUsesTests
{
    private const ulong BufferId = 11;
    private const ulong TextureId = 21;
    private const ulong ViewId = 31;

    private readonly HandleTables _handles = new(new BackendObjectTable());
    private readonly UsageDerivation _views = new();
    private readonly Handle _buffer;
    private readonly Handle _view;
    private readonly Handle _sampler;

    public BindGroupUsesTests()
    {
        _buffer = _handles.Add(BackendObjectKind.Buffer, BufferId, "buffer");
        Handle texture = _handles.Add(BackendObjectKind.Texture, TextureId, "texture");
        _view = _handles.Add(BackendObjectKind.TextureView, ViewId, "view", texture);
        _sampler = _handles.Add(BackendObjectKind.Sampler, 41, "sampler");
        _views.AddView(ViewId, TextureId, new SubresourceRange(1, 2, 3, 1));
    }

    [Theory]
    [InlineData(BindingType.UniformBuffer, "b11 UniformRead@VC")]
    [InlineData(BindingType.StorageBuffer, "b11 StorageReadWrite@VC")]
    [InlineData(BindingType.ReadOnlyStorageBuffer, "b11 StorageRead@VC")]
    [InlineData(BindingType.SampledTexture, "t21[m1+2,l3+1] SampledRead@VC")]
    [InlineData(BindingType.StorageTexture, "t21[m1+2,l3+1] StorageReadWrite@VC")]
    public void Derive_EachBindingType_DerivesStateAtVisibility(BindingType type, string expected)
    {
        bool buffer = type is BindingType.UniformBuffer or BindingType.StorageBuffer or BindingType.ReadOnlyStorageBuffer;
        Handle layout = Layout(new BindGroupLayoutEntry(4, ShaderStages.Vertex | ShaderStages.Compute, type));
        BindGroupEntry[] entries = [buffer ? BindGroupEntry.FromBuffer(4, new BufferBinding(new BufferHandle(_buffer), 0, 16)) : BindGroupEntry.FromTexture(4, new TextureViewHandle(_view))];

        ResourceUse[] uses = BindGroupUses.Derive(Description(layout, entries), _handles, _views);

        Assert.Equal([expected], Texts(uses));
    }

    [Fact]
    public void Derive_SamplerAmongEntries_HasNoUseAndKeepsOrder()
    {
        Handle layout = Layout(
            new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.Sampler),
            new BindGroupLayoutEntry(1, ShaderStages.Fragment, BindingType.SampledTexture),
            new BindGroupLayoutEntry(2, ShaderStages.Vertex, BindingType.UniformBuffer));
        BindGroupEntry[] entries =
        [
            BindGroupEntry.FromSampler(0, new SamplerHandle(_sampler)),
            BindGroupEntry.FromTexture(1, new TextureViewHandle(_view)),
            BindGroupEntry.FromBuffer(2, new BufferBinding(new BufferHandle(_buffer), 0, 16)),
        ];

        ResourceUse[] uses = BindGroupUses.Derive(Description(layout, entries), _handles, _views);

        Assert.Equal(["t21[m1+2,l3+1] SampledRead@F", "b11 UniformRead@V"], Texts(uses));
    }

    [Fact]
    public void Derive_BindingNumbersNotPositions_UsesEachBindingsTypeAndVisibility()
    {
        // Binding numbers differ from layout positions, and the entries come in another order than the layout.
        Handle layout = Layout(
            new BindGroupLayoutEntry(5, ShaderStages.Vertex, BindingType.UniformBuffer),
            new BindGroupLayoutEntry(2, ShaderStages.Fragment, BindingType.SampledTexture),
            new BindGroupLayoutEntry(0, ShaderStages.Compute, BindingType.StorageBuffer));
        BindGroupEntry[] entries =
        [
            BindGroupEntry.FromTexture(2, new TextureViewHandle(_view)),
            BindGroupEntry.FromBuffer(0, new BufferBinding(new BufferHandle(_buffer), 0, 16)),
            BindGroupEntry.FromBuffer(5, new BufferBinding(new BufferHandle(_buffer), 0, 16)),
        ];

        ResourceUse[] uses = BindGroupUses.Derive(Description(layout, entries), _handles, _views);

        Assert.Equal(["t21[m1+2,l3+1] SampledRead@F", "b11 StorageReadWrite@C", "b11 UniformRead@V"], Texts(uses));
    }

    [Fact]
    public void Get_PersistentGroup_ReturnsItsUses()
    {
        var groups = new BindGroupUses();
        groups.Reserve(false, 0);
        groups.AddPersistent(51, [ResourceUse.Buffer(BufferId, ResourceState.UniformRead, ShaderStages.Vertex)]);

        Assert.Equal(["b11 UniformRead@V"], Texts(groups.Get(51)));
    }

    [Fact]
    public void Get_Unregistered_Throws()
    {
        var groups = new BindGroupUses();
        groups.Reserve(false, 0);
        groups.AddPersistent(51, []);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => groups.Get(52).Length);

        Assert.Contains("bind group with backend id 52", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FrameGroups_PastInitialRoom_EachKeepsItsUsesUntilReleased()
    {
        var groups = new BindGroupUses();
        groups.Reserve(false, 0);
        groups.AddPersistent(1000, [ResourceUse.Buffer(5, ResourceState.VertexBuffer)]);
        Handle layout = Layout(new BindGroupLayoutEntry(0, ShaderStages.Fragment, BindingType.SampledTexture), new BindGroupLayoutEntry(1, ShaderStages.Compute, BindingType.StorageBuffer));
        BindGroupEntry[] entries = [BindGroupEntry.FromTexture(0, new TextureViewHandle(_view)), BindGroupEntry.FromBuffer(1, new BufferBinding(new BufferHandle(_buffer), 0, 16))];

        // 30 groups of two uses each: past the frame list's 16 uses and 16 groups.
        for (ulong id = 1; id <= 30; id++)
        {
            groups.Reserve(true, entries.Length);
            groups.AddFrame(id, Description(layout, entries, BindGroupLifetime.Frame), _handles, _views);
        }

        for (ulong id = 1; id <= 30; id++)
        {
            Assert.Equal(["t21[m1+2,l3+1] SampledRead@F", "b11 StorageReadWrite@C"], Texts(groups.Get(id)));
        }

        groups.ReleaseFrame();

        Assert.Equal(1, groups.Count);
        Assert.Throws<InvalidOperationException>(() => groups.Get(1).Length);
        Assert.Throws<InvalidOperationException>(() => groups.Get(30).Length);
        Assert.Equal(["b5 VertexBuffer"], Texts(groups.Get(1000)));
    }

    [Fact]
    public void FrameGroups_EmptyPastInitialRoom_AddAfterReserve()
    {
        var groups = new BindGroupUses();
        Handle layout = Layout();

        // 20 frame groups with no entries: past the frame list's 16 groups, with no uses to make room for.
        for (ulong id = 1; id <= 20; id++)
        {
            groups.Reserve(true, 0);
            groups.AddFrame(id, Description(layout, [], BindGroupLifetime.Frame), _handles, _views);
        }

        for (ulong id = 1; id <= 20; id++)
        {
            Assert.True(groups.Get(id).IsEmpty);
        }

        groups.ReleaseFrame();

        Assert.Equal(0, groups.Count);
    }

    [Fact]
    public void FrameGroups_DifferentUses_EachGetsItsOwnRange()
    {
        var groups = new BindGroupUses();
        Handle uniform = Layout(new BindGroupLayoutEntry(0, ShaderStages.Vertex, BindingType.UniformBuffer));
        Handle storage = Layout(new BindGroupLayoutEntry(0, ShaderStages.Compute, BindingType.StorageBuffer));
        BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(new BufferHandle(_buffer), 0, 16))];
        groups.Reserve(true, 1);
        groups.AddFrame(1, Description(uniform, entries, BindGroupLifetime.Frame), _handles, _views);
        groups.Reserve(true, 1);
        groups.AddFrame(2, Description(storage, entries, BindGroupLifetime.Frame), _handles, _views);

        Assert.Equal(["b11 UniformRead@V"], Texts(groups.Get(1)));
        Assert.Equal(["b11 StorageReadWrite@C"], Texts(groups.Get(2)));
    }

    [Fact]
    public void ReleaseFrame_ThenSameIdAsFrameGroup_RegistersAgain()
    {
        var groups = new BindGroupUses();
        Handle layout = Layout(new BindGroupLayoutEntry(0, ShaderStages.Vertex, BindingType.UniformBuffer));
        BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(new BufferHandle(_buffer), 0, 16))];
        groups.Reserve(true, 1);
        groups.AddFrame(1, Description(layout, entries, BindGroupLifetime.Frame), _handles, _views);
        groups.ReleaseFrame();

        groups.Reserve(true, 1);
        groups.AddFrame(1, Description(layout, entries, BindGroupLifetime.Frame), _handles, _views);

        Assert.Equal(1, groups.Count);
        Assert.Equal(["b11 UniformRead@V"], Texts(groups.Get(1)));
    }

    [Fact]
    public void RemoveAndClear_DropEntries()
    {
        var groups = new BindGroupUses();
        groups.Reserve(false, 0);
        groups.AddPersistent(1, []);
        groups.Reserve(false, 0);
        groups.AddPersistent(2, []);

        groups.Remove(1);
        groups.Remove(99);

        Assert.Equal(1, groups.Count);
        groups.Clear();
        Assert.Equal(0, groups.Count);
    }

    private static BindGroupDescription Description(Handle layout, BindGroupEntry[] entries, BindGroupLifetime lifetime = BindGroupLifetime.Persistent) =>
        new() { Layout = new BindGroupLayoutHandle(layout), Entries = entries, Lifetime = lifetime };

    private Handle Layout(params BindGroupLayoutEntry[] entries)
    {
        Handle layout = _handles.Add(BackendObjectKind.BindGroupLayout, 61 + (ulong)_handles.LiveCount, "layout");
        _handles.SetLayoutEntries(layout, entries);
        return layout;
    }
}
