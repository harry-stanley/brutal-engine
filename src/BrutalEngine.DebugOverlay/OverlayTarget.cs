using System;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay;

/// <summary>
/// The colour target <see cref="Overlay.Record"/> draws the overlay onto: usually the frame's swapchain image, after every
/// other renderer (docs/design/debug-overlay.md section 4, "Draw data").
/// </summary>
/// <param name="View">
/// The view the overlay's pass renders into, loading and storing its content. Its texture needs
/// <see cref="TextureUsage.ColorTarget"/> usage; the device checks it when the pass begins.
/// </param>
/// <param name="Width">The view's width in pixels: at least 1.</param>
/// <param name="Height">The view's height in pixels: at least 1.</param>
/// <param name="Format">
/// The view's format: a defined <see cref="TextureFormat"/> other than <see cref="TextureFormat.Undefined"/>. It selects
/// the overlay's pipeline, so it must be the view's own format, and whether the shader decodes ImGui's sRGB colours.
/// </param>
/// <remarks>
/// <para>
/// <see cref="Overlay.Record"/> checks the size and the format, and throws <see cref="ArgumentOutOfRangeException"/> for a
/// width or height below 1 or a format that isn't a defined member other than <see cref="TextureFormat.Undefined"/>. It
/// doesn't check that the size and the format are the view's own: a smaller size clamps the overlay's scissors to it,
/// and a format the view doesn't have makes the pass's <c>SetPipeline</c> throw. The size doesn't set the viewport,
/// which covers ImGui's display (the window's pixel size): a target smaller than the window cuts the panels at its edge
/// instead of scaling them down.
/// </para>
/// <para>A plain value: immutable and safe to use from any thread. No member allocates, except the generated <c>ToString</c>.</para>
/// </remarks>
public readonly record struct OverlayTarget(TextureViewHandle View, int Width, int Height, TextureFormat Format)
{
    /// <summary>Throws when the size or the format is out of range; the message names the member.</summary>
    /// <param name="paramName">The parameter the target was passed as.</param>
    /// <exception cref="ArgumentOutOfRangeException">The width or height is below 1, or the format is out of range.</exception>
    internal void ThrowIfInvalid(string paramName)
    {
        if (Width < 1)
        {
            throw new ArgumentOutOfRangeException(paramName, Width, "OverlayTarget.Width must be at least 1.");
        }

        if (Height < 1)
        {
            throw new ArgumentOutOfRangeException(paramName, Height, "OverlayTarget.Height must be at least 1.");
        }

        // A range check, not Enum.IsDefined, which allocates after a GC.
        if (Format is <= TextureFormat.Undefined or > TextureFormat.Depth32Float)
        {
            throw new ArgumentOutOfRangeException(paramName, Format, "OverlayTarget.Format must be a defined TextureFormat other than Undefined.");
        }
    }
}
