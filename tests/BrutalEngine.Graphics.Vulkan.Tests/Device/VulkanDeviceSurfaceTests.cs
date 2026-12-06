using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Adapters;
using BrutalEngine.Graphics.Vulkan.Tests.Adapters;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.DeviceCreation;

/// <summary>
/// <c>CreateSurface</c> (docs/design/graphics-vulkan.md section 4) on devices made through the public backend, with a
/// hidden SDL window as the compatible surface (<see cref="SdlTestWindow"/>: SDL's offscreen driver on Linux, a real
/// window on Windows), on every adapter that presents to it. A surface left alive at the device's disposal is a
/// validation error at its instance's destruction, which every row checks through the rig's log.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class VulkanDeviceSurfaceTests
{
    private const string NotPresentable = "VK_KHR_not_a_surface_extension";

    // A second window's surface: made, presented to through a swapchain, and destroyed; the selection surface stays held.
    [Fact]
    public void CreateSurface_FromSource_Succeeds()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            using SdlTestWindow other = new();
            WindowSurfaceSource source = BackendRig.Source(other);
            ulong selection = device.SelectionSurface;

            ulong surface = Created(device.CreateSurface(source));

            Assert.Equal(1, other.SurfacesCreated);
            Assert.NotEqual(0ul, surface);
            Assert.NotEqual(selection, surface);
            Assert.Equal(selection, device.SelectionSurface);
            BackendSwapchain swapchain = Created(device.CreateSwapchain(new BackendSwapchainRequest(surface, source, new SwapchainOptions(), 0)));
            Assert.True(device.WaitIdle().IsSuccess);
            device.DestroySwapchain(swapchain.Id);
            device.DestroySurface(surface);
        });
    }

    // The compatible surface's first CreateSurface takes the surface made for selection: no new surface and no present
    // query. The next one, after that surface is destroyed, makes a new one. Another window asking first doesn't take it.
    [Fact]
    public void CreateSurface_SelectionSurface_IsReused()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            int queries = 0;
            device.Presents = (VkSurfaceKHR surface, int family, out bool supported) =>
            {
                queries++;
                return new CandidateReader.DeviceSource(device.Core.Device.PhysicalDevice, surface).GetSurfaceSupport(family, out supported);
            };
            using SdlTestWindow other = new();
            ulong selection = device.SelectionSurface;
            int made = window.SurfacesCreated;
            ulong otherSurface = Created(device.CreateSurface(BackendRig.Source(other)));

            ulong first = Created(device.CreateSurface(compatible));

            Assert.NotEqual(selection, otherSurface);
            Assert.Equal((selection, made, 1), (first, window.SurfacesCreated, queries));
            Assert.Equal(0ul, device.SelectionSurface);
            BackendSwapchain swapchain = Created(device.CreateSwapchain(new BackendSwapchainRequest(first, compatible, new SwapchainOptions(), 0)));
            Assert.True(device.WaitIdle().IsSuccess);
            device.DestroySwapchain(swapchain.Id);
            device.DestroySurface(first);

            ulong second = Created(device.CreateSurface(compatible));

            Assert.NotEqual(first, second);
            Assert.Equal((made + 1, 2), (window.SurfacesCreated, queries));
            device.DestroySurface(second);
            device.DestroySurface(otherSurface);
        });
    }

    // A window extension the device's instance didn't enable, listed after one it did: refused before the source is asked.
    [Fact]
    public void CreateSurface_InstanceLacksAnExtension_IsUnsupported()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            ScriptedSurfaceSource source = new(window) { Extensions = ["VK_KHR_surface", NotPresentable] };

            Result<ulong> created = device.CreateSurface(BackendRig.Source(window, source));

            Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
            Assert.Equal($"the device's instance lacks {NotPresentable}, which the window needs", created.Error.Message);
            Assert.Equal(0, source.Calls);
        });
    }

    // A device made without a compatible surface has no surface extension at all.
    [Fact]
    public void CreateSurface_OffscreenDevice_IsUnsupported()
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        BackendDeviceRequest request = rig.Request();
        foreach (int index in rig.Suitable(request))
        {
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()));

            Result<ulong> created = device.CreateSurface(BackendRig.Source(window));

            Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
            Assert.StartsWith("the device's instance lacks VK_KHR_surface", created.Error.Message, StringComparison.Ordinal);
            Assert.Equal(0, window.SurfacesCreated);
        }

        rig.AssertNoWarnings();
    }

    // A family that can't present to the new surface: Unsupported, and the surface is destroyed (the layer reports one
    // left alive at the instance's destruction), so the window can have a surface again.
    [Fact]
    public void CreateSurface_QueueCannotPresent_IsUnsupportedAndDestroysTheSurface()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            using SdlTestWindow other = new();
            WindowSurfaceSource source = BackendRig.Source(other);
            int asked = -1;
            device.Presents = (VkSurfaceKHR surface, int family, out bool supported) =>
            {
                (asked, supported) = (family, false);
                return VkResult.Success;
            };

            Result<ulong> refused = device.CreateSurface(source);

            Assert.Equal(ErrorKind.Unsupported, refused.Error.Kind);
            Assert.Equal($"the device's queue family {device.Core.QueueFamily} can't present to the window", refused.Error.Message);
            Assert.Equal((device.Core.QueueFamily, 1), (asked, other.SurfacesCreated));
            device.Presents = null;
            device.DestroySurface(Created(device.CreateSurface(source)));
        });
    }

    // The present query's failure comes back through the gate, and the new surface is destroyed.
    [Theory]
    [InlineData(VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    public void CreateSurface_PresentQueryFails_ReturnsTheErrorAndDestroysTheSurface(VkResult fault, ErrorKind kind, bool lost)
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            using SdlTestWindow other = new();
            VulkanFaultInjector faults = new();
            faults.FailNth(VulkanCall.GetSurfaceSupport, 1, fault);
            device.Gate.Faults = faults;

            Result<ulong> created = device.CreateSurface(BackendRig.Source(other));

            device.Gate.Faults = null;
            Assert.Equal((kind, (int)fault), (created.Error.Kind, created.Error.NativeCode));
            Assert.Equal((1, lost), (other.SurfacesCreated, device.Gate.IsLost));
        });
    }

    [Fact]
    public void CreateSurface_SourceFails_ReturnsItsError()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            ScriptedSurfaceSource source = new(window) { Mode = ScriptedSurfaceSource.Creation.Fail };

            Result<ulong> created = device.CreateSurface(BackendRig.Source(window, source));

            Assert.Equal(ScriptedSurfaceSource.Error, created.Error);
            Assert.Equal(1, source.Calls);
        });
    }

    // Once lost, nothing is made or handed over, the compatible surface's included: the loss comes first. (A reported
    // loss; a timed-out device would be abandoned at disposal, and the check is the same gate flag for both kinds.)
    [Fact]
    public void CreateSurface_Lost_ReturnsTheLossWithoutCalls()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
        {
            ScriptedSurfaceSource other = new(window);
            ulong selection = device.SelectionSurface;
            device.Gate.MarkLost(timedOut: false);

            Result<ulong> handedOver = device.CreateSurface(compatible);
            Result<ulong> made = device.CreateSurface(BackendRig.Source(window, other));

            Assert.Equal(device.Gate.LostError, handedOver.Error);
            Assert.Equal(device.Gate.LostError, made.Error);
            Assert.Equal((selection, 0), (device.SelectionSurface, other.Calls));
        });
    }

    [Fact]
    public void CreateSurface_Null_Throws()
    {
        OnEveryPresentingAdapter((rig, device, compatible, window) =>
            Assert.Equal("source", Assert.Throws<ArgumentNullException>(() => device.CreateSurface(null!)).ParamName));
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    // A device with the window as its compatible surface on each adapter that presents to it, disposed after the body,
    // then the log checked for validation messages.
    private static void OnEveryPresentingAdapter(Action<BackendRig, VulkanDevice, WindowSurfaceSource, SdlTestWindow> body)
    {
        using BackendRig rig = new();
        using SdlTestWindow window = new();
        WindowSurfaceSource compatible = BackendRig.Source(window);
        BackendDeviceRequest request = rig.Request(compatible);
        int[] suitable = rig.Suitable(request);
        foreach (int index in suitable)
        {
            using VulkanDevice device = Created(rig.Backend.CreateDevice(request, index, new BackendObjectTable(), rig.Probes()));
            body(rig, device, compatible, window);
        }

        Assert.NotEmpty(suitable);
        rig.AssertNoWarnings();
    }
}
