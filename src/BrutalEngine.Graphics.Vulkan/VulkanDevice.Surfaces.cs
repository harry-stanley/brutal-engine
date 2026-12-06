using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan;

// Window surfaces (docs/design/graphics-vulkan.md section 4): the surface device creation made for adapter selection.
internal sealed partial class VulkanDevice
{
    private ulong _selectionSurface;

    /// <summary>Gets the id of the surface device creation made for adapter selection while it is held; 0 for none.</summary>
    internal ulong SelectionSurface => _selectionSurface;

    /// <summary>
    /// Holds the surface <c>CreateDevice</c> made for the request's compatible surface, owned, so disposal destroys it
    /// if no one takes it.
    /// </summary>
    /// <param name="surface">The surface, of the device's instance.</param>
    /// <remarks>Allocates when the surface table grows.</remarks>
    internal void KeepSelectionSurface(VkSurfaceKHR surface)
    {
        _selectionSurface = AdoptSurface(surface, owned: true);
    }
}
