using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Internal;
using BrutalEngine.Graphics.Tests.Device;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Graphics.Tests.DeviceLoss;

/// <summary>
/// The backend's leak report around a recovery (docs/design/graphics.md section 12): <c>Recover</c> disposes the old
/// backend device with <see cref="IBackendDevice.DisposeForRecovery"/>, so the objects it drops on purpose aren't logged
/// as backend leaks, while a normal <c>Dispose</c> still reports an object the backend device holds. The fake backend logs
/// its leak report as the Vulkan backend does (<c>Backend leak: ...</c>, at Error).
/// </summary>
public sealed class RecoveryLeakLogTests : IDisposable
{
    private const string LeakPrefix = "Backend leak: ";

    // A SPIR-V header the fake accepts (the front end checks only the format).
    private static readonly byte[] _spirV = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00];

    private readonly DeviceFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    // Live objects of every persistent kind when the device is lost: the old backend device still holds each one (a
    // normal Dispose would report each), and the recovery drops them all without a single backend leak line, or any
    // other line at Warning or above.
    [Fact]
    public void Recover_WithLiveObjects_LogsNoLeak()
    {
        GraphicsDevice device = _fixture.Create();
        FakeBackendDevice old = _fixture.BackendDevice;
        int made = MakeOneOfEach(device);
        Lose(device);
        Assert.Equal(made, old.LiveObjectCount);
        int logged = _fixture.Entries().Count;

        Assert.True(device.Recover().IsSuccess);

        Assert.True(old.IsDisposed);
        Assert.Equal(0, old.LiveObjectCount);
        Assert.Empty(Leaks());
        Assert.DoesNotContain(_fixture.Entries().Skip(logged), e => e.Level >= LogLevel.Warning);
    }

    // An object the backend device holds that the front end never created (so never destroys): GraphicsDevice.Dispose
    // still has the backend report it, once, at Error, and nothing else as a backend leak. The front end's own leaked
    // buffer is its own report's line, which it destroys before the backend device is disposed.
    [Fact]
    public void Dispose_WithLeakedObject_StillReportsIt()
    {
        GraphicsDevice device = _fixture.Create();
        _ = device.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex, DebugName = "front-end leak" }).Value;
        ulong leaked = Created(_fixture.BackendDevice.CreateBuffer(new BufferDescription { Size = 16, Usage = BufferUsage.Vertex }, BackendMemory.HostUpload)).Id;

        device.Dispose();

        Assert.Equal([(LogLevel.Error, $"Backend leak: Buffer id {leaked} was still alive at disposal and is destroyed now")], Leaks());
        Assert.Contains(_fixture.Entries(), e => e.Message == "Leak: Buffer 'front-end leak' was still alive when the device was disposed.");
    }

    // A recovery doesn't leave the device's disposal quiet: the new backend device's leak is still reported.
    [Fact]
    public void Dispose_AfterRecover_StillReportsLeaks()
    {
        GraphicsDevice device = _fixture.Create();
        _ = MakeOneOfEach(device);
        Lose(device);
        Assert.True(device.Recover().IsSuccess);
        ulong leaked = Created(_fixture.BackendDevice.CreateSampler(new SamplerDescription()));

        device.Dispose();

        Assert.Equal([(LogLevel.Error, $"Backend leak: Sampler id {leaked} was still alive at disposal and is destroyed now")], Leaks());
    }

    // The fake's report skips what isn't a leak, as the Vulkan backend's does: a frame-lifetime bind group of the last
    // submitted frame, which its slot's next frame would release, is still alive at disposal and isn't reported.
    [Fact]
    public void Dispose_FrameGroupOfTheLastFrame_NotReported()
    {
        GraphicsDevice device = _fixture.Create();
        BindGroupLayoutHandle layout = device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = Array.Empty<BindGroupLayoutEntry>() }).Value;
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.True(device.CreateBindGroup(new BindGroupDescription { Layout = layout, Entries = [], Lifetime = BindGroupLifetime.Frame }).IsSuccess);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        device.Destroy(layout);
        Assert.Equal(2, _fixture.BackendDevice.Calls.Count(call => call.Operation == FakeBackendOperation.CreateBindGroupLayout || call.Operation == FakeBackendOperation.CreateBindGroup));

        device.Dispose();

        Assert.Empty(Leaks());
    }

    // One live object of each persistent kind, a mapped buffer and a texture's default view among them; returns how many
    // backend objects that is.
    private static int MakeOneOfEach(GraphicsDevice device)
    {
        BufferHandle buffer = device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Uniform, Memory = MemoryIntent.Upload, DebugName = "uniforms" }).Value;
        TextureHandle texture = device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = TextureUsage.Sampled, DebugName = "atlas" }).Value;
        _ = device.CreateTextureView(new TextureViewDescription { Texture = texture, DebugName = "atlas view" }).Value;
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        ShaderModuleHandle module = device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, _spirV) } }).Value;
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.Sampler), new(1, ShaderStages.Vertex, BindingType.UniformBuffer) },
        }).Value;
        PipelineLayoutHandle pipelineLayout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } }).Value;
        _ = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = groupLayout,
            Entries = new[] { BindGroupEntry.FromSampler(0, sampler), BindGroupEntry.FromBuffer(1, new BufferBinding(buffer)) },
        }).Value;
        _ = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = pipelineLayout,
            Vertex = new(module, "vertexMain"),
            ColorTargets = new[] { new ColorTargetState(TextureFormat.Rgba8Unorm, null) },
        }).Value;
        _ = device.CreateComputePipeline(new ComputePipelineDescription { Layout = pipelineLayout, Compute = new(module, "main") }).Value;

        // The buffer, the texture, its default view, the view, the sampler, the module, both layouts, the bind group and
        // both pipelines.
        return 11;
    }

    // Loses the device at its next frame's submit, through the fault seam.
    private static void Lose(GraphicsDevice device)
    {
        device.Faults.InjectLoss(FaultSeam.Operation.Execute, 1, new EngineError(ErrorKind.Unavailable, "lost", -4));
        _ = device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, device.SubmitFrame(commands));
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    // The fake backend's leak lines, in order.
    private (LogLevel Level, string Message)[] Leaks() =>
        [.. _fixture.Entries().Where(e => e.Category == FakeBackendDevice.LogCategoryName && e.Message.StartsWith(LeakPrefix, StringComparison.Ordinal)).Select(e => (e.Level, e.Message))];
}
