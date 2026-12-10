using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>
/// An <see cref="OverlayFixture"/> (platform, window, logger, native seam, tracking allocator) whose overlays get a device
/// on a <see cref="RecordingBackend"/> instead, so the tests read what the device was asked to create. One per test;
/// disposing it disposes the device, then the fixture, which checks its allocator for leaks.
/// </summary>
internal sealed class GpuRig : IDisposable
{
    public GpuRig()
    {
        Backend = new RecordingBackend(new FakeGraphicsBackend(Script));
        Device = GraphicsDevice.Create(Backend, new GraphicsDeviceOptions { Logger = Host.Logger }).Value;
    }

    public OverlayFixture Host { get; } = new();

    public FakeBackendScript Script { get; } = new();

    public RecordingBackend Backend { get; }

    public GraphicsDevice Device { get; }

    /// <summary>The device's front-end count of live objects.</summary>
    public int LiveObjects => Device.Statistics.LiveObjects;

    public Result<Overlay> TryCreate() => Overlay.Create(Host.Options() with { Device = Device }, Host.Native, Host.Allocator);

    public Overlay Create()
    {
        Result<Overlay> created = TryCreate();
        Assert.True(created.IsSuccess, created.ToString());
        return created.Value;
    }

    /// <summary>Loses the device as a driver would: its next frame's open fails with <see cref="ErrorKind.Unavailable"/>.</summary>
    public void LoseDevice()
    {
        Script.FailNext(FakeBackendOperation.BeginFrame, new EngineError(ErrorKind.Unavailable, "scripted loss", -4));
        _ = Device.BeginFrame(out CommandList commands);
        Assert.Equal(FrameStatus.DeviceLost, Device.SubmitFrame(commands));
    }

    public void LoseAndRecover()
    {
        LoseDevice();
        Result recovered = Device.Recover();
        Assert.True(recovered.IsSuccess, recovered.ToString());
    }

    /// <summary>The ids of the objects the newest fake device created, in order.</summary>
    public ulong[] CreatedIds() => [.. Backend.LastFake.Calls
        .Where(c => c.Operation is not (FakeBackendOperation.Destroy or FakeBackendOperation.SetDebugName) && c.Kind is not null && c.Id != 0)
        .Select(c => c.Id)];

    /// <summary>The ids and kinds the newest fake device destroyed, in order.</summary>
    public (ulong Id, BackendObjectKind Kind)[] Destroyed() =>
        [.. Backend.LastFake.Calls.Where(c => c.Operation == FakeBackendOperation.Destroy).Select(c => (c.Id, c.Kind!.Value))];

    public void Dispose()
    {
        Device.Dispose();
        Host.Dispose();
    }
}
