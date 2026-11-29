using Brutal.VulkanApi;

namespace BrutalEngine.Graphics.Vulkan.Frames;

/// <summary>
/// One frame in flight's objects (docs/design/graphics-vulkan.md section 5): a fence created signalled, a
/// <c>TRANSIENT</c> command pool with one primary command buffer, and the <c>submitted</c> flag.
/// </summary>
/// <remarks>
/// Owned by <see cref="FrameSlots"/>, which stores each handle as soon as it exists, so a failed creation destroys exactly
/// what was created; a handle is null until created and after destruction. Not thread-safe; allocates nothing.
/// </remarks>
internal sealed class FrameSlot
{
    /// <summary>Gets or sets the fence that the slot's submits signal; created signalled.</summary>
    public VkFence Fence { get; set; }

    /// <summary>Gets or sets the slot's command pool, reset as a whole when the slot opens a frame.</summary>
    public VkCommandPool Pool { get; set; }

    /// <summary>Gets or sets the slot's primary command buffer, allocated from <see cref="Pool"/>.</summary>
    public CommandBuffer Commands { get; set; }

    /// <summary>
    /// Gets or sets whether a submit carries the fence since its last reset, so it has signalled or will: cleared just
    /// before the fence is reset for a submit and set only when that submit succeeds, so after a failed submit a wait
    /// returns at once instead of waiting for a signal that never comes.
    /// </summary>
    public bool Submitted { get; set; }
}
