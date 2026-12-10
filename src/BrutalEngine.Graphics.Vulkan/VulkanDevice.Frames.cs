using System;
using System.Diagnostics.CodeAnalysis;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Recording;
using BrutalEngine.Graphics.Vulkan.Resources;
using BrutalEngine.Graphics.Vulkan.Swapchains;

namespace BrutalEngine.Graphics.Vulkan;

/// <summary>
/// The device's frames and presentation (docs/design/graphics-vulkan.md sections 4 and 5): waits, opens, records and
/// submits per slot, and the swapchains frames acquire from and present to.
/// </summary>
internal sealed partial class VulkanDevice
{
    /// <summary>Waits, bounded by <c>GpuTimeout</c>, until the frame last submitted from a slot has completed.</summary>
    /// <param name="frameSlot">The slot.</param>
    /// <returns>
    /// Success once it completed, at once for a slot with nothing pending; <see cref="ErrorKind.Timeout"/> after the
    /// timeout, which marks the device lost as a timeout; any other failure with its native code; or the gate's loss
    /// without a driver call.
    /// </returns>
    /// <remarks>Allocates nothing.</remarks>
    public Result WaitForFrame(int frameSlot) => _gate.IsLost ? _gate.LostError : _slots.Wait(frameSlot, _timeout);

    /// <summary>Reports, without waiting, whether the frame last submitted from a slot has completed.</summary>
    /// <param name="frameSlot">The slot.</param>
    /// <returns>Whether it completed (true for a slot with nothing pending), a failure, or the gate's loss without a driver call.</returns>
    /// <remarks>Allocates nothing.</remarks>
    public Result<bool> IsFrameComplete(int frameSlot) => _gate.IsLost ? _gate.LostError : _slots.IsComplete(frameSlot);

    /// <summary>
    /// Opens a slot for a new frame: forgets the frame bind groups it made last time, then resets its command pool and
    /// frame descriptor pools, which releases their sets.
    /// </summary>
    /// <param name="frameSlot">The slot, whose <see cref="WaitForFrame"/> has just succeeded.</param>
    /// <returns>Success, a failed reset with its native code, or the gate's loss without a driver call.</returns>
    /// <remarks>Frame bind groups made from now until <see cref="Execute"/> belong to this slot. Allocates nothing.</remarks>
    public Result BeginFrame(int frameSlot)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        // Forgotten before the slots report: any failure of Begin is a loss to the front end, which makes no more groups.
        ulong[] groups = _frameGroups[frameSlot];
        for (int i = 0; i < _frameGroupCounts[frameSlot]; i++)
        {
            _ = _bindGroups.TryRemove(groups[i], out _);
        }

