using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Lifetimes;

/// <summary>
/// The Handles and lifetime category (docs/design/graphics.md section 15, and section 1 for the rules): stale, null and
/// foreign handles of every kind, destruction deferred until the frame that may use an object has completed, observed
/// through the backend's object count, and the rules for views and bind groups whose resources are destroyed.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class HandleTests
{
    public static TheoryData<BackendObjectKind> Kinds => new(Enum.GetValues<BackendObjectKind>());

    [Theory]
    [MemberData(nameof(Kinds))]
    public void StaleNullForeign_PerKind(BackendObjectKind kind) => ConformanceFixture.Run(fixture =>
    {
        using var kit = new HandleKit(fixture.Device);
        using var other = new HandleKit(fixture.CreateDevice(fixture.Options).Value);
        object handle = kit.Create(kind, "subject");
        _ = other.Create(kind, "foreign 1");
        object foreign = other.Create(kind, "foreign 2");

        // Both kits made the same objects in the same order, so the second foreign object's slot was never issued here.
        Assert.True(HandleKit.Value(foreign).Index > HandleKit.Value(handle).Index, $"{foreign} could match a live {kind} here.");
        int live = fixture.Device.Statistics.LiveObjects;

        ArgumentException isNull = Assert.Throws<ArgumentException>(() => kit.Destroy(HandleKit.Null(kind)));
        Assert.Equal(HandleKit.DestroyParameter(kind), isNull.ParamName);
        StaleHandleException isForeign = Assert.Throws<StaleHandleException>(() => kit.Destroy(foreign));
        Assert.Equal(HandleKit.Value(foreign), isForeign.Handle);
        Assert.Equal(live, fixture.Device.Statistics.LiveObjects);

        kit.Destroy(handle);
        int destroyed = fixture.Device.Statistics.LiveObjects;
        StaleHandleException isStale = Assert.Throws<StaleHandleException>(() => kit.Destroy(handle));
        Assert.Equal(HandleKit.Value(handle), isStale.Handle);
        Assert.True(destroyed < live, $"Destroying {handle} left {destroyed} of {live} objects.");
        Assert.Equal(destroyed, fixture.Device.Statistics.LiveObjects);
    });

    // A swapchain needs a window, which the Swapchain category's rows bring; a handle this device never issued is what a
    // stale or foreign one looks like to it.
    [Fact]
    public void Swapchain_NullOrNeverIssued_Throws() => ConformanceFixture.Run(static fixture =>
    {
        var neverIssued = new SwapchainHandle(new Handle(0, 1));

        Assert.Equal("swapchain", Assert.Throws<ArgumentException>(() => fixture.Device.Destroy(default(SwapchainHandle))).ParamName);
        Assert.Equal("swapchain", Assert.Throws<ArgumentException>(() => fixture.Device.GetSwapchainInfo(default)).ParamName);
        Assert.Equal(neverIssued.Value, Assert.Throws<StaleHandleException>(() => fixture.Device.Destroy(neverIssued)).Handle);
        Assert.Equal(neverIssued.Value, Assert.Throws<StaleHandleException>(() => fixture.Device.GetSwapchainInfo(neverIssued)).Handle);
    });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DestroyInFrame_DeferredFramesInFlight(int framesInFlight) => ConformanceFixture.Run(fixture =>
        DestroyEveryKind(fixture, framesInFlight, inFrame: true));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void DestroyBetweenFrames_DeferredFramesInFlight(int framesInFlight) => ConformanceFixture.Run(fixture =>
        DestroyEveryKind(fixture, framesInFlight, inFrame: false));

    [Fact]
    public void DestroyBeforeTheFirstFrame_DestroysAtOnce() => ConformanceFixture.Run(static fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            using var kit = new HandleKit(device);
            List<(BackendObjectKind Kind, ulong Id)> ids = [];
            foreach (object handle in CreateEveryKind(kit, backend, ids))
            {
                kit.Destroy(handle);
            }

            Assert.All(ids, id => Assert.False(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} is still alive."));
        }
    });

    // The group binds the buffer at 0, the view at 1 and the sampler at 2; destroying the texture destroys the view.
    [Theory]
    [InlineData(BackendObjectKind.Buffer, 0, BackendObjectKind.Buffer, "bound buffer")]
    [InlineData(BackendObjectKind.TextureView, 1, BackendObjectKind.TextureView, "bound view")]
    [InlineData(BackendObjectKind.Sampler, 2, BackendObjectKind.Sampler, "bound sampler")]
    [InlineData(BackendObjectKind.Texture, 1, BackendObjectKind.TextureView, "bound view")]
    public void DependentViewsAndBindGroups(BackendObjectKind destroyed, int binding, BackendObjectKind named, string name) => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            using var kit = new HandleKit(device);
            var buffer = (BufferHandle)kit.Create(BackendObjectKind.Buffer, "bound buffer");
            var texture = (TextureHandle)kit.Create(BackendObjectKind.Texture, "bound texture");
            TextureViewHandle view = kit.CreateView(texture, "bound view");
            var sampler = (SamplerHandle)kit.Create(BackendObjectKind.Sampler, "bound sampler");
            BindGroupHandle group = kit.CreateGroup(buffer, view, sampler, "dependent group");
            var pipeline = (ComputePipelineHandle)kit.Create(BackendObjectKind.ComputePipeline, "pipeline");
            ulong[] textureIds = [backend.Objects.GetId(texture), backend.Objects.GetId(device.GetDefaultView(texture)), backend.Objects.GetId(view)];
            object resource = destroyed switch
            {
                BackendObjectKind.Buffer => buffer,
                BackendObjectKind.TextureView => view,
                BackendObjectKind.Sampler => sampler,
                _ => texture,
            };

            kit.Destroy(resource);

            if (destroyed == BackendObjectKind.Texture)
            {
                // The texture took its default view and every other view with it, on the backend too.
                _ = Assert.Throws<StaleHandleException>(() => device.Destroy(view));
                _ = Assert.Throws<StaleHandleException>(() => device.GetDefaultView(texture));
                Assert.False(backend.IsLive(BackendObjectKind.Texture, textureIds[0]));
                Assert.False(backend.IsLive(BackendObjectKind.TextureView, textureIds[1]));
                Assert.False(backend.IsLive(BackendObjectKind.TextureView, textureIds[2]));
            }

            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            ComputePassEncoder pass = commands.BeginComputePass();
            pass.SetPipeline(pipeline);
            StaleHandleException stale = Assert.Throws<StaleHandleException>(() => pass.SetBindGroup(0, group));
            pass.End();
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

            Assert.Contains($"BindGroup 'dependent group': binding {binding} element 0 references {named} ", stale.Message, StringComparison.Ordinal);
            Assert.Contains($"'{name}', which was destroyed after the group was created.", stale.Message, StringComparison.Ordinal);
            Assert.True(device.WaitIdle().IsSuccess);
        }
    });

    // Destroying the bind group layout, the pipeline layout or both leaves the pipeline and bind group made from them
    // usable, with no validation message; each destroyed layout's backend object goes with the frame that destroyed its
    // last dependent (section 1).
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DestroyedLayouts_KeepPipelinesAndBindGroups(bool destroyGroupLayout, bool destroyLayout) => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            using var kit = new HandleKit(device);
            var groupLayout = (BindGroupLayoutHandle)kit.Create(BackendObjectKind.BindGroupLayout, "kept group layout");
            PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout }, DebugName = "kept layout" }).Value;
            ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(kit.Module, "cs"), DebugName = "dependent pipeline" }).Value;
            BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(kit.Buffer)), BindGroupEntry.FromTexture(1, device.GetDefaultView(kit.Texture)), BindGroupEntry.FromSampler(2, kit.Sampler)];
            BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription { Layout = groupLayout, Entries = entries, DebugName = "dependent group" }).Value;
            (BackendObjectKind Kind, ulong Id)[] layouts = [(BackendObjectKind.BindGroupLayout, backend.Objects.GetId(groupLayout)), (BackendObjectKind.PipelineLayout, backend.Objects.GetId(layout))];
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

            if (destroyGroupLayout)
            {
                kit.Destroy(groupLayout);
            }

            if (destroyLayout)
            {
                device.Destroy(layout);
            }

            // More frames than are in flight bind both, past the frame the layouts' destruction would have waited for.
            for (int frame = 0; frame < 3; frame++)
            {
                Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
                ComputePassEncoder pass = commands.BeginComputePass();
                pass.SetPipeline(pipeline);
                pass.SetBindGroup(0, group);
                pass.Dispatch(1);
                pass.End();
                Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            }

            Assert.True(device.WaitIdle().IsSuccess);
            Assert.All(layouts, id => Assert.True(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} was destroyed while its dependents live."));

            // The pipeline and group go in a frame; once it completed, a destroyed pipeline layout has gone with its pipeline,
            // and a destroyed group layout with its group only if its pipeline layout went too (else that still uses it).
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
            device.Destroy(pipeline);
            device.Destroy(group);
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            Assert.All(layouts, id => Assert.True(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} was destroyed before its dependents' frame completed."));
            Assert.True(device.WaitIdle().IsSuccess);
            Assert.Equal(!(destroyGroupLayout && destroyLayout), backend.IsLive(layouts[0].Kind, layouts[0].Id));
            Assert.Equal(!destroyLayout, backend.IsLive(layouts[1].Kind, layouts[1].Id));

            if (!destroyLayout)
            {
                device.Destroy(layout);
            }

            if (!destroyGroupLayout)
            {
                kit.Destroy(groupLayout);
            }

            Assert.True(device.WaitIdle().IsSuccess);
            Assert.All(layouts, id => Assert.False(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} is still alive."));
        }
    });

    // A frame group made from a group layout destroyed during its frame binds in that frame with no validation message
    // (section 1: frame groups aren't counted, their frame's deletion queue holds the layout). Binding needs a pipeline
    // whose layout names the group layout, and that keeps it alive too, so the pipeline and its layout are destroyed after
    // the dispatch in the same frame: only that frame's queue then holds the group layout, until the frame completed.
    [Fact]
    public void FrameGroup_LayoutDestroyedInItsFrame_BindsValidationClean() => ConformanceFixture.Run(static fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            using var kit = new HandleKit(device);
            var groupLayout = (BindGroupLayoutHandle)kit.Create(BackendObjectKind.BindGroupLayout, "frame group layout");
            PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout }, DebugName = "frame group pipeline layout" }).Value;
            ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(kit.Module, "cs"), DebugName = "frame group pipeline" }).Value;
            BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(kit.Buffer)), BindGroupEntry.FromTexture(1, device.GetDefaultView(kit.Texture)), BindGroupEntry.FromSampler(2, kit.Sampler)];
            (BackendObjectKind Kind, ulong Id)[] ids =
            [
                (BackendObjectKind.BindGroupLayout, backend.Objects.GetId(groupLayout)),
                (BackendObjectKind.PipelineLayout, backend.Objects.GetId(layout)),
                (BackendObjectKind.ComputePipeline, backend.Objects.GetId(pipeline)),
            ];
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
            BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription { Layout = groupLayout, Entries = entries, Lifetime = BindGroupLifetime.Frame }).Value;
            kit.Destroy(groupLayout);
            ComputePassEncoder pass = commands.BeginComputePass();
            pass.SetPipeline(pipeline);
            pass.SetBindGroup(0, group);
            pass.Dispatch(1);
            pass.End();
            device.Destroy(pipeline);
            device.Destroy(layout);
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

            Assert.All(ids, id => Assert.True(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} was destroyed before its frame completed."));
            Assert.True(device.WaitIdle().IsSuccess);
            Assert.All(ids, id => Assert.False(backend.IsLive(id.Kind, id.Id), $"{id.Kind} {id.Id} is still alive after its frame completed."));
        }
    });

    // Destroys one object of every kind, used in frame 0 where it can be, in frame 0 or right after it; each must stay
    // alive on the backend until frame FramesInFlight begins, which waits for frame 0 (docs/design/graphics.md section 1).
    private static void DestroyEveryKind(ConformanceFixture fixture, int framesInFlight, bool inFrame)
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture, framesInFlight);
        using (device)
        {
            using var kit = new HandleKit(device);
            List<(BackendObjectKind Kind, ulong Id)> ids = [];
            List<object> handles = CreateEveryKind(kit, backend, ids);
            int live = device.Statistics.LiveObjects;

            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            commands.CopyBufferToBuffer(new BufferCopy { Source = (BufferHandle)handles[(int)BackendObjectKind.Buffer], Destination = kit.Buffer, Size = 256 });
            ComputePassEncoder pass = commands.BeginComputePass();
            pass.SetPipeline((ComputePipelineHandle)handles[(int)BackendObjectKind.ComputePipeline]);
            pass.SetBindGroup(0, (BindGroupHandle)handles[(int)BackendObjectKind.BindGroup]);
            pass.Dispatch(1);
            pass.End();
            if (inFrame)
            {
                DestroyAll(kit, handles);
            }

            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            if (!inFrame)
            {
                DestroyAll(kit, handles);
            }

            // The handles are stale at once: the texture took its default view with it.
            Assert.Equal(live - ids.Count, device.Statistics.LiveObjects);
            for (int frame = 1; frame <= framesInFlight; frame++)
            {
                int before = backend.LiveCount;
                Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
                bool due = frame == framesInFlight;
                Assert.All(ids, id => Assert.True(backend.IsLive(id.Kind, id.Id) != due, $"{id.Kind} {id.Id} alive after frame {frame} began: {!due} expected."));
                Assert.Equal(due ? before - ids.Count : before, backend.LiveCount);
                Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
            }

            Assert.True(device.WaitIdle().IsSuccess);
        }
    }

    // One object of each kind, at the kind's index, with the backend ids of everything they hold (a texture's default view
    // too) appended to ids.
    private static List<object> CreateEveryKind(HandleKit kit, CountingBackendDevice backend, List<(BackendObjectKind Kind, ulong Id)> ids)
    {
        List<object> handles = [];
        foreach (BackendObjectKind kind in Enum.GetValues<BackendObjectKind>())
        {
            object handle = kit.Create(kind, $"destroyed {kind}");
            handles.Add(handle);
            ids.Add((kind, HandleKit.BackendId(backend.Objects, handle)));
            if (handle is TextureHandle texture)
            {
                ids.Add((BackendObjectKind.TextureView, backend.Objects.GetId(kit.Device.GetDefaultView(texture))));
            }
        }

        return handles;
    }

    private static void DestroyAll(HandleKit kit, List<object> handles)
    {
        foreach (object handle in handles)
        {
            kit.Destroy(handle);
        }
    }
}
