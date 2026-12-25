using System;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;
using BrutalEngine.Rendering2D.Internal.Rendering;
using BrutalEngine.Rendering2D.Materials;

namespace BrutalEngine.Rendering2D;

/// <summary>The 2D renderer of one graphics device (docs/design/rendering2d.md, section 1).</summary>
/// <remarks>
/// <para>
/// Each frame takes two calls: <see cref="Prepare"/> with the frame's views, which sorts and batches their sprites without
/// the GPU, then <see cref="Record"/> while the device's frame is open, which draws them. Sprites that seldom change can be
/// kept on the GPU between frames, in batches from <see cref="CreateRetainedBatch"/>. The renderer holds the working
/// memory for the first and, for the second, the GPU objects that every sprite draw shares: the sprite shader, its
/// pipelines for <see cref="TextureFormat.Rgba8UnormSrgb"/> and <see cref="TextureFormat.Bgra8UnormSrgb"/> targets, two
/// samplers and a white texture. Sprites blend in linear light with premultiplied alpha.
/// </para>
/// <para>
/// Not drawn yet, and refused by <see cref="Prepare"/>: views in <see cref="CameraScaling.PixelPerfect"/>.
/// </para>
/// <para>
/// Ownership: the caller of <see cref="Create"/> owns the renderer and disposes it before the device, the logger and a
/// given allocator, none of which the renderer disposes. The caller also disposes the renderer's retained batches and its
/// <see cref="MaterialSet2D"/>, if it has one, before the renderer, which otherwise does it.
/// </para>
/// <para>
/// Device loss: the renderer is a resource owner of its device. <see cref="GraphicsDevice.Recover"/> makes its GPU objects
/// again, then the buffers of its retained batches, or returns the device's error for the first one it can't make. The
/// layers' sort modes and the batches' instances stay. A handler of
/// <see cref="GraphicsDevice.DeviceLost"/> can run inside <see cref="Record"/> and may call every member there: the renderer
/// has no plan then, and one that the handler prepares is kept for the next <see cref="Record"/>.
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
/// exception when one throws, and neither do <see cref="Prepare"/> and <see cref="Record"/> in steady frames.
/// <see cref="CreateRetainedBatch"/> allocates a batch with its memory and its GPU buffer.
/// <see cref="Record"/> allocates managed memory for the first frame in each of the device's frame slots, for a frame that
/// draws more textures than any before it, and for instances past the device's upload ring, of
/// <see cref="GraphicsDeviceOptions.UploadRingBytesPerFrame"/>: a drawn sprite takes 48 bytes of it, and so does an
/// instance of a retained batch in a frame that uploads it.
/// </para>
/// </remarks>
public sealed class Renderer2D : IDisposable
{
    private readonly ThreadAffinity _owner;
    private readonly GraphicsDevice _device;
    private readonly SpriteGpuObjects _gpu;
    private readonly FramePlan _plan;
    private readonly ViewRecorder _recorder;
    private readonly RetainedBatchList _batches;

    // The size each view was planned for, by the view's index.
    private readonly TargetSize[] _sizes;

    // One mode per layer, by the layer's value. Batched is 0, so a new array holds the default.
    private readonly LayerSortMode[] _layerSort = new LayerSortMode[RenderLayer.Count];
    private bool _disposed;

    // Whether _plan holds what the last Prepare planned; also for no view at all.
    private bool _prepared;