        _frameGroupCounts[frameSlot] = 0;
        _openSlot = frameSlot;
        return _slots.Begin(frameSlot);
    }

    /// <summary>
    /// Records and submits a planned frame: begins the slot's command buffer, records the fixed prologue (the validation
    /// canary's barrier when one is pending; the timestamp reset will come first once timestamps exist), records the plan
    /// (ending with the host-read barrier when a copy wrote a <see cref="BackendMemory.HostReadback"/> buffer), then ends
    /// it and submits it with the slot's fence, waiting on each acquired image's acquire semaphore and signalling its
    /// render-finished semaphore, both at <c>COLOR_ATTACHMENT_OUTPUT</c>.
    /// </summary>
    /// <param name="plan">The frame's plan, valid during the call only.</param>
    /// <returns>
    /// Success once submitted; or the first failure (beginning, a record the recorder refuses, ending or submitting),
    /// after which the slot's fence is still signalled unless the submit itself failed; or the gate's loss without a
    /// driver call.
    /// </returns>
    /// <exception cref="ArgumentException">An acquired image names no live swapchain (a front-end bug); thrown before recording.</exception>
    /// <exception cref="InvalidOperationException">The command stream is malformed (a front-end bug).</exception>
    /// <remarks>
    /// The acquired images resolve into arrays the device sizes at <c>CreateSwapchain</c> for every live swapchain, so
    /// this allocates nothing.
    /// </remarks>
    public Result Execute(in FramePlan plan)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        int slot = plan.FrameSlot;
        ReadOnlySpan<SwapchainImageUse> uses = plan.Acquired;
        for (int i = 0; i < uses.Length; i++)
        {
            VulkanSwapchain swapchain = LiveSwapchain(uses[i].Swapchain).Swapchain;
            int image = uses[i].ImageIndex;
            _acquired[i] = new FrameRecorder.AcquiredImage(swapchain.GetImage(image), swapchain.GetView(image), new VkExtent2D(swapchain.Plan.Width, swapchain.Plan.Height));
            _waits[i] = swapchain.GetAcquireSemaphore(slot);
            _signals[i] = swapchain.GetRenderFinished(image);
        }

        Result<CommandBuffer> begun = _slots.BeginRecording(slot);
        if (!begun.TryGetValue(out CommandBuffer commands))
        {
            return begun.Error;
        }

        _canary?.Record(_commands, commands.Handle);
        Result recorded = _recorder.Record(commands.Handle, plan, Context, _acquired.AsSpan(0, uses.Length));
        return recorded.IsFailure ? recorded : _slots.Submit(slot, _waits.AsSpan(0, uses.Length), _signals.AsSpan(0, uses.Length));
    }

    /// <summary>Reads the timestamps a slot's last frame wrote; no frame writes any yet.</summary>
    /// <param name="frameSlot">The slot.</param>
    /// <param name="ticks">Not written.</param>
    /// <returns>
    /// Always <see langword="false"/>: the device records no timestamp queries yet, so no frame has results, even when
    /// <see cref="GraphicsFeatures.TimestampQueries"/> was negotiated.
    /// </returns>
    /// <remarks>Never calls the driver. Allocates nothing.</remarks>
    [SuppressMessage("Style", "IDE0060:Remove unused parameter", Justification = "The contract's signature (IBackendDevice.TryReadTimestamps); timestamp queries will read both (#329).")]
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "A contract member of the device (IBackendDevice.TryReadTimestamps).")]
    public bool TryReadTimestamps(int frameSlot, Span<ulong> ticks) => false; // TODO(#329): read the slot's query pool.

    /// <summary>
    /// Waits, bounded, until the device has finished all submitted work: each swapchain's armed present fences, then every
    /// pending slot's fence, each wait bounded by <c>GpuTimeout</c>, and only then <c>vkDeviceWaitIdle</c> (section 5).
    /// </summary>
    /// <returns>Success, the first failure with its native code (a timeout marks the device lost as one), or the gate's loss without a driver call.</returns>
    /// <remarks>Allocates nothing.</remarks>
    public Result WaitIdle()
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        foreach ((ulong _, SwapchainState state) in _swapchains)
        {
            Result presented = state.Swapchain.PresentFences?.WaitAll(_core.Device, _gate, _timeout) ?? Result.Success;
            if (presented.IsFailure)
            {
                return presented;
            }
        }

        return _slots.WaitIdle(_timeout);
    }

    /// <summary>Holds a surface for <see cref="CreateSwapchain"/>: the window surface <c>CreateSurface</c> makes, or a test's.</summary>
    /// <param name="surface">A surface of the device's instance; not the null handle.</param>
    /// <param name="owned">Whether <see cref="DestroySurface"/> and disposal destroy it.</param>
    /// <returns>The surface's id; never 0.</returns>
    /// <remarks>Allocates when the table grows.</remarks>
    internal ulong AdoptSurface(VkSurfaceKHR surface, bool owned) => _surfaces.Add(new Surface(surface, owned));

    /// <summary>Forgets a surface and, when the device owns it, destroys it, unless a timeout loss left the GPU hung.</summary>
    /// <param name="surface">The surface's id, with no live swapchain on it; a stale id does nothing.</param>
    /// <remarks>Never fails. Allocates nothing.</remarks>
    public unsafe void DestroySurface(ulong surface)
    {
        if (_surfaces.TryRemove(surface, out Surface held) && held.Owned && !_gate.LostTimedOut)
        {
            // Sound: the surface is of this live instance, whose table was loaded with VK_KHR_surface; no allocator.
            _instance.Brutal.PInvoke.vkDestroySurfaceKHR.Invoke(_instance.Handle, held.Handle, null);
        }
    }

    /// <summary>
    /// Creates a swapchain on a surface, or recreates one: reads the surface, plans for the window's pixel size and the
    /// options, creates the swapchain (retiring the old one), and registers its images and views as swapchain-owned
    /// textures and views, which never go to <c>Destroy</c>.
    /// </summary>
    /// <param name="request">The surface, its window, the options and the swapchain being replaced (0 for none).</param>
    /// <returns>
    /// The swapchain's id and what it really is; the queries', the planner's or the creation's failure (a failed
    /// recreation still retires the old swapchain); the internal error <see cref="StaleSurface"/> without a driver call; or
    /// the gate's loss without a driver call. A requested present mode the surface doesn't offer falls back to FIFO and is
    /// logged once, at <see cref="Core.Logging.LogLevel.Warning"/>.
    /// </returns>
    /// <exception cref="ArgumentException">The old swapchain id isn't live (a front-end bug).</exception>
    /// <remarks>Allocates.</remarks>
    public Result<BackendSwapchain> CreateSwapchain(in BackendSwapchainRequest request)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        if (!_surfaces.TryGet(request.Surface, out Surface surface))
        {
            return new EngineError(ErrorKind.Native, StaleSurface);
        }

        VulkanSwapchain? old = request.OldSwapchain == 0 ? null : LiveSwapchain(request.OldSwapchain).Swapchain;
        Result<SurfaceFacts> facts = SurfaceQueries.Read(_core, surface.Handle, _gate);
        if (!facts.TryGetValue(out SurfaceFacts read))
        {
            return facts.Error;
        }

        Result<SwapchainPlan> planned = SwapchainPlanner.Plan(read, new VkExtent2D(request.Source.PixelWidth, request.Source.PixelHeight), request.Options);
        Result<VulkanSwapchain> created = planned.IsSuccess ? VulkanSwapchain.Create(_core, surface.Handle, planned.Value, old, _slots.Count, _gate, _timeout, null, _log) : planned.Error;
        if (!created.TryGetValue(out VulkanSwapchain? swapchain))
        {
            return created.Error;
        }

        SwapchainPlan plan = swapchain.Plan;
        if (plan.PresentModeFellBack)
        {
            _log.Warning($"swapchain present mode {request.Options.PresentMode} isn't offered by the surface; using Fifo");
        }

        return new BackendSwapchain(Register(swapchain), new SwapchainInfo(plan.Width, plan.Height, plan.TextureFormat, plan.PresentMode, swapchain.ImageCount, plan.SupportsCopyDestination));
    }

    /// <summary>Destroys a swapchain and forgets its images' texture and view ids, never its surface.</summary>
    /// <param name="swapchain">The swapchain's id, retired or not; a stale id does nothing.</param>
    /// <remarks>
    /// With present fences the swapchain waits for its presents first, bounded; after a timeout loss its native objects are
    /// kept on purpose (<see cref="VulkanSwapchain.Dispose"/>). Never fails. Allocates nothing.
    /// </remarks>
    public void DestroySwapchain(ulong swapchain)
    {
        if (!_swapchains.TryRemove(swapchain, out SwapchainState? state))
        {
            return;
        }

        for (int i = 0; i < state.Textures.Length; i++)
        {
            _ = _textures.Table.TryRemove(state.Textures[i], out _);
            _ = _views.Table.TryRemove(state.Views[i], out _);
        }

        state.Swapchain.Dispose();
    }

    /// <summary>Gets the texture and view ids of one swapchain image, as <see cref="CreateSwapchain"/> registered them.</summary>
    /// <param name="swapchain">The swapchain's id, live.</param>
    /// <param name="imageIndex">The image's index, from 0 to the image count minus 1.</param>
    /// <param name="texture">The image's texture id.</param>
    /// <param name="view">The image's view id.</param>
    /// <exception cref="ArgumentException"><paramref name="swapchain"/> isn't live (a front-end bug).</exception>
    /// <exception cref="IndexOutOfRangeException"><paramref name="imageIndex"/> is out of range (a front-end bug).</exception>
    /// <remarks>Allocates nothing.</remarks>
    public void GetSwapchainImage(ulong swapchain, int imageIndex, out ulong texture, out ulong view)
    {
        SwapchainState state = LiveSwapchain(swapchain);
        (texture, view) = (state.Textures[imageIndex], state.Views[imageIndex]);
    }

    /// <summary>Acquires a swapchain's next image for the frame in a slot, waiting at most <c>GpuTimeout</c>.</summary>
    /// <param name="swapchain">The swapchain's id, live and not retired.</param>
    /// <param name="frameSlot">The open frame's slot.</param>
    /// <returns>The swapchain component's status, image index and native code; <see cref="SwapchainStatus.DeviceLost"/> without a driver call once lost.</returns>
    /// <exception cref="ArgumentException"><paramref name="swapchain"/> isn't live (a front-end bug).</exception>
    /// <remarks>Allocates nothing.</remarks>
    public BackendAcquire AcquireImage(ulong swapchain, int frameSlot) => LiveSwapchain(swapchain).Swapchain.Acquire(frameSlot, _timeout);

    /// <summary>Presents an image the last <see cref="Execute"/> left presentable, on the device's queue.</summary>
    /// <param name="swapchain">The swapchain's id, live.</param>
    /// <param name="imageIndex">The image's index, from a successful acquire in that frame.</param>
    /// <returns>The swapchain component's status and native code; <see cref="SwapchainStatus.DeviceLost"/> without a driver call once lost.</returns>
    /// <exception cref="ArgumentException"><paramref name="swapchain"/> isn't live (a front-end bug).</exception>
    /// <remarks>Allocates nothing.</remarks>
    public BackendPresent Present(ulong swapchain, int imageIndex) => LiveSwapchain(swapchain).Swapchain.Present(_core.Queue, imageIndex);

    private SwapchainState LiveSwapchain(ulong id) =>
        _swapchains.TryGet(id, out SwapchainState? state) ? state : throw new ArgumentException("The id isn't a live swapchain of this device.", nameof(id));

    // Records the images as swapchain-owned textures and views, and grows the acquired-image arrays to one entry per live
    // swapchain, so Execute never has to.
    private ulong Register(VulkanSwapchain swapchain)
    {
        SwapchainPlan plan = swapchain.Plan;
        TextureDescription description = new()
        {
            Format = plan.TextureFormat,
            Width = plan.Width,
            Height = plan.Height,
            Usage = TextureUsage.ColorTarget | (plan.SupportsCopyDestination ? TextureUsage.CopyDestination : TextureUsage.None),
        };
        ulong[] textures = new ulong[swapchain.ImageCount];
        ulong[] views = new ulong[swapchain.ImageCount];
        for (int i = 0; i < textures.Length; i++)
        {
            textures[i] = _textures.Table.Add(new TextureFactory.Entry(swapchain.GetImage(i), default, description));
            views[i] = _views.Table.Add(new ViewFactory.Entry(swapchain.GetView(i), new TextureViewDescription { Texture = default }, textures[i]));
        }

        ulong id = _swapchains.Add(new SwapchainState(swapchain, textures, views));
        if (_swapchains.Count > _acquired.Length)
        {
            int capacity = _swapchains.Count * 2;
            Array.Resize(ref _acquired, capacity);
            Array.Resize(ref _waits, capacity);
            Array.Resize(ref _signals, capacity);
        }

        return id;
    }
}
