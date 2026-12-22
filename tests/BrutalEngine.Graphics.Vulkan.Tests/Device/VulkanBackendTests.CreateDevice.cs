using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;

/// <summary>
/// <c>VulkanBackend.CreateDevice</c> (docs/design/graphics-vulkan.md section 3) on every adapter an enumeration with
/// the same request accepts, with validation on. Each device owns a validated instance of its own, so anything a failed
/// creation leaves alive at that instance's destruction is a validation error in the rig's log, which every row checks.
/// In a namespace of its own: the backend's host-only rows already have a class of this name.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class VulkanBackendTests
{
    // The call, whether the request has a compatible surface, and how many instances, device cores and compatible
    // surfaces the failed creation must have destroyed (0 where the failing step comes before the object exists).
    public static TheoryData<string, bool, int, int, int> Faults => new()
    {
        { nameof(VulkanCall.CreateInstance), false, 0, 0, 0 },
        { nameof(VulkanCall.CreateDebugUtilsMessenger), false, 1, 0, 0 },
        { nameof(VulkanCall.EnumerateDeviceExtensionProperties), false, 1, 0, 0 },
        { nameof(VulkanCall.GetSurfaceSupport), true, 1, 0, 1 },
        { nameof(VulkanCall.CreateDevice), false, 1, 0, 0 },
        { nameof(VulkanCall.CreateDevice), true, 1, 0, 1 },
        { nameof(VulkanCall.CreateVmaAllocator), false, 1, 1, 0 },
        { nameof(VulkanCall.CreatePipelineCache), false, 1, 1, 0 },
        { nameof(VulkanCall.CreateCommandPool), false, 1, 1, 0 },
        { nameof(VulkanCall.AllocateCommandBuffers), false, 1, 1, 0 },
        { nameof(VulkanCall.CreateFence), true, 1, 1, 1 },
    };

    // Required and optional features, over sampler anisotropy and BC compression, which both test drivers have; the
    // device must enable exactly the required flags plus the optional flags the adapter has.
    public static TheoryData<GraphicsFeatures, GraphicsFeatures> FeatureRequests => new()
    {
        { GraphicsFeatures.None, GraphicsFeatures.None },
        { GraphicsFeatures.None, GraphicsFeatures.TextureCompressionBC },
        { GraphicsFeatures.TextureCompressionBC, GraphicsFeatures.None },
        { GraphicsFeatures.SamplerAnisotropy, GraphicsFeatures.TextureCompressionBC },
    };

    [Fact]
    public void CreateDevice_RealAdapter_Succeeds()
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request();
        IReadOnlyList<GraphicsAdapterInfo> adapters = rig.Enumerate(request);
        int made = 0;
        foreach (GraphicsAdapterInfo adapter in adapters.Where(a => a.RejectionReasons.Count == 0))
        {
            int instances = rig.Instances.Destroyed;
            int devices = rig.Devices.Destroyed;
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, adapter.Index, new BackendObjectTable(), rig.Probes()));

            Assert.Equal((adapter.Index, adapter.Name, adapter.Type, adapter.Driver, adapter.ApiVersion), (device.Adapter.Index, device.Adapter.Name, device.Adapter.Type, device.Adapter.Driver, device.Adapter.ApiVersion));
            Assert.Empty(device.Adapter.RejectionReasons);
            Assert.Equal(0ul, device.SelectionSurface);

            // A working device: a mapped buffer, then a frame in each slot the request asked for.
            BackendBuffer buffer = Created(device.CreateBuffer(new BufferDescription { Size = 64, Usage = BufferUsage.Vertex }, BackendMemory.HostUpload));
            Assert.NotEqual(0, buffer.MappedPointer);
            for (int slot = 0; slot < request.FramesInFlight; slot++)
            {
                Assert.True(device.BeginFrame(slot).IsSuccess && device.Execute(GraphicsInternals.NewFramePlan(slot, slot, [], [])).IsSuccess && device.WaitForFrame(slot).IsSuccess, adapter.Name);
            }

            device.Destroy(BackendObjectKind.Buffer, buffer.Id);
            device.Dispose();

            // The device owns its instance: disposing it destroys the core, then the instance.
            Assert.Equal((devices + 1, instances + 1), (rig.Devices.Destroyed, rig.Instances.Destroyed));
            Assert.Equal(0, rig.Allocator.LiveAllocationCount);
            made++;
        }

        Assert.True(made > 0, "no adapter accepts the request: " + string.Join("; ", adapters));
        rig.AssertNoWarnings();
    }

    [Theory]
    [MemberData(nameof(FeatureRequests))]
    public void CreateDevice_Features_RequiredPlusTheOptionalOnesTheAdapterHas(GraphicsFeatures required, GraphicsFeatures optional)
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request() with { RequiredFeatures = required, OptionalFeatures = optional };

        // Which adapters have each flag, from the rules' own rejections rather than the negotiation under test.
        int[] withBC = rig.Suitable(rig.Request() with { RequiredFeatures = GraphicsFeatures.TextureCompressionBC });
        int[] withAnisotropy = rig.Suitable(rig.Request() with { RequiredFeatures = GraphicsFeatures.SamplerAnisotropy });
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()));
            GraphicsFeatures present = (withBC.Contains(index) ? GraphicsFeatures.TextureCompressionBC : GraphicsFeatures.None)
                | (withAnisotropy.Contains(index) ? GraphicsFeatures.SamplerAnisotropy : GraphicsFeatures.None);

            GraphicsFeatures probed = device.Capabilities.Features & (GraphicsFeatures.TextureCompressionBC | GraphicsFeatures.SamplerAnisotropy);
            Assert.Equal(required | (optional & present), probed);
        }

        Assert.NotEmpty(suitable);
        rig.AssertNoWarnings();
    }

    // The request's validation reaches the device: only a validated device has the negative canary.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CreateDevice_Validation_FollowsTheRequest(bool validation)
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request() with { Validation = validation };
        foreach (int index in rig.Suitable(request))
        {
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()));

            Exception? thrown = Record.Exception(device.InjectValidationError);

            Assert.Equal(validation, thrown is null);
            Assert.True(validation || thrown is InvalidOperationException, thrown?.ToString());
        }

        rig.AssertNoWarnings();
    }

    // With a compatible surface the device holds the one surface creation made, presents to it (the swapchain extension
    // and a presenting family were chosen), and destroys it at disposal, before its instance.
    [Fact]
    public void CreateDevice_CompatibleSurface_HoldsTheSelectionSurface()
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        WindowSurfaceSource source = BackendRig.Source(window);
        BackendDeviceRequest request = rig.Request(source);
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            int surfaces = window.SurfacesCreated;
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()));

            Assert.Equal(surfaces + 1, window.SurfacesCreated);
            Assert.NotEqual(0ul, device.SelectionSurface);
            BackendSwapchain swapchain = Created(device.CreateSwapchain(new BackendSwapchainRequest(device.SelectionSurface, source, new SwapchainOptions(), 0)));
            Assert.True(device.WaitIdle().IsSuccess);
            device.DestroySwapchain(swapchain.Id);
        }

        Assert.NotEmpty(suitable);
        Assert.Equal(0, rig.Surfaces.Destroyed);
        rig.AssertNoWarnings();
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(int.MinValue, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void CreateDevice_BadIndex_Fails(int index, bool pastTheCount)
    {
        using BackendRig rig = new();
        BackendDeviceRequest request = rig.Request();
        int count = rig.Enumerate(request).Count;
        int adapterIndex = pastTheCount ? count + index : index;

        Result<VulkanDevice> created = rig.Backend.CreateDevice(request, adapterIndex, new BackendObjectTable(), rig.Probes());
        using VulkanDevice? device = created.IsSuccess ? created.Value : null;

        Assert.True(created.IsFailure, $"adapter {adapterIndex} was created");
        Assert.Equal(ErrorKind.Unavailable, created.Error.Kind);
        Assert.Equal($"adapter {adapterIndex} doesn't exist: the instance has {count} adapters", created.Error.Message);
        Assert.Equal((1, 0), (rig.Instances.Destroyed, rig.Devices.Destroyed));
        rig.AssertNoWarnings();
    }

    // A real adapter made to lack a required feature through the candidate hook, so every host rejects it: Unsupported
    // naming the reason. With a compatible surface the hook also takes presentation from every family, which adds the
    // presentation reason, first, as the rules order them. The instance (and surface) made before are destroyed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CreateDevice_RejectedAdapter_FailsWithReasons(bool withSurface)
    {
        using BackendRig rig = new();
        using SdlTestWindow? window = withSurface ? new SdlTestWindow() : null;
        BackendDeviceRequest request = rig.Request(window is null ? null : BackendRig.Source(window)) with { RequiredFeatures = GraphicsFeatures.SamplerAnisotropy };
        string expected = withSurface
            ? "no queue family supports graphics and presents to the window; SamplerAnisotropy: samplerAnisotropy is missing"
            : "SamplerAnisotropy: samplerAnisotropy is missing";
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            int instances = rig.Instances.Destroyed;
            int surfaces = rig.Surfaces.Destroyed;
            VulkanBackend.DeviceProbes probes = rig.Probes() with { Candidate = c => (withSurface ? WithoutPresent(c) : c) with { SamplerAnisotropy = false } };

            Result<VulkanDevice> created = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), probes);
            using VulkanDevice? device = created.IsSuccess ? created.Value : null;

            Assert.True(created.IsFailure, $"adapter {index} was created");
            Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
            Assert.Equal($"adapter {index} ({rig.Enumerate(request)[index].Name}) can't serve the request: {expected}", created.Error.Message);
            Assert.Equal((instances + 1, surfaces + (withSurface ? 1 : 0)), (rig.Instances.Destroyed, rig.Surfaces.Destroyed));
        }

        Assert.NotEmpty(suitable);
        Assert.Equal(0, rig.Devices.Destroyed);
        rig.AssertNoWarnings();
    }

    // An adapter none of whose families presents to the compatible window (the candidate hook clears every family's
    // present support, as NVIDIA reports SDL's offscreen surface): Unsupported with the presentation reason alone, and
    // the instance and the surface destroyed. Runs on every presenting adapter, lavapipe included.
    [Fact]
    public void CreateDevice_NoFamilyPresents_FailsWithThePresentationReason()
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        BackendDeviceRequest request = rig.Request(BackendRig.Source(window));
        IReadOnlyList<GraphicsAdapterInfo> adapters = rig.Enumerate(request);
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            int instances = rig.Instances.Destroyed;
            int surfaces = rig.Surfaces.Destroyed;

            Result<VulkanDevice> created = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes() with { Candidate = WithoutPresent });
            using VulkanDevice? device = created.IsSuccess ? created.Value : null;

            Assert.True(created.IsFailure, $"adapter {index} was created");
            Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
            Assert.Equal($"adapter {index} ({adapters[index].Name}) can't serve the request: no queue family supports graphics and presents to the window", created.Error.Message);
            Assert.Equal((instances + 1, surfaces + 1), (rig.Instances.Destroyed, rig.Surfaces.Destroyed));
        }

        Assert.NotEmpty(suitable);
        Assert.Equal(0, rig.Devices.Destroyed);
        rig.AssertNoWarnings();
    }

    // A fault at each step: the step's error comes back, and everything made before it is destroyed (the instance, the
    // compatible surface, the device core), which the counters and the layer (anything left at vkDestroyInstance) check.
    [Theory]
    [MemberData(nameof(Faults))]
    public void CreateDevice_InjectedFailureAtEachStep_CleansUp(string callName, bool withSurface, int instances, int devices, int surfaces)
    {
        VulkanCall call = Enum.Parse<VulkanCall>(callName);
        using BackendRig rig = new();
        using SdlTestWindow? window = withSurface ? new SdlTestWindow() : null;
        BackendDeviceRequest request = rig.Request(window is null ? null : BackendRig.Source(window));
        int index = rig.Suitable(request).First();
        VulkanFaultInjector faults = new();
        faults.FailNth(call, 1, VkResult.ErrorOutOfHostMemory);

        Result<VulkanDevice> created = rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes(faults));
        using VulkanDevice? device = created.IsSuccess ? created.Value : null;

        Assert.False(VulkanDeviceTests.StillArmed(faults, call), $"{call} wasn't reached");
        Assert.True(created.IsFailure, $"created despite a fault at {call}");
        Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfHostMemory), (created.Error.Kind, created.Error.NativeCode));
        Assert.Equal((instances, devices, surfaces), (rig.Instances.Destroyed, rig.Devices.Destroyed, rig.Surfaces.Destroyed));
        Assert.Equal(0, rig.Allocator.LiveAllocationCount);
        rig.AssertNoWarnings();
    }

    // The source's own failure comes back unchanged, and the instance made before it is destroyed.
    [Fact]
    public void CreateDevice_SurfaceSourceFails_ReturnsItsErrorAndCleansUp()
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        ScriptedSurfaceSource source = new(window) { Mode = ScriptedSurfaceSource.Creation.Fail };

        Result<VulkanDevice> created = rig.Backend.CreateDevice(rig.Request(BackendRig.Source(window, source)), 0, new BackendObjectTable(), rig.Probes());
        using VulkanDevice? device = created.IsSuccess ? created.Value : null;

        Assert.Equal(1, source.Calls);
        Assert.True(created.IsFailure);
        Assert.Equal(ScriptedSurfaceSource.Error, created.Error);
        Assert.Equal((1, 0), (rig.Instances.Destroyed, rig.Surfaces.Destroyed));
        rig.AssertNoWarnings();
    }

    // A window disposed under the creation throws from the source: the instance made before it is destroyed first.
    [Fact]
    public void CreateDevice_SurfaceSourceThrows_CleansUpAndRethrows()
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        ScriptedSurfaceSource source = new(window) { Mode = ScriptedSurfaceSource.Creation.Throw };

        Assert.Throws<ObjectDisposedException>(() => rig.Backend.CreateDevice(rig.Request(BackendRig.Source(window, source)), 0, new BackendObjectTable(), rig.Probes()));

        Assert.Equal(1, source.Calls);
        Assert.Equal(1, rig.Instances.Destroyed);
        rig.AssertNoWarnings();
    }

    // The public entry point, through the interface the front end holds: the device, a failure unchanged, and misuse.
    [Fact]
    public void CreateDevice_ThroughTheInterface_ReturnsTheDeviceOrTheFailure()
    {
        using BackendRig rig = new();
        ThroughTheInterface(rig, rig.Backend);
        rig.AssertNoWarnings();
    }

    [Fact]
    public void CreateDevice_NullArguments_Throw()
    {
        using BackendRig rig = new();

        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() => rig.Backend.CreateDevice(null!, 0, new BackendObjectTable(), rig.Probes())).ParamName);
        Assert.Equal("objects", Assert.Throws<ArgumentNullException>(() => rig.Backend.CreateDevice(rig.Request(), 0, null!, rig.Probes())).ParamName);
        Assert.Equal("probes", Assert.Throws<ArgumentNullException>(() => rig.Backend.CreateDevice(rig.Request(), 0, new BackendObjectTable(), null!)).ParamName);
        Assert.Equal(0, rig.Instances.Destroyed);
    }

    // Generic over the backend, so every call goes through IGraphicsBackend's members.
    private static void ThroughTheInterface<TBackend>(BackendRig rig, TBackend backend)
        where TBackend : IGraphicsBackend
    {
        BackendDeviceRequest request = rig.Request();
        int count = rig.Enumerate(request).Count;
        int index = rig.Suitable(request).First();
        using (IBackendDevice device = Created(backend.CreateDevice(request, index, new BackendObjectTable())))
        {
            Assert.IsType<VulkanDevice>(device);
            Assert.Equal(index, device.Adapter.Index);
        }

        Result<IBackendDevice> missing = backend.CreateDevice(request, count, new BackendObjectTable());

        Assert.Equal((ErrorKind.Unavailable, $"adapter {count} doesn't exist: the instance has {count} adapters"), (missing.Error.Kind, missing.Error.Message));
        Assert.Equal("request", Assert.Throws<ArgumentNullException>(() => backend.CreateDevice(null!, index, new BackendObjectTable())).ParamName);
        Assert.Equal("objects", Assert.Throws<ArgumentNullException>(() => backend.CreateDevice(request, index, null!)).ParamName);
    }

    private static AdapterCandidate WithoutPresent(AdapterCandidate candidate) =>
        candidate with { QueueFamilies = Array.ConvertAll(candidate.QueueFamilies.ToArray(), f => f with { Present = false }) };

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
