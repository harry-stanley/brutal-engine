using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Swapchains;

/// <summary>
/// One Vulkan swapchain on a raw surface (docs/design/graphics-vulkan.md section 4): the swapchain, a view and a
/// render-finished semaphore per image, an acquire semaphore per frame slot, and with swapchain maintenance1 a present
/// fence per image; it acquires and presents through the raw device function table.
/// </summary>
/// <remarks>
/// <para>
/// The render-finished semaphores are per image, not per slot: a semaphore a present waits on can be signalled again
/// only once that image has been acquired again, which per-slot semaphores can't guarantee
/// (<c>samples/HelloWindow/Swapchain.cs:5-9</c>). The acquire semaphores are per slot, because the image an acquire
/// returns isn't known until it returns.
/// </para>
/// <para>
/// Acquire and present call <c>vkAcquireNextImageKHR</c> and <c>vkQueuePresentKHR</c> through the raw table
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:247-248</c>), because BRUTAL's wrappers throw on
/// <c>VK_ERROR_OUT_OF_DATE_KHR</c> (upstream issue draft #1), and the raw present skips BRUTAL's queue lock (section 13,
/// rule 6). Their results map through <see cref="VkCheck.SwapchainStatusOf"/>, and pass through the gate so a lost
/// device is detected in one place. Once the gate is lost they return <see cref="SwapchainStatus.DeviceLost"/> without
/// calling the driver.
/// </para>
/// <para>
/// Present fences (section 4, "Present fences") are used exactly when the device enabled a swapchain maintenance1
/// extension (<see cref="DeviceExtensionSet.Selection.SwapchainMaintenance1"/>): each <see cref="Present"/> carries
/// its image's fence (<see cref="PresentFences"/>), and <see cref="Dispose"/> waits for them, bounded by the
/// creation's timeout, so the presents need no idle wait. Without the extension the owner's idle wait before
/// <see cref="Dispose"/> is the fallback, as in M0.
/// </para>
/// <para>
/// The swapchain owns its images; <see cref="Dispose"/> destroys the present fences, the semaphores, the views and the
/// swapchain, never the surface. The owner disposes it before the device: once the device is idle, or, with present
/// fences, once every submit that used its images or semaphores has completed (the frames' fences waited; the presents
/// are waited for here). After a timeout loss it destroys nothing (see <see cref="Dispose"/>).
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread creates, uses and disposes it. Creation allocates (this object and its
/// arrays); <see cref="Acquire"/>, <see cref="Present"/> (with or without present fences, on every failure path too)
/// and the getters allocate nothing.
/// </para>
/// </remarks>
internal sealed unsafe class VulkanSwapchain : IDisposable
{
    /// <summary>The most frames in flight a device has (<c>BackendDeviceRequest.FramesInFlight</c>).</summary>
    internal const int MaxFramesInFlight = 3;

    private readonly VulkanDeviceCore _core;
    private readonly VulkanCallGate _gate;
    private readonly DestroyCounts? _destroys;
    private readonly VkSemaphore[] _acquired;
    private readonly nint _timeout;
    private readonly LogCategory _log;
    private readonly bool _fenced;
    private VkImage[] _images = [];
    private VkImageView[] _views = [];
    private VkSemaphore[] _renderFinished = [];
    private PresentFences? _presentFences;
    private VkSwapchainKHR _handle;
    private bool _disposed;

    // Built before vkCreateSwapchainKHR, with the null handle, so nothing is allocated between the native call and the
    // protected region that destroys what it returned.
    private VulkanSwapchain(VulkanDeviceCore core, VulkanCallGate gate, in SwapchainPlan plan, int framesInFlight, nint timeout, LogCategory log, DestroyCounts? destroys)
    {
        _timeout = timeout;
        _log = log;
        _fenced = core.Extensions.SwapchainMaintenance1 is not null;
        _core = core;
        _gate = gate;
        Plan = plan;
        _acquired = new VkSemaphore[framesInFlight];
        _destroys = destroys;
    }

    /// <summary>Gets the plan the swapchain was created with: its format, extent, usage and present mode.</summary>
    public SwapchainPlan Plan { get; }

    /// <summary>Gets the swapchain's handle; the null handle once destroyed (a swapchain kept after a timeout loss keeps it).</summary>
    public VkSwapchainKHR Handle => _handle;

    /// <summary>Gets the number of images the driver created; at least the plan's image count.</summary>
    public int ImageCount => _images.Length;

    /// <summary>Gets the number of frame slots, each with its own acquire semaphore.</summary>
    public int FramesInFlight => _acquired.Length;

    /// <summary>Gets whether the swapchain uses present fences: the device enabled swapchain maintenance1.</summary>
    public bool UsesPresentFences => _fenced;

    /// <summary>Gets whether <see cref="Dispose"/> has run.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Gets the present fences, for the device's bounded idle wait; <see langword="null"/> without present fences.</summary>
    internal PresentFences? PresentFences => _presentFences;

    /// <summary>Creates a swapchain on a surface, or recreates one.</summary>
    /// <param name="core">The device; it outlives the swapchain.</param>
    /// <param name="surface">The surface, created from the device's instance; not the null handle.</param>
    /// <param name="plan">The planner's decisions (<see cref="SwapchainPlanner.Plan"/>), the surface's current transform included.</param>
    /// <param name="oldSwapchain">
    /// The swapchain being replaced on the same surface, or <see langword="null"/>. It is retired either way and stays the
    /// caller's to dispose, whether this succeeds or fails, once the device is idle.
    /// </param>
    /// <param name="framesInFlight">The device's frame slots, 1 to 3.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="timeout">
    /// <c>GpuTimeout</c> in nanoseconds, as BRUTAL's <c>nint</c> for <c>uint64_t</c> (section 13, rule 7): it bounds every
    /// present-fence wait, in <see cref="Present"/> and in <see cref="Dispose"/>.
    /// </param>
    /// <param name="destroys">A test's counters of destroyed objects, or <see langword="null"/>.</param>
    /// <param name="log">Where <see cref="Dispose"/> logs a swapchain kept after a timeout loss; <c>default</c> for nowhere.</param>
    /// <returns>
    /// The swapchain, owned by the caller. Or a failure, after which everything this call created has been destroyed:
    /// the gate's loss when it is lost (<see cref="VulkanCallGate.LostError"/>: <see cref="ErrorKind.Timeout"/> after a
    /// timeout loss, <see cref="ErrorKind.Unavailable"/> otherwise; no driver call); <see cref="ErrorKind.Cancelled"/>
    /// ("surface extent is zero") for a plan with no area (no driver call); or the first failed call's error
    /// (<see cref="VkCheck.Error"/>), such as <see cref="ErrorKind.OutOfMemory"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="surface"/> is the null handle.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesInFlight"/> is outside 1 to 3.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> or <paramref name="oldSwapchain"/> is disposed.</exception>
    /// <remarks>
    /// The swapchain object and its slot array are allocated before <c>vkCreateSwapchainKHR</c>, so once that call has
    /// returned a handle nothing is allocated outside the region that cleans up. An exception thrown from then on (out of
    /// memory while the images' objects are set up, say) propagates after the swapchain and every view, semaphore and
    /// present fence created before it have been destroyed, as for a failed result; one thrown by the creation call itself
    /// destroys nothing, because no swapchain exists yet.
    /// </remarks>
    public static Result<VulkanSwapchain> Create(
        VulkanDeviceCore core,
        VkSurfaceKHR surface,
        in SwapchainPlan plan,
        VulkanSwapchain? oldSwapchain,
        int framesInFlight,
        VulkanCallGate gate,
        nint timeout,
        DestroyCounts? destroys = null,
        LogCategory log = default)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(gate);
        if (surface.IsNull())
        {
            throw new ArgumentException("The surface is the null handle.", nameof(surface));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(framesInFlight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(framesInFlight, MaxFramesInFlight);
        ObjectDisposedException.ThrowIf(oldSwapchain is { IsDisposed: true }, typeof(VulkanSwapchain));

        Device device = core.Device;
        if (gate.IsLost)
        {
            return gate.LostError;
        }

        if (plan.Width <= 0 || plan.Height <= 0)
        {
            return new EngineError(ErrorKind.Cancelled, "surface extent is zero");
        }

        VkSwapchainCreateInfoKHR info = new()
        {
            Surface = surface,
            MinImageCount = plan.ImageCount,
            ImageFormat = plan.Format,
            ImageColorSpace = plan.ColorSpace,
            ImageExtent = new VkExtent2D(plan.Width, plan.Height),
            ImageArrayLayers = 1,
            ImageUsage = plan.Usage,
            ImageSharingMode = VkSharingMode.Exclusive,
            PreTransform = plan.PreTransform,
            CompositeAlpha = plan.CompositeAlpha,
            PresentMode = plan.VkPresentMode,
            Clipped = true,
            OldSwapchain = oldSwapchain?.Handle ?? default,
        };
        VulkanSwapchain swapchain = new(core, gate, plan, framesInFlight, timeout, log, destroys);
        bool keep = false;
        try
        {
            // Sound: info and handle are stack locals that outlive the call; the driver copies the description.
            VkSwapchainKHR handle = default;
            VkResult result = gate.TryTakeFault(VulkanCall.CreateSwapchain, out VkResult injected) ? injected : device.PInvoke.vkCreateSwapchainKHR.Invoke(device.Handle, &info, null, &handle);
            Result created = gate.Check(result, VulkanCall.CreateSwapchain);
            if (created.IsFailure)
            {
                return created.Error;
            }

            // Stored before any other step, so a failure or throw from here on destroys it.
            swapchain._handle = handle;
            Result filled = swapchain.CreateImageObjects(device);
            if (filled.IsFailure)
            {
                return filled.Error;
            }

            keep = true;
            return swapchain;
        }
        finally
        {
            // A failed result or a throw (out of memory) part-way through: destroy exactly what was created so far, which is
            // nothing when the swapchain's own creation failed.
            if (!keep)
            {
                swapchain.Dispose();
            }
        }
    }

    /// <summary>Gets an image; owned by the swapchain.</summary>
    /// <param name="index">The image's index, from 0 to <see cref="ImageCount"/> minus 1.</param>
    /// <returns>The image.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public VkImage GetImage(int index) => _images[index];

    /// <summary>Gets an image's colour view.</summary>
    /// <param name="index">The image's index.</param>
    /// <returns>The view, of the plan's format.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public VkImageView GetView(int index) => _views[index];

    /// <summary>Gets an image's render-finished semaphore: the frame's submit signals it, <see cref="Present"/> waits on it.</summary>
    /// <param name="index">The image's index.</param>
    /// <returns>The semaphore.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public VkSemaphore GetRenderFinished(int index) => _renderFinished[index];

    /// <summary>Gets a slot's acquire semaphore: <see cref="Acquire"/> signals it, the frame's submit waits on it.</summary>
    /// <param name="slot">The frame slot, from 0 to <see cref="FramesInFlight"/> minus 1.</param>
    /// <returns>The semaphore.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public VkSemaphore GetAcquireSemaphore(int slot) => _acquired[slot];

    /// <summary>Gets an image's present fence, which its presents carry; the null handle without present fences.</summary>
    /// <param name="index">The image's index.</param>
    /// <returns>The fence.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public VkFence GetPresentFence(int index)
    {
        // The image array checks the index, with or without present fences.
        _ = _images[index];
        return _presentFences?.Get(index) ?? default;
    }

    /// <summary>Acquires the next image for a frame slot, signalling the slot's acquire semaphore when it is ready.</summary>
    /// <param name="slot">The frame slot, from 0 to <see cref="FramesInFlight"/> minus 1.</param>
    /// <param name="timeout">
    /// The wait for an available image in nanoseconds, BRUTAL's <c>nint</c> for <c>uint64_t</c>: the caller passes
    /// <c>GpuTimeout</c> as <c>unchecked((nint)ns)</c> (section 13, rule 7).
    /// </param>
    /// <returns>
    /// The status (<see cref="VkCheck.SwapchainStatusOf"/>; a timeout is <see cref="SwapchainStatus.OutOfDate"/>, not a
    /// loss), the image index for <see cref="SwapchainStatus.Success"/> and <see cref="SwapchainStatus.Suboptimal"/> and
    /// -1 otherwise, and the <c>VkResult</c> as the native code.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The swapchain or its device is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    /// <remarks>Allocates nothing.</remarks>
    public BackendAcquire Acquire(int slot, nint timeout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= (uint)_acquired.Length)
        {
            ThrowOutOfRange(nameof(slot), slot);
        }

        if (_gate.IsLost)
        {
            return new BackendAcquire(SwapchainStatus.DeviceLost, -1, (int)VkResult.ErrorDeviceLost);
        }

        Device device = _core.Device;
        // Not -1: a failed acquire leaves it as it was (or as the driver left it), so only the status below decides
        // whether an index is reported.
        int index = 0;

        // Sound: index is a local that outlives the call; the driver writes at most one uint32 into it.
        VkResult result = _gate.TryTakeFault(VulkanCall.AcquireNextImage, out VkResult injected) ? injected
            : device.PInvoke.vkAcquireNextImageKHR.Invoke(device.Handle, _handle, timeout, _acquired[slot], default, &index);

        // Only to mark a lost device; the status below says what happened.
        _ = _gate.Check(result, VulkanCall.AcquireNextImage);
        SwapchainStatus status = VkCheck.SwapchainStatusOf(result, acquire: true);
        return new BackendAcquire(status, status is SwapchainStatus.Success or SwapchainStatus.Suboptimal ? index : -1, (int)result);
    }

    /// <summary>Presents an acquired image on a queue, waiting on the image's render-finished semaphore.</summary>
    /// <param name="queue">The device's queue, which can present to the surface.</param>
    /// <param name="imageIndex">The image's index, from an acquire whose frame signals its render-finished semaphore.</param>
    /// <returns>
    /// The status (<see cref="VkCheck.SwapchainStatusOf"/>) and the <c>VkResult</c> as the native code. With present
    /// fences, the image's fence is first waited for (bounded by the creation's timeout) and reset, then chained to the
    /// present; if that fails, nothing is presented and the failed call's result is returned as
    /// <see cref="SwapchainStatus.DeviceLost"/>. A wait that fails without a reported loss (a timeout) marks the gate lost
    /// as a timeout (<see cref="PresentFences"/>).
    /// </returns>
    /// <exception cref="ObjectDisposedException">The swapchain or its device is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="imageIndex"/> is out of range.</exception>
    /// <remarks>Allocates nothing.</remarks>
    public BackendPresent Present(VkQueue queue, int imageIndex)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)imageIndex >= (uint)_images.Length)
        {
            ThrowOutOfRange(nameof(imageIndex), imageIndex);
        }

        if (_gate.IsLost)
        {
            return new BackendPresent(SwapchainStatus.DeviceLost, (int)VkResult.ErrorDeviceLost);
        }

        Device device = _core.Device;
        VkSwapchainKHR handle = _handle;
        VkSemaphore wait = _renderFinished[imageIndex];

        // Sound: every pointer is to a local or a parameter of this method, which outlive the call; the driver copies
        // the fence's handle, not its address.
        VkPresentInfoKHR info = new() { WaitSemaphoreCount = 1, WaitSemaphores = &wait, SwapchainCount = 1, Swapchains = &handle, ImageIndices = &imageIndex };
        VkFence fence = default;
        VkSwapchainPresentFenceInfoKHR fenceInfo = new() { SwapchainCount = 1, Fences = &fence };
        if (_presentFences is not null)
        {
            Result ready = _presentFences.BeforePresent(device, _gate, imageIndex, _timeout);
            if (ready.IsFailure)
            {
                return new BackendPresent(SwapchainStatus.DeviceLost, ready.Error.NativeCode);
            }

            fence = _presentFences.Get(imageIndex);
            info.Next = &fenceInfo;
        }

        bool isInjected = _gate.TryTakeFault(VulkanCall.QueuePresent, out VkResult injected);
        VkResult result = isInjected ? injected : device.PInvoke.vkQueuePresentKHR.Invoke(queue, &info);
        _presentFences?.AfterPresent(imageIndex, result, isInjected);

        // Only to mark a lost device; the status below says what happened.
        _ = _gate.Check(result, VulkanCall.QueuePresent);
        return new BackendPresent(VkCheck.SwapchainStatusOf(result, acquire: false), (int)result);
    }

    /// <summary>
    /// Destroys the present fences, the acquire semaphores, then each image's semaphore and view, then the swapchain;
    /// once. With present fences it first waits for every present that carried one, in one call bounded by the
    /// creation's timeout (skipped once the gate is lost).
    /// </summary>
    /// <exception cref="ObjectDisposedException">The device was disposed first (misuse); nothing is destroyed.</exception>
    /// <remarks>
    /// <para>
    /// Without present fences the device must be idle; with them, every submit that used the swapchain's images or
    /// semaphores must have completed. Never destroys the surface or the device.
    /// </para>
    /// <para>
    /// After a timeout loss (<see cref="VulkanCallGate.LostTimedOut"/>: this wait ran out or failed without a reported
    /// loss, which marks it, or an earlier wait did) the swapchain's native objects are leaked on purpose: a hung GPU may
    /// still use them, and destroying them then is undefined (section 4). It logs one <see cref="LogLevel.Error"/> line
    /// and destroys nothing; the getters still return the kept handles. After a reported loss
    /// (<c>VK_ERROR_DEVICE_LOST</c>) destroying stays valid, and everything is destroyed.
    /// </para>
    /// <para>
    /// A swapchain whose own creation failed or threw (disposed by <see cref="Create"/>, with the null handle) destroys,
    /// counts and logs nothing: no swapchain, view, semaphore or present fence exists yet.
    /// </para>
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_handle.IsNull())
        {
            // Only Create disposes a swapchain whose own creation failed or threw: nothing native exists yet, so there is
            // nothing to destroy, count or keep.
            return;
        }

        Device device = _core.Device;
        if (_presentFences is not null && !_gate.IsLost)
        {
            // A failure needs no handling here: a timeout marks the gate below, and a reported loss allows destroying.
            _ = _presentFences.WaitAll(device, _gate, _timeout);
        }

        if (_gate.LostTimedOut)
        {
            // Deliberately leaked: never destroyed while a present or submit a hung GPU hasn't finished may use them.
            _log.Error($"device lost after a GPU timeout: swapchain {_handle.VkHandle:X} and its {_images.Length} images' views, semaphores and present fences are kept, not destroyed");
            return;
        }

        _presentFences?.Destroy(device, _destroys);
        foreach (VkSemaphore semaphore in _acquired)
        {
            DestroySemaphore(device, semaphore);
        }

        for (int i = _images.Length - 1; i >= 0; i--)
        {
            DestroySemaphore(device, _renderFinished[i]);
            if (!_views[i].IsNull())
            {
                device.PInvoke.vkDestroyImageView.Invoke(device.Handle, _views[i], null);
                _destroys?.OnView();
            }
        }

        device.PInvoke.vkDestroySwapchainKHR.Invoke(device.Handle, _handle, null);
        _destroys?.OnSwapchain();
        _handle = default;
    }

    private static void ThrowOutOfRange(string name, int value) =>
        throw new ArgumentOutOfRangeException(name, value, "Out of the swapchain's range.");

    // Reads the images with the two-call pattern (their number is fixed, so VK_INCOMPLETE is a failure), then creates a
    // view and a render-finished semaphore per image, an acquire semaphore per slot, and with maintenance1 a present
    // fence per image. Each object is stored as soon as it exists, so Dispose destroys exactly what was created, after a
    // failed result or a throw at any point.
    private Result CreateImageObjects(Device device)
    {
        int count = 0;
        VkImage[] images = [];
        VkResult result = _gate.TryTakeFault(VulkanCall.GetSwapchainImages, out VkResult injected) ? injected : device.PInvoke.vkGetSwapchainImagesKHR.Invoke(device.Handle, _handle, &count, null);
        if (result == VkResult.Success)
        {
            images = new VkImage[count];

            // Sound: count is a local and the array is pinned for the call; the driver writes at most count images.
            fixed (VkImage* pImages = images)
            {
                result = _gate.TryTakeFault(VulkanCall.GetSwapchainImages, out injected) ? injected : device.PInvoke.vkGetSwapchainImagesKHR.Invoke(device.Handle, _handle, &count, pImages);
            }

            images = count < images.Length ? images[..count] : images;
        }

        Result read = _gate.Check(result, VulkanCall.GetSwapchainImages);
        if (read.IsFailure)
        {
            return read;
        }

        // Dispose indexes the views and semaphores for every image, so their arrays exist before the images are stored:
        // a throw while they are allocated leaves no images for Dispose to walk.
        _presentFences = _fenced ? new PresentFences(images.Length) : null;
        _views = new VkImageView[images.Length];
        _renderFinished = new VkSemaphore[images.Length];
        _images = images;
        for (int i = 0; i < _images.Length; i++)
        {
            // Sound: the description and view are stack locals that outlive the call.
            VkImageViewCreateInfo description = new()
            {
                Image = _images[i],
                ViewType = VkImageViewType._2D,
                Format = Plan.Format,
                SubresourceRange = new VkImageSubresourceRange { AspectMask = VkImageAspectFlags.ColorBit, LevelCount = 1, LayerCount = 1 },
            };
            VkImageView view = default;
            result = _gate.TryTakeFault(VulkanCall.CreateImageView, out injected) ? injected : device.PInvoke.vkCreateImageView.Invoke(device.Handle, &description, null, &view);
            Result step = _gate.Check(result, VulkanCall.CreateImageView);
            if (step.IsFailure)
            {
                return step;
            }

            _views[i] = view;
            step = CreateSemaphore(device, out _renderFinished[i]);
            if (step.IsFailure)
            {
                return step;
            }
        }

        for (int slot = 0; slot < _acquired.Length; slot++)
        {
            Result step = CreateSemaphore(device, out _acquired[slot]);
            if (step.IsFailure)
            {
                return step;
            }
        }

        return _presentFences?.CreateAll(device, _gate) ?? Result.Success;
    }

    private Result CreateSemaphore(Device device, out VkSemaphore semaphore)
    {
        VkSemaphoreCreateInfo description = new();
        VkSemaphore created = default;

        // Sound: the description and the handle are stack locals that outlive the call.
        VkResult result = _gate.TryTakeFault(VulkanCall.CreateSemaphore, out VkResult injected) ? injected : device.PInvoke.vkCreateSemaphore.Invoke(device.Handle, &description, null, &created);
        semaphore = result == VkResult.Success ? created : default;
        return _gate.Check(result, VulkanCall.CreateSemaphore);
    }

    private void DestroySemaphore(Device device, VkSemaphore semaphore)
    {
        if (!semaphore.IsNull())
        {
            device.PInvoke.vkDestroySemaphore.Invoke(device.Handle, semaphore, null);
            _destroys?.OnSemaphore();
        }
    }

    /// <summary>A test's counters of the objects a swapchain destroyed.</summary>
    internal sealed class DestroyCounts
    {
        /// <summary>Gets the number of swapchains destroyed.</summary>
        public int Swapchains { get; private set; }

        /// <summary>Gets the number of image views destroyed.</summary>
        public int Views { get; private set; }

        /// <summary>Gets the number of semaphores destroyed.</summary>
        public int Semaphores { get; private set; }

        /// <summary>Gets the number of present fences destroyed.</summary>
        public int Fences { get; private set; }

        /// <summary>Records a destroyed swapchain.</summary>
        internal void OnSwapchain() => Swapchains++;

        /// <summary>Records a destroyed view.</summary>
        internal void OnView() => Views++;

        /// <summary>Records a destroyed semaphore.</summary>
        internal void OnSemaphore() => Semaphores++;

        /// <summary>Records a destroyed present fence.</summary>
        internal void OnFence() => Fences++;
    }
}
