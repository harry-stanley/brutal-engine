using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Internal.Rendering;

namespace BrutalEngine.Rendering2D;

/// <summary>The 2D renderer of one graphics device (docs/design/rendering2d.md, section 1).</summary>
/// <remarks>
/// <para>
/// The renderer doesn't draw yet: it holds how each layer sorts, the working memory that planning a frame's views
/// needs (their sprites sorted and batched), and the GPU objects every sprite draw shares (the sprite shader, its pipelines for
/// <see cref="TextureFormat.Rgba8UnormSrgb"/> and <see cref="TextureFormat.Bgra8UnormSrgb"/> targets, two samplers and a
/// white texture).
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Create"/> owns the renderer and disposes it before the device, the logger and a
/// given allocator, none of which the renderer disposes.
/// </para>
/// <para>
/// Device loss: the renderer is a resource owner of its device. <see cref="GraphicsDevice.Recover"/> makes its GPU objects
/// again, or returns the device's error for the first one it can't make. The layers' sort modes stay.
/// </para>
/// <para>
/// Threading: the renderer belongs to the device's owner thread. Every instance member, <see cref="Dispose"/> included,
/// checks that thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then every
/// one but <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the renderer is disposed; argument
/// checks come last.
/// </para>
/// <para>
/// Allocation: <see cref="Create"/> allocates the renderer, with managed room for
/// <see cref="Renderer2DOptions.MaxViews"/> views, its GPU objects and its unmanaged memory, 28 bytes per sprite of
/// <see cref="Renderer2DOptions.MaxInstancesPerFrame"/> and a fixed part. <see cref="Device"/>,
/// <see cref="WhiteTexture"/>, <see cref="GetLayerSort"/> and <see cref="SetLayerSort"/> allocate nothing, except the
/// exception when one throws.
/// </para>
/// </remarks>
public sealed class Renderer2D : IDisposable
{
    private readonly ThreadAffinity _owner;
    private readonly GraphicsDevice _device;
    private readonly SpriteGpuObjects _gpu;
    private readonly FramePlan _plan;

    // One mode per layer, by the layer's value. Batched is 0, so a new array holds the default.
    private readonly LayerSortMode[] _layerSort = new LayerSortMode[RenderLayer.Count];
    private bool _disposed;

    // The caller checked the options and the device, on the device's thread. The plan frees itself when it fails
    // part-way, so a constructor that throws leaves nothing allocated; the objects then stay the caller's.
    private Renderer2D(Renderer2DOptions options, LogCategory log, SpriteGpuObjects gpu)
    {
        _owner = ThreadAffinity.CurrentThread();
        _device = options.Device;
        Log = log;
        _gpu = gpu;
        _plan = new FramePlan(options.Allocator ?? new HeapAllocator(), options.MaxViews, options.MaxInstancesPerFrame);
    }

    /// <summary>The device the renderer was created with.</summary>
    /// <value><see cref="Renderer2DOptions.Device"/>; not owned.</value>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    public GraphicsDevice Device
    {
        get
        {
            ThrowIfUnusable("Renderer2D.Device");
            return _device;
        }
    }

    /// <summary>The default view of a texture of one opaque white texel, for sprites of one colour.</summary>
    /// <value>
    /// The renderer's current one; not owned. A recovery of the device makes another, so read it again after each one
    /// instead of keeping it. <see langword="default"/>, the null handle, while the device is lost, and after a recovery
    /// that couldn't make the renderer's GPU objects.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    public TextureViewHandle WhiteTexture
    {
        get
        {
            ThrowIfUnusable("Renderer2D.WhiteTexture");
            return _gpu.WhiteTexture;
        }
    }

    /// <summary>The category the renderer's messages go to. Nothing logs to it yet.</summary>
    internal LogCategory Log { get; }

