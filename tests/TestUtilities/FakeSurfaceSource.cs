using System;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.TestUtilities;

/// <summary>
/// The <see cref="IVulkanSurfaceSource"/> of a <see cref="FakePlatformWindow"/> created with <see cref="WindowSurface.Vulkan"/>:
/// only a fake graphics backend accepts it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only fakes.</b> It requires one instance extension, <see cref="ExtensionName"/>, which no Vulkan driver offers, so a
/// real backend fails to create its instance before it could pass a surface value to Vulkan.
/// <see cref="CreateVulkanSurface"/> creates nothing: it returns a value distinct from every other one this source or
/// another window of the same platform returned.
/// </para>
/// <para>
/// <b>Threads and lifetime</b> follow <see cref="IVulkanSurfaceSource"/>: the extension members work on any thread,
/// <see cref="CreateVulkanSurface"/> on the platform's main thread only (checked first), and every member throws
/// <see cref="ObjectDisposedException"/> once its window is disposed.
/// </para>
/// </remarks>
public sealed class FakeSurfaceSource : IVulkanSurfaceSource
{
    private readonly FakePlatformWindow _window;
    private readonly ThreadAffinity _owner;
    private readonly long _windowBits;
    private uint _created;

    internal FakeSurfaceSource(FakePlatformWindow window, ThreadAffinity owner, WindowId id)
    {
        _window = window;
        _owner = owner;
        _windowBits = (long)id.Value << 32;
    }

    /// <summary>The one instance extension the source requires, <c>VK_BRUTALENGINE_fake_surface</c>, as UTF-8.</summary>
    public static ReadOnlySpan<byte> ExtensionName => "VK_BRUTALENGINE_fake_surface"u8;

    /// <summary>Gets the number of required instance extensions: always 1. Any thread.</summary>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    public int RequiredInstanceExtensionCount
    {
        get
        {
            ThrowIfDisposed();
            return 1;
        }
    }

    /// <summary>Gets a required instance extension. Any thread.</summary>
    /// <param name="index">The extension's index: only 0.</param>
    /// <returns><see cref="ExtensionName"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> isn't 0.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    public ReadOnlySpan<byte> GetRequiredInstanceExtension(int index)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNotEqual(index, 0);
        return ExtensionName;
    }

    /// <summary>Returns a fake surface value without creating anything.</summary>
    /// <param name="instance">The instance, any non-zero value; not used.</param>
    /// <returns>
    /// A non-zero value: the window's id in the high 32 bits and the call's number on this source, from 1, in the low
    /// ones. Never fails.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="instance"/> is zero.</exception>
    /// <exception cref="ObjectDisposedException">The window has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the platform's main thread.</exception>
    public Result<nint> CreateVulkanSurface(nint instance)
    {
        _owner.ThrowIfNotCurrentThread(nameof(CreateVulkanSurface));
        ThrowIfDisposed();
        if (instance == 0)
        {
            throw new ArgumentException("The instance must not be zero.", nameof(instance));
        }

        _created++;
        return (nint)(_windowBits | _created);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_window.IsDisposed, this);
}
