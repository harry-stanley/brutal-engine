using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Conformance.DeviceLost;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Misuse;

/// <summary>
/// A validated device for the misuse rows that lose it: on the fixture's backend (through a <see cref="RefusingBackend"/>,
/// which can refuse a recovery's new device) and allocator, logging to a <see cref="LossLog"/>, because a loss logs one
/// <c>Error</c> line by design. <see cref="Finish"/>, the row's last step, applies the fixture's rules: validation
/// counters and leaks (<see cref="FrameGraphTests.CloseCounted"/>), then <see cref="LossLog.Check"/>. A failed row only
/// releases (<see cref="Dispose"/>), so its own failure isn't hidden.
/// </summary>
/// <remarks>Made, used and disposed on the test's thread.</remarks>
internal sealed class LostDevice : IDisposable
{
    private LostDevice(GraphicsDevice device, LossLog log, RefusingBackend backend) => (Device, Log, Backend) = (device, log, backend);

    public GraphicsDevice Device { get; }

    /// <summary>Gets the log the device logs to; announce each loss the row causes with <see cref="LossLog.ExpectLossLine"/>.</summary>
    public LossLog Log { get; }

    /// <summary>Gets the backend wrapper the device was created through.</summary>
    public RefusingBackend Backend { get; }

    /// <summary>Opens the device; creation must succeed.</summary>
    public static LostDevice Open(ConformanceFixture fixture)
    {
        var log = new LossLog();
        var backend = new RefusingBackend(fixture.Backend);
        Result<GraphicsDevice> device = GraphicsDevice.Create(backend, fixture.Options with { Logger = log.Logger });
        if (!device.IsSuccess)
        {
            log.Dispose();
            Assert.Fail(device.ToString());
        }

        return new LostDevice(device.Value, log, backend);
    }

    /// <summary>Releases the device and the log without checking anything. Idempotent.</summary>
    public void Dispose()
    {
        try
        {
            Device.Dispose();
        }
        finally
        {
            Log.Dispose();
        }
    }

    /// <summary>Applies the device rules and disposes the device, then applies the log rule.</summary>
    public void Finish()
    {
        FrameGraphTests.CloseCounted(Device);
        Log.Check();
    }

    /// <summary>
    /// Forwards to the suite's backend, except that it refuses the next device creation after <see cref="RefuseNextDevice"/>
    /// is set (once, with <see cref="ErrorKind.Unavailable"/>), as a backend whose adapter went away would.
    /// </summary>
    internal sealed class RefusingBackend(IGraphicsBackend inner) : IGraphicsBackend
    {
        /// <summary>Gets or sets whether the next <see cref="CreateDevice"/> fails; it clears itself when it does.</summary>
        public bool RefuseNextDevice { get; set; }

        public string Name => inner.Name;

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
        {
            if (!RefuseNextDevice)
            {
                return inner.CreateDevice(request, adapterIndex, objects);
            }

            RefuseNextDevice = false;
            return new EngineError(ErrorKind.Unavailable, "the conformance suite refused this device");
        }
    }
}
