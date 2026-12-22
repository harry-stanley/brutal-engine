using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D;

/// <summary>The 2D renderer of one graphics device (docs/design/rendering2d.md, section 1).</summary>
/// <remarks>
/// <para>
/// The renderer doesn't draw yet: it holds how each layer sorts and the working memory that sorting and batching a
/// frame's sprites needs.
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Create"/> owns the renderer and disposes it before the device, the logger and a
/// given allocator, none of which the renderer disposes.
/// </para>
/// <para>
/// Threading: the renderer belongs to the device's owner thread. Every member, <see cref="Dispose"/> included, checks
/// that thread first in every build and throws <see cref="WrongThreadException"/> naming the member; then every member
/// but <see cref="Dispose"/> throws <see cref="ObjectDisposedException"/> once the renderer is disposed; argument checks
/// come last.
/// </para>
/// <para>
/// Allocation: <see cref="Create"/> allocates the renderer and its unmanaged memory, 24 bytes per sprite of
/// <see cref="Renderer2DOptions.MaxInstancesPerFrame"/> and a fixed part. <see cref="Device"/>,
/// <see cref="GetLayerSort"/> and <see cref="SetLayerSort"/> allocate nothing, except the exception when one throws.
/// </para>
/// </remarks>
public sealed class Renderer2D : IDisposable
{
    // One sprite draw pushes 64 bytes of constants (docs/design/rendering2d.md, section 4).
    private const int PushConstantBytes = 64;

    private readonly ThreadAffinity _owner;
    private readonly GraphicsDevice _device;
    private readonly SpritePlanScratch _scratch;

    // One mode per layer, by the layer's value. Batched is 0, so a new array holds the default.
    private readonly LayerSortMode[] _layerSort = new LayerSortMode[RenderLayer.Count];
    private bool _disposed;

    // The caller checked the options and the device, on the device's thread.
    private Renderer2D(Renderer2DOptions options)
    {
        _owner = ThreadAffinity.CurrentThread();
        _device = options.Device;

        // Before the unmanaged memory: a disposed logger throws here. The scratch comes last, and frees itself when it
        // fails part-way, so a constructor that throws leaves nothing allocated.
        Log = options.Logger.CreateCategory("Rendering2D");
        _scratch = new SpritePlanScratch(options.Allocator ?? new HeapAllocator(), options.MaxInstancesPerFrame);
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

    /// <summary>The category the renderer's messages go to. Nothing logs to it yet.</summary>
    internal LogCategory Log { get; }

    /// <summary>Creates a renderer for a device, on the device's owner thread.</summary>
    /// <param name="options">The renderer's settings.</param>
    /// <returns>
    /// The renderer, owned by the caller; or an error, with nothing allocated from the options' allocator:
    /// <see cref="ErrorKind.Unavailable"/> while the device is lost (<see cref="GraphicsDevice.Recover"/> it first), or
    /// <see cref="ErrorKind.Unsupported"/> when its <see cref="GraphicsLimits.MaxPushConstantBytes"/> is below the 64
    /// bytes a sprite draw needs (the message names both numbers).
    /// </returns>
    /// <remarks>
    /// Load-time work: it allocates the renderer's memory (see the type's remarks). It checks the options, then the
    /// device, and only then allocates; it makes no GPU object yet.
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
        if (limit < PushConstantBytes)
        {
            return new EngineError(
                ErrorKind.Unsupported,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Renderer2D.Create: the device's MaxPushConstantBytes is {limit}, and a sprite draw needs {PushConstantBytes}."));
        }

        return new Renderer2D(options);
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

    /// <summary>Frees the renderer's memory. Later calls do nothing; every other member then throws.</summary>
    /// <remarks>Calls nothing on the device, which stays usable, and doesn't dispose the options' allocator.</remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the device's owner thread, even when the renderer is already disposed.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Renderer2D.Dispose");
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _scratch.Dispose();
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
