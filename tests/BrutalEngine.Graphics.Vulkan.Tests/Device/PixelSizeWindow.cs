using System;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;

namespace BrutalEngine.Graphics.Vulkan.Tests;

/// <summary>
/// The window side of a <see cref="WindowSurfaceSource"/> for the device's swapchain rows: a pixel size and a state, the
/// only members <c>CreateSwapchain</c> reads. Its surface is the collection's raw surface, which the device adopts, so
/// the surface members are never called and throw.
/// </summary>
internal sealed class PixelSizeWindow(int width, int height) : IWindow, IVulkanSurfaceSource
{
    public WindowSize PixelSize => new(width, height);

    public WindowState State => WindowState.None;

    public IVulkanSurfaceSource VulkanSurface => this;

    public WindowId Id => throw Unused();

    public WindowSize Size => throw Unused();

    public WindowSize ContentSize => throw Unused();

    public float PixelDensity => throw Unused();

    public float DisplayScale => throw Unused();

    public WindowMode Mode => throw Unused();

    public DisplayId Display => throw Unused();

    public bool IsTextInputActive => throw Unused();

    public bool IsRelativeMouseMode => throw Unused();

    public int RequiredInstanceExtensionCount => throw Unused();

    /// <summary>The source the front end would hand the backend, made through Graphics' internal constructor.</summary>
    public static WindowSurfaceSource Source(int width = 64, int height = 64)
    {
        PixelSizeWindow window = new(width, height);
        return NewSource(window, window);
    }

    public ReadOnlySpan<byte> GetRequiredInstanceExtension(int index) => throw Unused();

    public Result<nint> CreateVulkanSurface(nint instance) => throw Unused();

    public Result SetTitle(string title) => throw Unused();

    public Result SetContentSize(WindowSize contentSize) => throw Unused();

    public Result SetMode(WindowMode mode) => throw Unused();

    public Result SetExclusiveFullscreen(DisplayMode mode) => throw Unused();

    public Result StartTextInput() => throw Unused();

    public Result StopTextInput() => throw Unused();

    public Result SetRelativeMouseMode(bool enabled) => throw Unused();

    public void Dispose()
    {
    }

    /// <summary><c>WindowSurfaceSource(IWindow window, IVulkanSurfaceSource source)</c>, internal to Graphics.</summary>
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    private static extern WindowSurfaceSource NewSource(IWindow window, IVulkanSurfaceSource source);

    private static NotSupportedException Unused() => new("The device tests' window has only a pixel size and a state.");
}
