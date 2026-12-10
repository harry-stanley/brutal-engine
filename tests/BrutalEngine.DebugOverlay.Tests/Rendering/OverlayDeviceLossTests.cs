using System;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>The overlay as a device-loss owner (docs/design/debug-overlay.md section 4, "Device loss").</summary>
public sealed class OverlayDeviceLossTests
{
    [Fact]
    public void DeviceLost_DropsHandlesWithoutDeviceCalls()
    {
        using var rig = new GpuRig();
        Overlay? overlay = null;
        (int Live, int Calls, bool Dropped)? seen = null;

        // Registered first, so the device calls it right after the overlay's OnDeviceLost.
        using GpuOwnerRegistration probe = rig.Device.RegisterOwner(new ProbeOwner(device =>
        {
            OverlayGpuObjects gpu = overlay!.Gpu!;
            bool dropped = gpu.VertexModule.IsNull && gpu.FragmentModule.IsNull && gpu.BindGroupLayout.IsNull && gpu.PipelineLayout.IsNull && gpu.Sampler.IsNull;
            seen = (device.Statistics.LiveObjects, rig.Backend.LastFake.Calls.Count, dropped);
        }));
        using Overlay created = rig.Create();
        overlay = created;
        Assert.True(overlay.Gpu!.Pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out _).IsSuccess);
        rig.LoseDevice();
        int calls = rig.Backend.LastFake.Calls.Count;
        Assert.Equal(6, rig.LiveObjects);

        Result recovered = rig.Device.Recover();

        // The overlay's callback destroyed nothing through the device, made no backend call and dropped every handle.
        Assert.True(recovered.IsSuccess, recovered.ToString());
        Assert.Equal((6, calls, true), seen);
        overlay.Dispose();
        rig.Device.ThrowIfLeaks();
    }

    [Fact]
    public void Recover_RecreatesObjects()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();

        rig.LoseAndRecover();

        // The five objects again, from the same descriptions, on the new backend device; no pipeline yet.
        RecordingBackend b = rig.Backend;
        Assert.Equal((4, 2, 2, 2, 0), (b.ShaderModules.Count, b.BindGroupLayouts.Count, b.PipelineLayouts.Count, b.Samplers.Count, b.GraphicsPipelines.Count));
        Assert.Equal(b.ShaderModules[0].Code, b.ShaderModules[2].Code);
        Assert.Equal(b.ShaderModules[1].Code, b.ShaderModules[3].Code);
        Assert.Equal((b.ShaderModules[0].DebugName, b.ShaderModules[1].DebugName), (b.ShaderModules[2].DebugName, b.ShaderModules[3].DebugName));
        Assert.Equal(b.BindGroupLayouts[0].Entries.ToArray(), b.BindGroupLayouts[1].Entries.ToArray());
        Assert.Equal([overlay.Gpu!.BindGroupLayout], b.PipelineLayouts[1].BindGroupLayouts.ToArray());
        Assert.Equal((b.PipelineLayouts[0].PushConstants, b.Samplers[0]), (b.PipelineLayouts[1].PushConstants, b.Samplers[1]));
        Assert.Equal((5, 5), (rig.LiveObjects, rig.Backend.LastFake.LiveObjectCount));

        overlay.Dispose();
        Assert.Equal(0, rig.LiveObjects);
        rig.Device.ThrowIfLeaks();
    }

    [Theory]
    [MemberData(nameof(OverlayGpuObjectsTests.Creations), MemberType = typeof(OverlayGpuObjectsTests))]
    public void RecreationFailure_IsReturned(string failing, FakeBackendOperation operation, int skip)
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        rig.LoseDevice();
        var scripted = new EngineError(ErrorKind.OutOfMemory, $"scripted failure of the {failing}", 9);
        rig.Backend.FailAfter(operation, skip, scripted);

        Result recovered = rig.Device.Recover();

        // Recover fails with the overlay's error; what the overlay recreated before it is destroyed again (into the
        // device's deletion queue, since a frame was submitted, so the backend doesn't see it yet).
        Assert.Equal(scripted, recovered.Error);
        Assert.Equal(0, rig.LiveObjects);
        Assert.True(overlay.Gpu!.PipelineLayout.IsNull);

        // A request then reports the missing objects instead of reaching the device, and Dispose still leaves no leak.
        Result<GraphicsPipelineHandle> pipeline = overlay.Gpu.Pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool created);
        Assert.Equal((ErrorKind.Unavailable, false, 0), (pipeline.Error.Kind, created, rig.Backend.GraphicsPipelines.Count));
        overlay.Dispose();
        rig.Device.ThrowIfLeaks();
    }

    [Fact]
    public void AfterRecover_PipelineRecreatedOnRequest()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;
        Assert.True(pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out _).IsSuccess);
        rig.LoseAndRecover();

        Result<GraphicsPipelineHandle> result = pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out bool created);

        // A new pipeline, from the recreated layout and modules; reused from then on.
        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal((true, 2), (created, rig.Backend.GraphicsPipelines.Count));
        OverlayGpuObjects gpu = overlay.Gpu;
        GraphicsPipelineDescription recreated = rig.Backend.GraphicsPipelines[1];
        Assert.Equal((gpu.PipelineLayout, gpu.VertexModule, gpu.FragmentModule), (recreated.Layout, recreated.Vertex.Module, recreated.Fragment!.Value.Module));
        Assert.Equal(result.Value, pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out bool again).Value);
        Assert.False(again);
        Assert.Equal(6, rig.LiveObjects);

        overlay.Dispose();
        rig.Device.ThrowIfLeaks();
    }

    [Fact]
    public void Request_BeforeRecreation_ReturnsUnavailable()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;
        rig.LoseDevice();

        // The recovery fails before the owners are recreated: the overlay's objects are dropped, and the device has no
        // backend device to ask about formats.
        rig.Script.FailNext(FakeBackendOperation.CreateDevice, new EngineError(ErrorKind.Unavailable, "scripted device failure"));
        Assert.True(rig.Device.Recover().IsFailure);
        Result<GraphicsPipelineHandle> refused = pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool created);

        Assert.Equal(ErrorKind.Unavailable, refused.Error.Kind);
        Assert.Equal("Overlay: its GPU objects were lost with the device and aren't recreated yet.", refused.Error.Message);
        Assert.False(created);

        // A later recovery brings everything back.
        Result recovered = rig.Device.Recover();
        Assert.True(recovered.IsSuccess, recovered.ToString());
        Assert.True(pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool recreated).IsSuccess);
        Assert.True(recreated);
    }

    // A device-loss owner that runs a check on a loss. Registered before an overlay, it runs after the overlay's
    // OnDeviceLost (the device calls the newest registration first), so the check sees what that callback left.
    private sealed class ProbeOwner(Action<GraphicsDevice> onLost) : IGpuResourceOwner
    {
        public void OnDeviceLost(GraphicsDevice device) => onLost(device);

        public Result OnDeviceRecreated(GraphicsDevice device) => Result.Success;
    }
}
