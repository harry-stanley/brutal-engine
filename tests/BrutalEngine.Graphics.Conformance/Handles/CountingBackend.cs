using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Conformance.Lifetimes;

/// <summary>
/// Wraps the suite's backend so a test sees the backend side of the front end's calls: the device it creates is wrapped
/// in a <see cref="CountingBackendDevice"/>, which counts creations and the backend objects alive. Nothing is changed on
/// the way through, so the wrapped backend is still the one under test.
/// </summary>
internal sealed class CountingBackend(IGraphicsBackend inner) : IGraphicsBackend
{
    /// <summary>Gets the wrapper of the device the backend created last, or <see langword="null"/> before the first.</summary>
    public CountingBackendDevice? Device { get; private set; }

    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <summary>
    /// Opens a device on the fixture's backend through a <see cref="CountingBackend"/>. The test disposes the device: the
    /// fixture checks it through its log, where <see cref="GraphicsDevice.Dispose"/> reports every leaked object and the
    /// backend every validation message.
    /// </summary>
    /// <param name="fixture">The test's fixture, whose backend, logger and allocator the device uses.</param>
    /// <param name="framesInFlight">The device's frames in flight.</param>
    /// <returns>The device and its backend wrapper.</returns>
    public static (GraphicsDevice Device, CountingBackendDevice Backend) Open(ConformanceFixture fixture, int framesInFlight = 2)
    {
        var backend = new CountingBackend(fixture.Backend);
        GraphicsDevice device = GraphicsDevice.Create(backend, fixture.Options with { FramesInFlight = framesInFlight }).Value;
        return (device, backend.Device!);
    }

    /// <inheritdoc/>
    public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

    /// <inheritdoc/>
    public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
    {
        Result<IBackendDevice> created = inner.CreateDevice(request, adapterIndex, objects);
        if (!created.TryGetValue(out IBackendDevice? device))
        {
            return created;
        }

        Device = new CountingBackendDevice(device, objects);
        return new Result<IBackendDevice>(Device);
    }
}