    // The caller checked the options and the device, on the device's thread. The plan frees itself when it fails
    // part-way, so a constructor that throws leaves nothing allocated; the objects then stay the caller's.
    private Renderer2D(Renderer2DOptions options, LogCategory log, SpriteGpuObjects gpu)
    {
        _owner = ThreadAffinity.CurrentThread();
        _device = options.Device;
        Log = log;
        _gpu = gpu;
        _recorder = new ViewRecorder(options.Device, gpu, options.SpriteFilter);
        _sizes = new TargetSize[options.MaxViews];
        INativeAllocator allocator = options.Allocator ?? new HeapAllocator();
        _batches = new RetainedBatchList(options.Device, allocator);
        _plan = new FramePlan(allocator, options.MaxViews, options.MaxInstancesPerFrame);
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

    /// <summary>
    /// The category the renderer's messages go to, and those of a <see cref="MaterialSet2D"/> that was given no logger.
    /// </summary>
    internal LogCategory Log { get; }

    /// <summary>The renderer's material set, or <see langword="null"/>. The set writes it, as it is created and disposed.</summary>
    internal MaterialSet2D? Materials { get; set; }

    /// <summary>The number of retained batches the renderer has made that aren't disposed.</summary>
    internal int RetainedBatches => _batches.Count;

    /// <summary>The views the last <see cref="Record"/> had an image for, those with an empty area or an error included.</summary>
    internal int RecordedViews { get; private set; }

    /// <summary>The views the last <see cref="Record"/> skipped because their swapchain had no image.</summary>
    internal int SkippedViews { get; private set; }

    /// <summary>The views the last <see cref="Record"/> planned again because their image had another size.</summary>
    internal int ReplannedViews { get; private set; }

    /// <summary>The bytes of retained batches that the last <see cref="Record"/> uploaded.</summary>
    internal long RetainedUploadBytes => _recorder.UploadedBytes;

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
    /// Takes effect at the next <see cref="Prepare"/>, which sorts the frame's sprites.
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
    /// Creates an empty retained batch: many sprites that seldom change, drawn as one entry of a
    /// <see cref="FramePacket2D"/>.
    /// </summary>
    /// <param name="options">The batch's settings.</param>
    /// <returns>
    /// The batch, owned by the caller; or an error, with nothing left behind: <see cref="ErrorKind.Unavailable"/> while the
    /// device is lost (<see cref="GraphicsDevice.Recover"/> it first), or the device's own error for the batch's buffer,
    /// for example <see cref="ErrorKind.OutOfMemory"/>.
    /// </returns>
    /// <remarks>
    /// Load-time work, which allocates managed memory. It checks the options, then the device, takes the batch's memory
    /// from the renderer's allocator, and last makes its GPU buffer: each has 48 bytes for every instance of
    /// <see cref="RetainedBatch2DOptions.Capacity"/>. An exception leaves nothing behind either.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The renderer or its device is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="RetainedBatch2DOptions.Capacity"/> is outside its range; the message names it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The allocator can't provide the memory, or the device's tables couldn't grow.
    /// </exception>
    /// <exception cref="InvalidOperationException">The device has no handle left for another buffer.</exception>
    public Result<RetainedBatch2D> CreateRetainedBatch(RetainedBatch2DOptions options)
    {
        ThrowIfUnusable("Renderer2D.CreateRetainedBatch");
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        return _device.IsLost
            ? new EngineError(ErrorKind.Unavailable, "Renderer2D.CreateRetainedBatch: the device is lost. Recover it before creating a batch.")
            : _batches.Create(options);
    }

    /// <summary>
    /// Plans a frame's views for the next <see cref="Record"/>: which of their sprites are visible, in which order and in
    /// which draws. Replaces the plan of an earlier call that wasn't recorded.
    /// </summary>
    /// <param name="views">
    /// The views, at most <see cref="Renderer2DOptions.MaxViews"/>; none is allowed. They are drawn by
    /// <see cref="RenderView2D.Order"/>, equal ones in the order they are given in, and several can share a target or a
    /// packet. They are copied, but their packets are read again by <see cref="Record"/> and must not change until then.
    /// The retained batches in them may be edited, but not disposed.
    /// </param>
    /// <remarks>
    /// <para>
    /// Works on the CPU only, so no frame needs to be open. A view takes the size its swapchain has now. After an exception
    /// there is no plan. The targets and scaling modes of all views are checked first, then everything else; both in the
    /// order the views are given in, but for a batch of another renderer, which is looked for last. A message about one
    /// view starts with its place there, as "views[2]: ", but for a stale swapchain, a disposed packet and a packet of
    /// another thread. Those about the two limits are about all views.
    /// </para>
    /// <para>The renderer keeps the packets alive until <see cref="Record"/> or the next call.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the device's owner thread, or a packet belongs to another thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The renderer or a view's packet is disposed. Or the batch of a retained draw, drawn or not, has been since it was
    /// added; the message names the packet and the draw.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A target's swapchain isn't sRGB: it must be created with <see cref="SwapchainFormat.Srgb"/>, because sprites are
    /// blended in linear light. Or there are more views than <see cref="Renderer2DOptions.MaxViews"/>, or they draw more
    /// sprites together than <see cref="Renderer2DOptions.MaxInstancesPerFrame"/>; the message names the option.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// A view's camera is in <see cref="CameraScaling.PixelPerfect"/>, which the renderer can't draw yet.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A view has no packet or no target, or <see cref="Camera2D.ComputeView"/> refuses its camera or viewport; its
    /// exception is then the inner one. Or the batch of a retained draw, drawn or not, wasn't created by this renderer;
    /// the message names the packet and the draw.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// A target's swapchain isn't live on the device, or an entry of a packet, drawn or not, has a material that isn't.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The allocator can't provide the memory to plan the views.</exception>
    public void Prepare(ReadOnlySpan<RenderView2D> views)
    {
        ThrowIfUnusable("Renderer2D.Prepare");
        _prepared = false;
        _plan.Clear();

        // The plan refuses more views than there are sizes.
        Span<TargetSize> sizes = _sizes.AsSpan(0, Math.Min(views.Length, _sizes.Length));
        for (int i = 0; i < sizes.Length; i++)
        {
            sizes[i] = SizeOfTarget(views[i], i);
        }

        PrepareSized(views, sizes);
    }

    /// <summary>
    /// The rest of <see cref="Prepare"/>, once the targets are known. Tests on a device without a window call it with the sizes
    /// of textures that they then give to <see cref="Record"/> as images.
    /// </summary>
    /// <param name="views">The views, whose targets aren't looked up.</param>
    /// <param name="sizes">The size of each view's target, by the view's index.</param>
    internal void PrepareSized(ReadOnlySpan<RenderView2D> views, ReadOnlySpan<TargetSize> sizes)
    {
        _plan.Plan(views, sizes, _layerSort);
        ThrowIfForeign(views);
        sizes.CopyTo(_sizes);
        _prepared = true;
    }

    /// <summary>
    /// Draws the views of the last <see cref="Prepare"/> into the frame's images, each in a render pass of its own, in their
    /// order.
    /// </summary>
    /// <param name="commands">
    /// The device's open frame. No pass may be open, and none is open afterwards, but for the one case in the remarks.
    /// </param>
    /// <param name="swapchainImages">
    /// The images the host acquired in this frame, at most one per swapchain. A view whose swapchain has none here, because its
    /// window is minimised for example, is skipped.
    /// </param>
    /// <returns>
    /// Success, also with views skipped. <see cref="ErrorKind.Unavailable"/> when the device is lost: the frame still
    /// has to be submitted, and draws nothing. Otherwise the device's first error for a bind group, the upload of a
    /// retained batch or the memory that a view's sprites needed, for example <see cref="ErrorKind.OutOfMemory"/>: that
    /// view is cleared, but has neither sprites nor batches this frame, and the others are drawn. The next frame tries
    /// the upload again. A clear of a part of a target can fail like that too, and the view then has no pass.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Ends the plan, whatever happens: the next call needs a new <see cref="Prepare"/>, and the renderer lets go of the
    /// packets.
    /// </para>
    /// <para>
    /// After an exception the frame holds what was recorded until then: the views before, and also the clear and the earlier
    /// draws of the view that failed, if its pass had begun. That pass is ended, so the host can still submit the frame. The
    /// one case where it can't is an <see cref="OutOfMemoryException"/> because the frame's commands couldn't grow: the end
    /// of the pass is a command too, so the pass can stay open. <see cref="GraphicsDevice.SubmitFrame"/> and
    /// <see cref="GraphicsDevice.BeginFrame"/> then throw from there on, and the device can only be disposed.
    /// </para>
    /// <para>
    /// A <see cref="RenderView2D.Clear"/> covers the view's whole area, letterbox bars included, and nothing outside it. A
    /// view without one keeps what its target holds. On a swapchain image that nothing has drawn into in this frame, that is
    /// undefined, and so are the pixels that no view covers.
    /// </para>
    /// <para>
    /// A view whose image doesn't have the size its swapchain had at <see cref="Prepare"/>, because the window was resized, is
    /// planned again for the image's size before it is drawn; the other views keep their plans.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The renderer is disposed; or a view's packet, or the batch of a retained draw in one, drawn or not, since
    /// <see cref="Prepare"/>. Nothing was recorded. The views are checked in drawing order, in each the packet first, then
    /// draw by draw whether the batch is disposed and whether it has a buffer.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// There is no plan: <see cref="Prepare"/> wasn't called since the last <see cref="Record"/>, or it threw. Or a view's
    /// packet was changed since; the message names it, and nothing was recorded. Or a view that is planned again for its
    /// image draws more sprites, together with the others, than <see cref="Renderer2DOptions.MaxInstancesPerFrame"/>. Or
    /// <paramref name="commands"/> is of no open frame, or has an open pass, or the texture of a sprite or batch is the
    /// target itself.
    /// </exception>
    /// <exception cref="StaleHandleException">
    /// The texture of a drawn sprite or batch isn't live on the device, or a view's label isn't. Or an image isn't live
    /// any more: its swapchain was recreated or destroyed since, or the device recovered. An older image that is still
    /// live isn't noticed. Or <paramref name="commands"/> is another device's open frame, in which a pass may have been
    /// recorded by then. That isn't always noticed: a view that clears its whole target and has no sprite is recorded
    /// there without an error.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A drawn sprite or batch has no texture (<see cref="WhiteTexture"/> is one for sprites of one colour), or one that
    /// can't be sampled. Or an image has no size, as <c>default(SwapchainImage)</c>, or a format that isn't one of the two
    /// sRGB ones. Or the batch of a retained draw, drawn or not, has no buffer, because the last recovery of the device
    /// couldn't make it: the message names the packet and the draw, and nothing was recorded. A later recovery that
    /// succeeds makes it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The device's tables, the frame's commands or, for a view that is planned again, the plan couldn't grow.
    /// </exception>
    public Result Record(CommandList commands, ReadOnlySpan<SwapchainFrame2D> swapchainImages)
    {
        ThrowIfUnusable("Renderer2D.Record");
        if (!_prepared)
        {
            throw new InvalidOperationException(
                "Renderer2D.Record: there is no plan to record. Call Prepare before each Record; one that threw doesn't count.");
        }

        // A DeviceLost handler that runs inside a call to the device below finds a renderer without a plan.
        _prepared = false;
        (RecordedViews, SkippedViews, ReplannedViews) = (0, 0, 0);
        _recorder.UploadedBytes = 0;
        try
        {
            ThrowIfPacketsChanged();
            EngineError? failure = null;
            for (int place = 0; place < _plan.Count && !_device.IsLost; place++)
            {
                if (RecordView(commands, place, swapchainImages).TryGetError(out EngineError error))
                {
                    failure ??= error;
                }
            }

            // Lost before, or in a later view than the first that failed.
            if (_device.IsLost && failure?.Kind != ErrorKind.Unavailable)
            {
                failure = new EngineError(ErrorKind.Unavailable, "Renderer2D.Record: the device is lost.");
            }

            return failure is { } first ? first : Result.Success;
        }
        finally
        {
            // Unless it is one that such a handler has prepared.
            if (!_prepared)
            {
                _plan.Clear();
            }

            _recorder.Clear();
        }
    }

    /// <summary>
    /// Frees the renderer's memory, destroys its GPU objects and unregisters it from the device. Later calls do nothing;
    /// every other member then throws.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The retained batches that aren't disposed yet are disposed first, then a
    /// <see cref="MaterialSet2D"/> that the renderer still has. Once the renderer is disposed too, one warning about the
    /// set goes to the set's log category. The logger lets an <see cref="OutOfMemoryException"/> of a sink through; it
    /// then comes out of this call, with all of them disposed.
    /// </para>
    /// <para>
    /// The device stays usable, and a frame already submitted may still use the objects: the device keeps each one until
    /// that frame has completed. Works on a lost device. Doesn't dispose the options' allocator.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">
    /// Called from a thread other than the device's owner thread, even when the renderer is already disposed.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The device was disposed first, while the renderer still had its GPU objects. The renderer, its batches and its
    /// material set are disposed all the same, without the warning.
    /// </exception>
    /// <exception cref="OutOfMemoryException">
    /// The device had no memory to queue the destruction of a GPU object. The renderer, its batches and its material set are
    /// disposed all the same, but objects can stay until the device is disposed, which reports them as leaks.
    /// </exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Renderer2D.Dispose");
        if (_disposed)
        {
            return;
        }

        MaterialSet2D? materials = Materials;
        try
        {
            _batches.Dispose();
        }
        finally
        {
            // Unlinks itself.
            materials?.Dispose();
            _disposed = true;
            _plan.Dispose();
            _gpu.Dispose();
        }

        // Last, because it can throw.
        materials?.Log.Warning($"The material set was disposed with its renderer. Dispose the set first.");
    }

