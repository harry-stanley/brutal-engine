using System;
using System.Text;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Adapters;

namespace BrutalEngine.Graphics.Vulkan;

// Window surfaces (docs/design/graphics-vulkan.md section 4): the surface device creation made for adapter selection,
// and the surfaces CreateSurface makes.
internal sealed partial class VulkanDevice
{
    private WindowSurfaceSource? _selectionSource;
    private ulong _selectionSurface;

    /// <summary>Asks whether a queue family can present to a surface, as <c>vkGetPhysicalDeviceSurfaceSupportKHR</c> does.</summary>
    /// <param name="surface">The surface, of the device's instance.</param>
    /// <param name="family">The Vulkan index of the queue family.</param>
    /// <param name="supported">Whether the family can present to the surface.</param>
    /// <returns>The command's result.</returns>
    internal delegate VkResult PresentQuery(VkSurfaceKHR surface, int family, out bool supported);

    /// <summary>Gets the id of the surface device creation made for adapter selection while it is held; 0 for none.</summary>
    internal ulong SelectionSurface => _selectionSurface;

    /// <summary>
    /// Gets or sets the present-support query <see cref="CreateSurface"/> makes, for tests that observe it or make a
    /// family refuse; <see langword="null"/> (the default) for the adapter's own.
    /// </summary>
    internal PresentQuery? Presents { get; set; }

    /// <summary>Creates the window's surface, or hands over the one device creation made for adapter selection.</summary>
    /// <param name="source">The window's surface source.</param>
    /// <returns>
    /// The surface's id. For the request's <see cref="BackendDeviceRequest.CompatibleSurface"/> (the same instance), the
    /// first call returns the surface made for adapter selection, with no source or driver call. Otherwise a new surface
    /// the device owns; or <see cref="ErrorKind.Unsupported"/> when the device's instance lacks one of the window's
    /// instance extensions ("the device's instance lacks VK_KHR_wayland_surface, which the window needs"), checked
    /// before the source is called; the source's failure unchanged; the present query's failure through the gate; or
    /// <see cref="ErrorKind.Unsupported"/> when the device's queue family can't present to the new surface ("the device's
    /// queue family 0 can't present to the window"). After either of the last two the new surface is destroyed. Once the
    /// device is lost, the gate's loss, with no source or driver call, the selection surface included.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The window is disposed (thrown by the source).</exception>
    /// <remarks>Main thread, where the source creates surfaces. Allocates (the extension names, the surface table).</remarks>
    public Result<ulong> CreateSurface(WindowSurfaceSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        if (ReferenceEquals(source, _selectionSource))
        {
            ulong selection = _selectionSurface;
            (_selectionSource, _selectionSurface) = (null, 0);
            return selection;
        }

        for (int i = 0; i < source.RequiredInstanceExtensionCount; i++)
        {
            string extension = Encoding.UTF8.GetString(source.GetRequiredInstanceExtension(i));
            if (!_instance.IsExtensionEnabled(extension))
            {
                return new EngineError(ErrorKind.Unsupported, $"the device's instance lacks {extension}, which the window needs");
            }
        }

        Result<nint> made = source.CreateVulkanSurface(_instance.Handle.VkHandle);
        if (!made.TryGetValue(out nint handle))
        {
            return made.Error;
        }

        VkSurfaceKHR surface = new(handle);
        bool supported = false;
        VkResult result = _gate.TryTakeFault(VulkanCall.GetSurfaceSupport, out VkResult injected) ? injected : (Presents ?? AdapterPresents)(surface, _core.QueueFamily, out supported);
        Result present = _gate.Check(result, VulkanCall.GetSurfaceSupport);
        if (present.IsSuccess && supported)
        {
            return AdoptSurface(surface, owned: true);
        }

        DestroyNativeSurface(surface);
        return present.IsFailure ? present.Error : new EngineError(ErrorKind.Unsupported, $"the device's queue family {_core.QueueFamily} can't present to the window");
    }

    /// <summary>
    /// Holds the surface <c>CreateDevice</c> made for the request's compatible surface, owned, for the first
    /// <see cref="CreateSurface"/> with that source; disposal destroys it if no one takes it.
    /// </summary>
    /// <param name="source">The request's compatible surface, which the surface was made from.</param>
    /// <param name="surface">The surface, of the device's instance.</param>
    /// <remarks>Allocates when the surface table grows.</remarks>
    internal void KeepSelectionSurface(WindowSurfaceSource source, VkSurfaceKHR surface)
    {
        _selectionSurface = AdoptSurface(surface, owned: true);
        _selectionSource = source;
    }

    private VkResult AdapterPresents(VkSurfaceKHR surface, int family, out bool supported) =>
        new CandidateReader.DeviceSource(_core.Device.PhysicalDevice, surface).GetSurfaceSupport(family, out supported);

    private unsafe void DestroyNativeSurface(VkSurfaceKHR surface)
    {
        // Sound: the surface was just created from this live instance, whose table was loaded with VK_KHR_surface (the
        // window's extensions are enabled, checked above); no allocator was used.
        _instance.Brutal.PInvoke.vkDestroySurfaceKHR.Invoke(_instance.Handle, surface, null);
    }
}
