using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;

/// <summary>
/// The public backend as a host makes it, with a recording log, a tracking allocator and destroy counters, for the rows
/// that create devices through <c>VulkanBackend.CreateDevice</c>. Each device made this way owns a validated instance of
/// its own, so a surface or device left alive at the instance's destruction is a validation error in <see cref="Sink"/>.
/// </summary>
internal sealed class BackendRig : IDisposable
{
    public BackendRig()
    {
        Sink = new ValidationLog();
        (Logger, _) = ValidationLog.Create(Sink);
        Result<VulkanBackend> backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = Logger });
        Assert.True(backend.IsSuccess, backend.ToString());
        Backend = backend.Value;
    }

    public ValidationLog Sink { get; }

    public Logger Logger { get; }

    public VulkanBackend Backend { get; }

    public TrackingAllocator Allocator { get; } = new(new HeapAllocator(), nameof(BackendRig));

    public InstanceFactory.DestroyTracker Instances { get; } = new();

    public InstanceFactory.DestroyTracker Surfaces { get; } = new();

    public InstanceFactory.DestroyTracker Devices { get; } = new();

    public ValidationSink.HandleTracker SinkHandles { get; } = new();

    /// <summary>The source the front end would hand the backend for a window, made through Graphics' internal constructor.</summary>
    public static WindowSurfaceSource Source(IWindow window, IVulkanSurfaceSource? source = null) => NewSource(window, source ?? window.VulkanSurface ?? throw new ArgumentException("The window has no Vulkan surface source.", nameof(window)));

    public BackendDeviceRequest Request(WindowSurfaceSource? surface = null) => new()
    {
        Logger = Logger,
        Allocator = Allocator,
        Validation = true,
        FramesInFlight = 2,
        GpuTimeout = TimeSpan.FromSeconds(5),
        ApplicationName = nameof(BackendRig),
        CompatibleSurface = surface,
    };

    public VulkanBackend.DeviceProbes Probes(VulkanFaultInjector? faults = null) =>
        new(new VulkanCallGate { Faults = faults }) { Instances = Instances, Surfaces = Surfaces, Devices = Devices, SinkHandles = SinkHandles };

    public IReadOnlyList<GraphicsAdapterInfo> Enumerate(BackendDeviceRequest request)
    {
        Result<IReadOnlyList<GraphicsAdapterInfo>> adapters = Backend.EnumerateAdapters(request);
        Assert.True(adapters.IsSuccess, adapters.ToString());
        return adapters.Value;
    }

    /// <summary>The indexes of the adapters an enumeration with the request accepts.</summary>
    public int[] Suitable(BackendDeviceRequest request) => [.. Enumerate(request).Where(a => a.RejectionReasons.Count == 0).Select(a => a.Index)];

    /// <summary>Asserts that nothing was logged at Warning or above: validation messages, backend leaks or failures.</summary>
    public void AssertNoWarnings() =>
        Assert.True(!Sink.Entries.Any(e => e.Level >= LogLevel.Warning), string.Join('\n', Sink.Entries.Where(e => e.Level >= LogLevel.Warning).Select(e => e.Message)));

    public void Dispose() => Logger.Dispose();

    /// <summary><c>WindowSurfaceSource(IWindow window, IVulkanSurfaceSource source)</c>, internal to Graphics.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern WindowSurfaceSource NewSource(IWindow window, IVulkanSurfaceSource source);
}
