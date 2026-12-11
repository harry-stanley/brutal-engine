using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.Graphics.Tests.Frames;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.Pipelines;

/// <summary>
/// Destroyed layouts and the objects made from them, against the fake backend (docs/design/graphics.md section 1,
/// "Dependent objects"): a destroyed bind group layout or pipeline layout goes stale at once, but its backend object lives
/// until the last pipeline layout, pipeline or persistent bind group made from it is destroyed and that frame completed.
/// </summary>
public sealed class LayoutLifetimeTests : IDisposable
{
    // The smallest structurally valid SPIR-V: the magic number (little-endian), then a version word.
    private static readonly byte[] _spirV = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00];

    private readonly DeviceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    // Each layout kind with each kind of dependent made from it; the two pipeline kinds have their own Destroy overloads.
    public static TheoryData<string> Chains() => ["BindGroupLayout>PipelineLayout", "BindGroupLayout>BindGroup", "PipelineLayout>GraphicsPipeline", "PipelineLayout>ComputePipeline"];

    public static TheoryData<string, int> ChainsByFramesInFlight()
    {
        var data = new TheoryData<string, int>();
        foreach (string chain in Chains())
        {
            for (int frames = 1; frames <= 3; frames++)
            {
                data.Add(chain, frames);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public void DestroyedLayout_KeptWhileDependentsLive(string chain)
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice backend = _fixture.BackendDevice;
        var made = Chain.Make(device, backend.Objects, chain);
        Frame(device);

        // Destroyed in a frame, then frames well past the deferral and an idle wait: the dependent still needs it.
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        made.DestroyLayout();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        for (int frame = 0; frame < 4; frame++)
        {
            Frame(device);
        }

        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Equal(0, Destroys(backend, made.LayoutKind, made.LayoutId));
        if (made.DependentKind == BackendObjectKind.PipelineLayout)
        {
            // A pipeline layout whose group layout was destroyed still makes pipelines.
            ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = new PipelineLayoutHandle(made.DependentHandle), Compute = new(made.Module, "main") }).Value;
            device.Destroy(pipeline);
        }

        made.DestroyDependent();
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Equal(1, Destroys(backend, made.LayoutKind, made.LayoutId));
        made.DestroyRest(device);
        device.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(ChainsByFramesInFlight))]
    public void DestroyedLayout_FreedAfterLastDependent(string chain, int framesInFlight)
    {
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { FramesInFlight = framesInFlight });
        FakeBackendDevice backend = _fixture.BackendDevice;
        var made = Chain.Make(device, backend.Objects, chain);
        Frame(device);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        made.DestroyLayout();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        made.DestroyDependent();
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        // Both go with the frame that destroyed the dependent: once its slot comes round again, never earlier.
        for (int frame = 1; frame <= framesInFlight; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
            int expected = frame == framesInFlight ? 1 : 0;
            Assert.Equal(expected, Destroys(backend, made.DependentKind, made.DependentId));
            Assert.Equal(expected, Destroys(backend, made.LayoutKind, made.LayoutId));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        Assert.True(DestroyIndex(backend, made.DependentId) < DestroyIndex(backend, made.LayoutId), "The layout was destroyed before its dependent.");
        made.DestroyRest(device);
        device.ThrowIfLeaks();
    }

    [Fact]
    public void DestroyedLayouts_LastDependentFreesEachInOrder()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice backend = _fixture.BackendDevice;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        ShaderModuleHandle module = device.CreateShaderModule(ModuleDescription()).Value;
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        BindGroupLayoutHandle other = device.CreateBindGroupLayout(SamplerLayout()).Value;
        // The same group layout at two group numbers: two references, dropped together.
        PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout, groupLayout } }).Value;
        ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(module, "main") }).Value;
        BindGroupHandle group = device.CreateBindGroup(SamplerGroup(groupLayout, sampler)).Value;
        BindGroupHandle otherGroup = device.CreateBindGroup(SamplerGroup(other, sampler)).Value;
        ulong[] ids = [Id(backend, groupLayout), Id(backend, layout), Id(backend, pipeline), Id(backend, group), Id(backend, other), Id(backend, otherGroup)];
        int callsBefore = backend.Calls.Count;

        device.Destroy(groupLayout);
        device.Destroy(layout);
        Assert.Empty(DestroysSince(backend, callsBefore));

        // The pipeline frees its layout; the group layout still has the bind group.
        device.Destroy(pipeline);
        Assert.Equal([(BackendObjectKind.ComputePipeline, ids[2]), (BackendObjectKind.PipelineLayout, ids[1])], DestroysSince(backend, callsBefore));

        device.Destroy(group);
        Assert.Equal(
            [(BackendObjectKind.ComputePipeline, ids[2]), (BackendObjectKind.PipelineLayout, ids[1]), (BackendObjectKind.BindGroup, ids[3]), (BackendObjectKind.BindGroupLayout, ids[0])],
            DestroysSince(backend, callsBefore));

        // A layout destroyed after its dependents is destroyed at once, as any object.
        int callsAfter = backend.Calls.Count;
        device.Destroy(otherGroup);
        device.Destroy(other);
        Assert.Equal([(BackendObjectKind.BindGroup, ids[5]), (BackendObjectKind.BindGroupLayout, ids[4])], DestroysSince(backend, callsAfter));

        device.Destroy(module);
        device.Destroy(sampler);
        device.ThrowIfLeaks();
    }

    [Theory]
    [InlineData(BackendObjectKind.BindGroupLayout)]
    [InlineData(BackendObjectKind.PipelineLayout)]
    public void DestroyedLayout_HandleStaleAtOnce(BackendObjectKind kind)
    {
        GraphicsDevice device = _fixture.Create();
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription { DebugName = "Linear" }).Value;
        ShaderModuleHandle module = device.CreateShaderModule(ModuleDescription("Shader")).Value;
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(SamplerLayout() with { DebugName = "Group layout" }).Value;
        PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout }, DebugName = "Layout" }).Value;
        ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(module, "main"), DebugName = "Pipeline" }).Value;
        BindGroupHandle group = device.CreateBindGroup(SamplerGroup(groupLayout, sampler) with { DebugName = "Group" }).Value;
        int live = device.Statistics.LiveObjects;

        if (kind == BackendObjectKind.BindGroupLayout)
        {
            device.Destroy(groupLayout);
            Assert.Equal(groupLayout.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(groupLayout)).Handle);
            Assert.Equal(groupLayout.Value, Assert.Throws<StaleHandleException>(() => device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } })).Handle);
            Assert.Equal(groupLayout.Value, Assert.Throws<StaleHandleException>(() => device.CreateBindGroup(SamplerGroup(groupLayout, sampler))).Handle);
        }
        else
        {
            device.Destroy(layout);
            Assert.Equal(layout.Value, Assert.Throws<StaleHandleException>(() => device.Destroy(layout)).Handle);
            Assert.Equal(layout.Value, Assert.Throws<StaleHandleException>(() => device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(module, "main") })).Handle);
        }

        // One object fewer, and the leak report no longer lists it.
        Assert.Equal(live - 1, device.Statistics.LiveObjects);
        string gone = kind == BackendObjectKind.BindGroupLayout ? "BindGroupLayout 'Group layout'" : "PipelineLayout 'Layout'";
        string[] all = ["Sampler 'Linear'", "ShaderModule 'Shader'", "BindGroupLayout 'Group layout'", "PipelineLayout 'Layout'", "ComputePipeline 'Pipeline'", "BindGroup 'Group'"];
        Assert.Equal(all.Where(line => line != gone), Assert.Throws<GpuResourceLeakException>(device.ThrowIfLeaks).LeakedObjects);

        device.Destroy(group);
        device.Destroy(pipeline);
        if (kind == BackendObjectKind.BindGroupLayout)
        {
            device.Destroy(layout);
        }
        else
        {
            device.Destroy(groupLayout);
        }

        device.Destroy(module);
        device.Destroy(sampler);
        device.ThrowIfLeaks();
    }

    [Fact]
    public void Dispose_KeptLayouts_LeakFree()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice backend = _fixture.BackendDevice;
        var objects = Objects.Make(device, backend.Objects);
        Frame(device);
        int callsBefore = backend.Calls.Count;

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        device.Destroy(objects.GroupLayout);
        device.Destroy(objects.Layout);
        device.Destroy(objects.Pipeline);
        device.Destroy(objects.Group);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        device.Destroy(objects.Module);
        device.Destroy(objects.Sampler);

        // Nothing is alive to the caller; the kept layouts went with their dependents' frame, each after them.
        device.ThrowIfLeaks();
        device.Dispose();
        Assert.DoesNotContain(_fixture.Entries(), entry => entry.Message.StartsWith("Leak:", StringComparison.Ordinal));
        (BackendObjectKind, ulong)[] destroyed = DestroysSince(backend, callsBefore);
        Assert.Equal(
            [
                (BackendObjectKind.ComputePipeline, objects.Ids[3]),
                (BackendObjectKind.PipelineLayout, objects.Ids[2]),
                (BackendObjectKind.BindGroup, objects.Ids[4]),
                (BackendObjectKind.BindGroupLayout, objects.Ids[1]),
            ],
            destroyed.Where(call => call.Item1 is not (BackendObjectKind.ShaderModule or BackendObjectKind.Sampler)));
        Assert.Equal(6, destroyed.Length);
        Assert.Equal(FakeBackendOperation.Dispose, backend.Calls[^1].Operation);
    }

    [Fact]
    public void Dispose_LiveDependent_ReportsDependent()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice backend = _fixture.BackendDevice;
        var objects = Objects.Make(device, backend.Objects);
        device.Destroy(objects.GroupLayout);
        device.Destroy(objects.Layout);
        device.Destroy(objects.Module);
        device.Destroy(objects.Sampler);

        // Only the dependents are leaks: the layouts they keep alive are theirs.
        Assert.Equal(["ComputePipeline 'Particles'", "BindGroup 'Material'"], Assert.Throws<GpuResourceLeakException>(device.ThrowIfLeaks).LeakedObjects);
        int callsBefore = backend.Calls.Count;

        device.Dispose();

        Assert.Equal(
            ["Leak: ComputePipeline 'Particles' was still alive when the device was disposed.", "Leak: BindGroup 'Material' was still alive when the device was disposed."],
            _fixture.Entries().Where(entry => entry.Message.StartsWith("Leak:", StringComparison.Ordinal)).Select(entry => entry.Message));
        // The leaked dependents, newest first, then the layouts they kept, the pipeline layout first, then the backend.
        Assert.Equal(
            [
                (FakeBackendOperation.Destroy, (BackendObjectKind?)BackendObjectKind.BindGroup, objects.Ids[4]),
                (FakeBackendOperation.Destroy, BackendObjectKind.ComputePipeline, objects.Ids[3]),
                (FakeBackendOperation.Destroy, BackendObjectKind.PipelineLayout, objects.Ids[2]),
                (FakeBackendOperation.Destroy, BackendObjectKind.BindGroupLayout, objects.Ids[1]),
                (FakeBackendOperation.Dispose, null, 0UL),
            ],
            backend.Calls.Skip(callsBefore).Select(call => (call.Operation, call.Kind, call.Id)));
    }

    // Frame groups aren't dependents: a layout destroyed in their frame goes with that frame, as any object.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void FrameGroup_LayoutDestroyedInItsFrame_FreedWithThatFrame(int framesInFlight)
    {
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { FramesInFlight = framesInFlight });
        FakeBackendDevice backend = _fixture.BackendDevice;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(SamplerLayout()).Value;
        ulong layoutId = Id(backend, groupLayout);
        Frame(device);

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        BindGroupHandle group = device.CreateBindGroup(SamplerGroup(groupLayout, sampler) with { Lifetime = BindGroupLifetime.Frame }).Value;
        device.Destroy(groupLayout);
        device.ThrowIfBindGroupUnusable(group);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        for (int frame = 1; frame <= framesInFlight; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
            Assert.Equal(frame == framesInFlight ? 1 : 0, Destroys(backend, BackendObjectKind.BindGroupLayout, layoutId));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        device.Destroy(sampler);
        device.ThrowIfLeaks();
    }

    [Fact]
    public void Recover_ForgetsKeptLayouts()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice old = _fixture.BackendDevice;
        var objects = Objects.Make(device, old.Objects);
        device.Destroy(objects.GroupLayout);
        device.Destroy(objects.Layout);
        device.Faults.InjectLoss(FaultSeam.Operation.Execute, 1, new EngineError(ErrorKind.Unavailable, "lost", -4));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));

        Assert.True(device.Recover().IsSuccess);

        // The new backend device issues the old ids again: the same objects get the same ids, and are ordinary objects.
        FakeBackendDevice backend = _fixture.BackendDevice;
        Assert.NotSame(old, backend);
        var again = Objects.Make(device, backend.Objects);
        Assert.Equal(objects.Ids, again.Ids);
        device.Destroy(again.Group);
        device.Destroy(again.Pipeline);
        device.Destroy(again.Layout);
        device.Destroy(again.GroupLayout);
        device.Destroy(again.Module);
        device.Destroy(again.Sampler);
        Assert.True(device.WaitIdle().IsSuccess);
        Assert.Equal(6, backend.Calls.Count(call => call.Operation == FakeBackendOperation.Destroy));
        Assert.All(again.Ids, id => Assert.Equal(1, backend.Calls.Count(call => call.Operation == FakeBackendOperation.Destroy && call.Id == id)));

        // Disposal destroys nothing for the old device (the fake rejects ids it never issued).
        int callsBefore = backend.Calls.Count;
        device.Dispose();
        Assert.DoesNotContain(backend.Calls.Skip(callsBefore), call => call.Operation == FakeBackendOperation.Destroy);
        Assert.Equal(FakeBackendOperation.Dispose, backend.Calls[^1].Operation);
    }

    // Between frames, so the last submitted frame's queue takes the entries: 64 fit before it must grow.
    [Theory]
    [InlineData(64, false)]
    [InlineData(63, true)]
    public void DestroyDependent_DeletionQueueCannotGrow(int queued, bool dependentQueued)
    {
        var failing = new FailingAllocator(_fixture.Allocator);
        GraphicsDevice device = _fixture.Create(_fixture.Options() with { Allocator = failing });
        FakeBackendDevice backend = _fixture.BackendDevice;
        var objects = Objects.Make(device, backend.Objects);
        var samplers = new SamplerHandle[queued];
        for (int i = 0; i < samplers.Length; i++)
        {
            samplers[i] = device.CreateSampler(new SamplerDescription()).Value;
        }

        device.Destroy(objects.Layout);
        Frame(device);
        foreach (SamplerHandle sampler in samplers)
        {
            device.Destroy(sampler);
        }

        failing.FailNext = true;
        Assert.ThrowsAny<OutOfMemoryException>(() => device.Destroy(objects.Pipeline));
        Assert.True(device.WaitIdle().IsSuccess);

        if (!dependentQueued)
        {
            // The pipeline's own entry didn't fit: nothing changed, and destroying it again finishes the job.
            Assert.Equal(objects.Ids[3], Id(backend, objects.Pipeline));
            Assert.Equal(0, Destroys(backend, BackendObjectKind.ComputePipeline, objects.Ids[3]));
            Assert.Equal(0, Destroys(backend, BackendObjectKind.PipelineLayout, objects.Ids[2]));
            device.Destroy(objects.Pipeline);
            Assert.True(device.WaitIdle().IsSuccess);
            Assert.Equal(1, Destroys(backend, BackendObjectKind.PipelineLayout, objects.Ids[2]));
        }
        else
        {
            // The pipeline is destroyed; the layout it kept didn't fit, so it stays alive (not a leak) until Dispose.
            Assert.Throws<StaleHandleException>(() => Id(backend, objects.Pipeline));
            Assert.Equal(1, Destroys(backend, BackendObjectKind.ComputePipeline, objects.Ids[3]));
            Assert.Equal(0, Destroys(backend, BackendObjectKind.PipelineLayout, objects.Ids[2]));
        }

        device.Destroy(objects.Group);
        device.Destroy(objects.GroupLayout);
        device.Destroy(objects.Module);
        device.Destroy(objects.Sampler);
        device.ThrowIfLeaks();
        device.Dispose();
        Assert.Equal(1, Destroys(backend, BackendObjectKind.PipelineLayout, objects.Ids[2]));
        Assert.True(DestroyIndex(backend, objects.Ids[2]) < backend.Calls.Count - 1);
        Assert.DoesNotContain(_fixture.Entries(), entry => entry.Message.StartsWith("Leak:", StringComparison.Ordinal));
    }

    [Fact]
    public void Destroy_KeptLayoutsAndDependents_DoNotAllocate()
    {
        GraphicsDevice device = _fixture.Create();
        _fixture.Script.RecordCalls = false;
        var sets = new Objects[8];
        for (int i = 0; i < sets.Length; i++)
        {
            sets[i] = Objects.Make(device, _fixture.BackendDevice.Objects);
        }

        Frame(device);

        // Warm up the paths once, then measure the rest: layouts kept, then freed by their last dependents.
        DestroyKeptFirst(device, sets[0]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < sets.Length; i++)
        {
            DestroyKeptFirst(device, sets[i]);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        device.ThrowIfLeaks();
    }

    private static void DestroyKeptFirst(GraphicsDevice device, Objects objects)
    {
        device.Destroy(objects.GroupLayout);
        device.Destroy(objects.Layout);
        device.Destroy(objects.Pipeline);
        device.Destroy(objects.Group);
        device.Destroy(objects.Module);
        device.Destroy(objects.Sampler);
    }

    private static void Frame(GraphicsDevice device)
    {
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    private static int Destroys(FakeBackendDevice backend, BackendObjectKind kind, ulong id) =>
        backend.Calls.Count(call => call.Operation == FakeBackendOperation.Destroy && call.Kind == kind && call.Id == id);

    private static int DestroyIndex(FakeBackendDevice backend, ulong id)
    {
        for (int i = 0; i < backend.Calls.Count; i++)
        {
            if (backend.Calls[i].Operation == FakeBackendOperation.Destroy && backend.Calls[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private static (BackendObjectKind, ulong)[] DestroysSince(FakeBackendDevice backend, int calls) =>
        [.. backend.Calls.Skip(calls).Where(call => call.Operation == FakeBackendOperation.Destroy).Select(call => (call.Kind!.Value, call.Id))];

    private static ulong Id(FakeBackendDevice backend, BindGroupLayoutHandle handle) => backend.Objects.GetId(handle);

    private static ulong Id(FakeBackendDevice backend, PipelineLayoutHandle handle) => backend.Objects.GetId(handle);

    private static ulong Id(FakeBackendDevice backend, ComputePipelineHandle handle) => backend.Objects.GetId(handle);

    private static ulong Id(FakeBackendDevice backend, BindGroupHandle handle) => backend.Objects.GetId(handle);

    private static ShaderModuleDescription ModuleDescription(string? debugName = null) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, _spirV) }, DebugName = debugName };

    private static BindGroupLayoutDescription SamplerLayout() =>
        new() { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute | ShaderStages.Fragment, BindingType.Sampler) } };

    private static BindGroupDescription SamplerGroup(BindGroupLayoutHandle layout, SamplerHandle sampler) =>
        new() { Layout = layout, Entries = new[] { BindGroupEntry.FromSampler(0, sampler) } };

    /// <summary>
    /// A sampler, a module, a group layout, a pipeline layout of it, a compute pipeline 'Particles' of that and a persistent
    /// bind group 'Material' of the group layout; <see cref="Ids"/> holds their backend ids in that order.
    /// </summary>
    private sealed record Objects(SamplerHandle Sampler, ShaderModuleHandle Module, BindGroupLayoutHandle GroupLayout, PipelineLayoutHandle Layout, ComputePipelineHandle Pipeline, BindGroupHandle Group, ulong[] Ids)
    {
        public static Objects Make(GraphicsDevice device, BackendObjectTable table)
        {
            SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
            ShaderModuleHandle module = device.CreateShaderModule(ModuleDescription()).Value;
            BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(SamplerLayout()).Value;
            PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } }).Value;
            ComputePipelineHandle pipeline = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(module, "main"), DebugName = "Particles" }).Value;
            BindGroupHandle group = device.CreateBindGroup(SamplerGroup(groupLayout, sampler) with { DebugName = "Material" }).Value;
            ulong[] ids = [table.GetId(module), table.GetId(groupLayout), table.GetId(layout), table.GetId(pipeline), table.GetId(group)];
            return new Objects(sampler, module, groupLayout, layout, pipeline, group, ids);
        }
    }

    /// <summary>One layout and one dependent of a chain, plus what they were made from.</summary>
    private sealed record Chain(
        BackendObjectKind LayoutKind,
        ulong LayoutId,
        Action DestroyLayout,
        BackendObjectKind DependentKind,
        ulong DependentId,
        Handle DependentHandle,
        Action DestroyDependent,
        ShaderModuleHandle Module,
        Action<GraphicsDevice> DestroyRest)
    {
        public static Chain Make(GraphicsDevice device, BackendObjectTable table, string chain)
        {
            SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
            ShaderModuleHandle module = device.CreateShaderModule(ModuleDescription()).Value;
            BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(SamplerLayout()).Value;
            ulong groupLayoutId = table.GetId(groupLayout);
            switch (chain)
            {
                case "BindGroupLayout>PipelineLayout":
                    PipelineLayoutHandle dependentLayout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } }).Value;
                    return new Chain(
                        BackendObjectKind.BindGroupLayout, groupLayoutId, () => device.Destroy(groupLayout),
                        BackendObjectKind.PipelineLayout, table.GetId(dependentLayout), dependentLayout.Value, () => device.Destroy(dependentLayout),
                        module, d => DestroyBase(d, module, sampler, default));
                case "BindGroupLayout>BindGroup":
                    BindGroupHandle group = device.CreateBindGroup(SamplerGroup(groupLayout, sampler)).Value;
                    return new Chain(
                        BackendObjectKind.BindGroupLayout, groupLayoutId, () => device.Destroy(groupLayout),
                        BackendObjectKind.BindGroup, table.GetId(group), group.Value, () => device.Destroy(group),
                        module, d => DestroyBase(d, module, sampler, default));
                default:
                    PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } }).Value;
                    if (chain == "PipelineLayout>GraphicsPipeline")
                    {
                        GraphicsPipelineHandle graphics = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
                        {
                            Layout = layout,
                            Vertex = new(module, "vertexMain"),
                            Fragment = new ShaderStage(module, "fragmentMain"),
                            ColorTargets = new[] { new ColorTargetState(TextureFormat.Rgba8Unorm, null) },
                        }).Value;
                        return new Chain(
                            BackendObjectKind.PipelineLayout, table.GetId(layout), () => device.Destroy(layout),
                            BackendObjectKind.GraphicsPipeline, table.GetId(graphics), graphics.Value, () => device.Destroy(graphics),
                            module, d => DestroyBase(d, module, sampler, groupLayout));
                    }

                    ComputePipelineHandle compute = device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new(module, "main") }).Value;
                    return new Chain(
                        BackendObjectKind.PipelineLayout, table.GetId(layout), () => device.Destroy(layout),
                        BackendObjectKind.ComputePipeline, table.GetId(compute), compute.Value, () => device.Destroy(compute),
                        module, d => DestroyBase(d, module, sampler, groupLayout));
            }
        }

        private static void DestroyBase(GraphicsDevice device, ShaderModuleHandle module, SamplerHandle sampler, BindGroupLayoutHandle groupLayout)
        {
            if (!groupLayout.IsNull)
            {
                device.Destroy(groupLayout);
            }

            device.Destroy(module);
            device.Destroy(sampler);
        }
    }
}
