using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Instances;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.DeviceLoss;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// One <see cref="VulkanDevice"/> made through its internal factory on an adapter of a validated instance the test owns,
/// with the front end's handle table, a tracking allocator and its own log, as <c>GraphicsDevice</c> would give it.
/// <see cref="Dispose"/> disposes the device, then checks the allocator for leaks.
/// </summary>
internal sealed class TestDevice : IDisposable
{
    public const int FramesInFlight = 2;

    private readonly Logger _logger;
    private bool _disposed;

    public TestDevice(VulkanInstance instance, GpuDevices.Adapter adapter, int framesInFlight = FramesInFlight, TimeSpan? timeout = null, bool validation = true, bool record = false)
    {
        Name = adapter.Candidate.Name;
        Log = new ValidationLog();
        (_logger, _) = ValidationLog.Create(Log);
        Allocator = new TrackingAllocator(new HeapAllocator(), "device " + Name);
        Request = new BackendDeviceRequest
        {
            Logger = _logger,
            Allocator = Allocator,
            Validation = validation,
            FramesInFlight = framesInFlight,
            GpuTimeout = timeout ?? TimeSpan.FromSeconds(5),
            ApplicationName = nameof(TestDevice),
        };
        Handles = new FrontEndHandles(new BackendObjectTable());
        Core = Created(GpuDevices.Create(instance, adapter, Gate, null));
        Commands = record ? new RecordingCommands { Inner = new FrameRecorder.NativeCommands(Core.Device) } : null;
        Info = new GraphicsAdapterInfo { Index = 0, Name = Name, Type = adapter.Candidate.Type, Driver = "test", ApiVersion = "test", RejectionReasons = [] };
        Result<VulkanDevice> device = VulkanDevice.Create(Parts(instance), Request, Handles.Table);
        if (!device.IsSuccess)
        {
            Core.Dispose();
            _logger.Dispose();
            Assert.Fail($"{Name}: {device}");
        }

        Device = device.Value;
    }

    public string Name { get; }

    public VulkanCallGate Gate { get; } = new();

    public VulkanDeviceCore Core { get; }

    public VulkanDevice Device { get; }

    public FrontEndHandles Handles { get; }

    public BackendDeviceRequest Request { get; }

    public GraphicsAdapterInfo Info { get; }

    /// <summary>Gets the seam that records every command the device records and forwards it; <see langword="null"/> unless asked for.</summary>
    public RecordingCommands? Commands { get; }

    public TrackingAllocator Allocator { get; }

    /// <summary>Gets what the device logged under its own category (not the validation layer's messages).</summary>
    public ValidationLog Log { get; }

    public VulkanDevice.Parts Parts(VulkanInstance instance) => new(instance, false, Core, Gate, Info, _logger.CreateCategory("Graphics.Vulkan"), Commands);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            Device.Dispose();
            Assert.Equal(0, Allocator.LiveAllocationCount);
        }
        finally
        {
            // Left alive only when a row failed after a timeout loss, before it released the abandoned device itself.
            if (!Core.IsDisposed)
            {
                LossInjectionTests.ReleaseAbandoned(this);
            }

            _logger.Dispose();
        }
    }

    public T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, $"{Name}: {result}");
        return result.Value;
    }
}
