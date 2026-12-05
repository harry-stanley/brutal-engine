using System;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Runtime.Tests.Context;

/// <summary>
/// A window the context only passes through: every member throws. The fake platform has no windows yet, and the context
/// tests only check that the context hands back the instance it was given.
/// </summary>
internal sealed class StubWindow : IWindow
{
    public WindowId Id => throw new NotSupportedException();

    public WindowSize Size => throw new NotSupportedException();

    public WindowSize PixelSize => throw new NotSupportedException();

    public WindowSize ContentSize => throw new NotSupportedException();

    public float PixelDensity => throw new NotSupportedException();

    public float DisplayScale => throw new NotSupportedException();

    public WindowState State => throw new NotSupportedException();

    public WindowMode Mode => throw new NotSupportedException();

    public DisplayId Display => throw new NotSupportedException();

    public bool IsTextInputActive => throw new NotSupportedException();

    public bool IsRelativeMouseMode => throw new NotSupportedException();

    public IVulkanSurfaceSource? VulkanSurface => throw new NotSupportedException();

    public Result SetTitle(string title) => throw new NotSupportedException();

    public Result SetContentSize(WindowSize contentSize) => throw new NotSupportedException();

    public Result SetMode(WindowMode mode) => throw new NotSupportedException();

    public Result SetExclusiveFullscreen(DisplayMode mode) => throw new NotSupportedException();

    public Result StartTextInput() => throw new NotSupportedException();

    public Result StopTextInput() => throw new NotSupportedException();

    public Result SetRelativeMouseMode(bool enabled) => throw new NotSupportedException();

    public void Dispose()
    {
    }
}