    /// <summary>Creates a renderer for a device, on the device's owner thread.</summary>
    /// <param name="options">The renderer's settings.</param>
    /// <returns>
    /// The renderer, owned by the caller; or an error, with nothing allocated from the options' allocator and no GPU
    /// object left: <see cref="ErrorKind.Unavailable"/> while the device is lost (<see cref="GraphicsDevice.Recover"/> it
    /// first), <see cref="ErrorKind.Unsupported"/> when its <see cref="GraphicsLimits.MaxPushConstantBytes"/> is below the
    /// 64 bytes a sprite draw needs (the message names both numbers), or the device's own error for the first GPU object it
    /// can't make.
    /// </returns>
    /// <remarks>
    /// Load-time work: it checks the options, then the device, then makes the GPU objects, and last allocates the
    /// renderer's memory (see the type's remarks). An exception also leaves no GPU object behind.
    /// </remarks>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="options"/>, its <see cref="Renderer2DOptions.Device"/> or its
    /// <see cref="Renderer2DOptions.Logger"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Another option is outside its documented range; the message names the option.
    /// </exception>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the device's owner thread. The exception is the device's own, so it names a
    /// member of <see cref="GraphicsDevice"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The device or the logger is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// The logger has no <c>Rendering2D</c> category yet and no room for one more.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide the memory; what it had provided is freed first.
    /// </exception>
    public static Result<Renderer2D> Create(Renderer2DOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // The first member read of the device, so a wrong thread and a disposed device throw here.
        if (options.Device.IsLost)
        {
            return new EngineError(
                ErrorKind.Unavailable, "Renderer2D.Create: the device is lost. Recover it before creating a renderer.");
        }

        int limit = options.Device.Capabilities.Limits.MaxPushConstantBytes;
        if (limit < SpritePushData.Size)
        {
            return new EngineError(
                ErrorKind.Unsupported,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Renderer2D.Create: the device's MaxPushConstantBytes is {limit}, and a sprite draw needs {SpritePushData.Size}."));
        }

        // Before the GPU objects: a disposed logger throws here.
        LogCategory log = options.Logger.CreateCategory("Rendering2D");
        Result<SpriteGpuObjects> gpu = SpriteGpuObjects.Create(options.Device);
        if (gpu.TryGetError(out EngineError error))
        {
            return error;
        }

        try
        {
            return new Renderer2D(options, log, gpu.Value);
        }
        catch
        {
            gpu.Value.Dispose();
            throw;
        }
    }

    /// <summary>Returns how a layer orders the sprites that share an order value.</summary>
    /// <param name="layer">The layer.</param>
    /// <returns>The mode set last with <see cref="SetLayerSort"/>; <see cref="LayerSortMode.Batched"/> at first.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    public LayerSortMode GetLayerSort(RenderLayer layer)
    {
        ThrowIfUnusable("Renderer2D.GetLayerSort");
        return _layerSort[layer.Value];
    }

    /// <summary>Sets how a layer orders the sprites that share an order value. The other layers keep their modes.</summary>
    /// <param name="layer">The layer.</param>
    /// <param name="mode">The mode.</param>
    /// <remarks>
    /// Takes effect at the next <c>Prepare</c>, the call that will sort a frame's sprites; the package doesn't have it
    /// yet.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The renderer is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="mode"/> isn't a defined value; the layer keeps its mode.
    /// </exception>
    public void SetLayerSort(RenderLayer layer, LayerSortMode mode)
    {
        ThrowIfUnusable("Renderer2D.SetLayerSort");
        if (mode is < LayerSortMode.Batched or > LayerSortMode.YSort)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Not a defined LayerSortMode.");
        }

        _layerSort[layer.Value] = mode;
    }

    /// <summary>
    /// Frees the renderer's memory, destroys its GPU objects and unregisters it from the device. Later calls do nothing;
    /// every other member then throws.
    /// </summary>
    /// <remarks>
    /// The device stays usable, and a frame already submitted may still use the objects: the device keeps each one until
    /// that frame has completed. Works on a lost device. Doesn't dispose the options' allocator.
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the device's owner thread, even when the renderer is already disposed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The device was disposed first, while the renderer still had its GPU objects.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Renderer2D.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _plan.Dispose();
        _gpu.Dispose();
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
