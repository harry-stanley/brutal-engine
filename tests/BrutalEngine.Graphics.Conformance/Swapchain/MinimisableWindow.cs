using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Graphics.Conformance.Swapchain;

/// <summary>
/// A real window with a switch that makes it read as minimised: <see cref="State"/> adds
/// <see cref="WindowState.Minimized"/> while <see cref="Minimised"/> is set. <see cref="IWindow"/> has no call that
/// minimises a window, and SDL's offscreen driver can't be minimised by the user, so the swapchain rows minimise through
/// this. Every other member forwards to the real window, its surface source included, so the device presents to it.
/// </summary>
internal sealed class MinimisableWindow(IWindow inner) : IWindow
{
    /// <summary>Gets or sets whether the window reads as minimised.</summary>
    public bool Minimised { get; set; }

    public WindowId Id => inner.Id;

    public WindowSize Size => inner.Size;

    public WindowSize PixelSize => inner.PixelSize;

    public WindowSize ContentSize => inner.ContentSize;

    public float PixelDensity => inner.PixelDensity;

    public float DisplayScale => inner.DisplayScale;

    public WindowState State => Minimised ? inner.State | WindowState.Minimized : inner.State;

    public WindowMode Mode => inner.Mode;

    public DisplayId Display => inner.Display;

    public bool IsTextInputActive => inner.IsTextInputActive;

    public bool IsRelativeMouseMode => inner.IsRelativeMouseMode;

    public IVulkanSurfaceSource? VulkanSurface => inner.VulkanSurface;

    public Result SetTitle(string title) => inner.SetTitle(title);

    public Result SetContentSize(WindowSize contentSize) => inner.SetContentSize(contentSize);

    public Result SetMode(WindowMode mode) => inner.SetMode(mode);

    public Result SetExclusiveFullscreen(DisplayMode mode) => inner.SetExclusiveFullscreen(mode);

    public Result StartTextInput() => inner.StartTextInput();

    public Result StopTextInput() => inner.StopTextInput();

    public Result SetRelativeMouseMode(bool enabled) => inner.SetRelativeMouseMode(enabled);

    public void Dispose() => inner.Dispose();
}
