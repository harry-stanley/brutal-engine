using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay.Tests.Input;

/// <summary>
/// A window that reports a fixed <see cref="PixelDensity"/> and forwards every other member to the fake window it wraps:
/// the fake always reports a density of 1, as SDL does on Windows and Linux, so this stands in for a high-density display.
/// </summary>
/// <remarks>Doesn't own the wrapped window: <see cref="Dispose"/> does nothing, the fake platform disposes it.</remarks>
internal sealed class DensityWindow(IWindow inner, float pixelDensity) : IWindow
{
    public WindowId Id => inner.Id;

    public WindowSize Size => inner.Size;

    public WindowSize PixelSize => inner.PixelSize;

    public WindowSize ContentSize => inner.ContentSize;

    /// <summary>The density given at construction; the wrapped window's is read too, for its thread and disposal checks.</summary>
    public float PixelDensity
    {
        get
        {
            _ = inner.PixelDensity;
            return pixelDensity;
        }
    }

    public float DisplayScale => inner.DisplayScale;

    public WindowState State => inner.State;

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

    public void Dispose()
    {
    }
}
