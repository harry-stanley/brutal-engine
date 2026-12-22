using BrutalEngine.Graphics;

namespace BrutalEngine.Rendering2D;

/// <summary>The image a host acquired from one swapchain for the frame being recorded.</summary>
/// <param name="Swapchain">The swapchain, as a view's <see cref="RenderTarget2D"/> names it.</param>
/// <param name="Image">The image the device gave for it this frame. Valid only in that frame.</param>
/// <remarks>
/// It pairs the two so that a host with several windows can pass one per window to the renderer's <c>Record</c> call, which
/// the package doesn't have yet. An immutable value that checks nothing, safe to use from any thread. No member allocates,
/// except the compiler-generated <c>ToString</c>.
/// </remarks>
public readonly record struct SwapchainFrame2D(SwapchainHandle Swapchain, SwapchainImage Image);
