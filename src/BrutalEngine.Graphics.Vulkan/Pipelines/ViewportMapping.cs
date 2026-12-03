using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Maps viewports and scissor rectangles to Vulkan under the backend's coordinate convention
/// (docs/design/graphics-vulkan.md section 9, "Coordinate conventions"): clip space is y-up, so every viewport is flipped
/// with a negative height (<c>y = Y + Height</c>, <c>height = -Height</c>, core since Vulkan 1.1), while framebuffer
/// coordinates keep their top-left origin, so scissors are copied unchanged.
/// </summary>
/// <remarks>
/// Values are copied as given: the encoder decides which values it records, and the backend adds no checks of its own
/// (Vulkan requires, among others, a viewport with a positive width and a scissor with a non-negative offset). Pure and
/// thread-safe. No member allocates.
/// </remarks>
internal static class ViewportMapping
{
    /// <summary>Builds the flipped Vulkan viewport for a viewport.</summary>
    /// <param name="viewport">The viewport, in framebuffer coordinates with a top-left origin.</param>
    /// <returns>
    /// The viewport with <c>x = X</c>, <c>y = Y + Height</c>, <c>width = Width</c>, <c>height = -Height</c> and the depth
    /// range unchanged.
    /// </returns>
    public static VkViewport ToVk(in Viewport viewport) => new()
    {
        X = viewport.X,
        Y = viewport.Y + viewport.Height,
        Width = viewport.Width,
        Height = -viewport.Height,
        MinDepth = viewport.MinDepth,
        MaxDepth = viewport.MaxDepth,
    };

    /// <summary>Builds the Vulkan scissor rectangle for a scissor rectangle, unchanged.</summary>
    /// <param name="scissor">The scissor rectangle, in framebuffer coordinates with a top-left origin.</param>
    /// <returns>The rectangle with its offset at (<c>X</c>, <c>Y</c>) and its extent <c>Width</c> by <c>Height</c>.</returns>
    public static VkRect2D ToVk(in ScissorRect scissor) => new()
    {
        Offset = new VkOffset2D { X = scissor.X, Y = scissor.Y },
        Extent = new VkExtent2D { Width = scissor.Width, Height = scissor.Height },
    };
}