    // The size of a view's target, or an exception for a view that can't be drawn into it. A view without a target has no
    // size, and the plan refuses it.
    private TargetSize SizeOfTarget(in RenderView2D view, int index)
    {
        if (view.Camera.Scaling == CameraScaling.PixelPerfect)
        {
            throw new NotSupportedException(string.Create(
                CultureInfo.InvariantCulture, $"views[{index}]: the renderer can't draw CameraScaling.PixelPerfect yet."));
        }

        if (!view.Target.IsSwapchain)
        {
            return default;
        }

        SwapchainInfo target = _device.GetSwapchainInfo(view.Target.SwapchainHandle);
        if (target.Format is not (TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb))
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"views[{index}]: sprites can't be drawn into a swapchain of the format {target.Format}. Create it with SwapchainFormat.Srgb."));
        }

        return new TargetSize(target.Width, target.Height);
    }

    // Behind the plan's own checks, in the order the views are given in. A disposed batch is in no list either, but the
    // plan has refused it by then.
    private void ThrowIfForeign(ReadOnlySpan<RenderView2D> views)
    {
        for (int i = 0; i < views.Length; i++)
        {
            FramePacket2D packet = views[i].Packet;
            for (int entry = 0; entry < packet.Retained.Length; entry++)
            {
                if (!_batches.Contains(packet.Retained[entry].Batch))
                {
                    _plan.Clear();
                    throw new ArgumentException(string.Create(
                        CultureInfo.InvariantCulture, $"views[{i}]: the batch of retained draw {entry} of packet '{packet.Name}' belongs to another renderer."));
                }
            }
        }
    }

    // Before the first pass, so that one changed packet or unusable batch leaves nothing recorded.
    private void ThrowIfPacketsChanged()
    {
        for (int place = 0; place < _plan.Count; place++)
        {
            ref readonly PlannedView planned = ref _plan[place];
            FramePacket2D packet = planned.View.Packet;

            // Disposing a packet keeps its version. Its own check throws here.
            _ = packet.Sprites;
            if (packet.Version != planned.PacketVersion)
            {
                throw new InvalidOperationException(
                    $"Renderer2D.Record: the packet '{packet.Name}' was changed after Prepare, which planned its old contents. Call Prepare last.");
            }

            for (int i = 0; i < packet.Retained.Length; i++)
            {
                if (packet.Retained[i].Batch.IsDisposed)
                {
                    throw new ObjectDisposedException(typeof(RetainedBatch2D).FullName, string.Create(
                        CultureInfo.InvariantCulture, $"Renderer2D.Record: the batch of retained draw {i} of packet '{packet.Name}' was disposed after Prepare."));
                }

                // On a lost device nothing is drawn anyway, and Record says so.
                if (packet.Retained[i].Batch.Buffer.IsNull && !_device.IsLost)
                {
                    throw new ArgumentException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"Renderer2D.Record: the batch of retained draw {i} of packet '{packet.Name}' has no buffer: a recovery of the device couldn't make it."));
                }
            }
        }
    }

    private Result RecordView(CommandList commands, int place, ReadOnlySpan<SwapchainFrame2D> swapchainImages)
    {
        ref readonly PlannedView planned = ref _plan[place];
        foreach (ref readonly SwapchainFrame2D frame in swapchainImages)
        {
            if (frame.Swapchain != planned.View.Target.SwapchainHandle)
            {
                continue;
            }

            // Moves the later views' parts of the plan, so what this view draws is read after it.
            TargetSize size = new(frame.Image.Width, frame.Image.Height);
            if (size != _sizes[_plan.IndexOf(place)])
            {
                _plan.PlanView(place, size);
                ReplannedViews++;
            }

            Result result = _recorder.Record(commands, planned, _plan.GetPlan(place), frame.Image);
            RecordedViews++;
            return result;
        }

        SkippedViews++;
        return Result.Success;
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
