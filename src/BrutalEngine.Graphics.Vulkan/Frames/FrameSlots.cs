using System;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Swapchains;

namespace BrutalEngine.Graphics.Vulkan.Frames;

/// <summary>
/// A device's frames in flight (docs/design/graphics-vulkan.md section 5): per slot a fence, a command pool with one
/// primary command buffer and a <c>submitted</c> flag, plus the frame bind groups' descriptor pools when given, with the
/// contract's waits, polls, opens and submits (<c>IBackendDevice.WaitForFrame</c>, <c>IsFrameComplete</c>,
/// <c>BeginFrame</c> and <c>Execute</c>'s submit), and the bounded idle wait.
/// </summary>
/// <remarks>
/// <para>
/// Every result-returning call goes through the device's gate on the raw function table; the submit skips BRUTAL's
/// queue lock (section 13, rules 1 and 6). A fence wait that fails without a reported loss (a timeout, or out of
/// memory) can't prove the work finished, so it marks the gate lost as a timeout (<see cref="VulkanCallGate.MarkLost"/>),
/// as present-fence waits do. A lost gate doesn't stop these calls: the device refuses frame calls after a loss (section 12).
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. Creation allocates; <see cref="Wait"/>, <see cref="IsComplete"/>,
/// <see cref="Begin"/>, <see cref="BeginRecording"/> and <see cref="Submit"/> allocate no managed memory, on success
/// and on failure.
/// </para>
/// </remarks>
internal sealed unsafe class FrameSlots : IDisposable
{
    /// <summary>The wait semaphores, and separately the signal semaphores, a submit keeps on the stack; more use the scratch block.</summary>
    internal const int StackSemaphores = 8;

    private const string AllocateCommandBuffersName = "vkAllocateCommandBuffers";

    private readonly VulkanDeviceCore _core;
    private readonly VulkanCallGate _gate;
    private readonly FrameSlot[] _slots;
    private readonly SubmitScratch _scratch;
    private readonly FramePools? _descriptors;
    private bool _disposed;

    private FrameSlots(VulkanDeviceCore core, VulkanCallGate gate, int count, INativeAllocator allocator, FramePools? descriptors)
    {
        _core = core;
        _gate = gate;
        _descriptors = descriptors;
        _slots = new FrameSlot[count];
        for (int i = 0; i < count; i++)
        {
            _slots[i] = new FrameSlot();
        }

        _scratch = new SubmitScratch(allocator);
    }

    /// <summary>Gets the number of slots, 1 to 3.</summary>
    public int Count => _slots.Length;

    /// <summary>Creates a device's frame slots: per slot a signalled fence, a <c>TRANSIENT</c> command pool on the device's queue family and one primary command buffer.</summary>
    /// <param name="core">The device; it outlives the slots.</param>
    /// <param name="framesInFlight">The device's frames in flight, 1 to 3.</param>
    /// <param name="allocator">The device request's allocator, for the scratch block; it outlives the slots.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="descriptors">
    /// The frame bind groups' descriptor pools, one chain per slot, which <see cref="Begin"/> resets; or
    /// <see langword="null"/> for none. They stay the caller's, who disposes them after the slots' last frame completed.
    /// </param>
    /// <returns>
    /// The slots, owned by the caller; or the first failed call's error (<see cref="VkCheck.Error"/>, or for BRUTAL's
    /// command buffer allocation <see cref="VkCheck.FromException"/>), after which everything this call created has been
    /// destroyed.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="core"/>, <paramref name="allocator"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesInFlight"/> is outside 1 to 3.</exception>
    /// <exception cref="ArgumentException"><paramref name="descriptors"/> has a chain count other than <paramref name="framesInFlight"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    /// <remarks>Allocates. An exception part-way through, from running out of memory say, leaves nothing behind either.</remarks>
    public static Result<FrameSlots> Create(VulkanDeviceCore core, int framesInFlight, INativeAllocator allocator, VulkanCallGate gate, FramePools? descriptors = null)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(allocator);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentOutOfRangeException.ThrowIfLessThan(framesInFlight, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(framesInFlight, VulkanSwapchain.MaxFramesInFlight);
        if (descriptors is not null && descriptors.Count != framesInFlight)
        {
            throw new ArgumentException("The descriptor pools need one chain per frame slot.", nameof(descriptors));
        }

        Device device = core.Device;
        FrameSlots slots = new(core, gate, framesInFlight, allocator, descriptors);
        bool keep = false;
        try
        {
            foreach (FrameSlot slot in slots._slots)
            {
                Result created = slots.CreateObjects(device, slot);
                if (created.IsFailure)
                {
                    return created.Error;
                }
            }

            keep = true;
            return slots;
        }
        finally
        {
            // A failed call or an exception part-way through: destroy exactly what was created so far.
            if (!keep)
            {
                slots.Dispose();
            }
        }
    }

    /// <summary>Gets a slot's fence and pool, for tests that read the fence through the driver or destroy what a timeout loss kept.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The handles.</returns>
    /// <exception cref="ObjectDisposedException">The slots are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    internal (VkFence Fence, VkCommandPool Pool) GetObjects(int slot) => (Slot(slot).Fence, Slot(slot).Pool);

    /// <summary>Waits, bounded, until the work last submitted from a slot has completed (<c>WaitForFrame</c>).</summary>
    /// <param name="slot">The slot.</param>
    /// <param name="timeout"><c>GpuTimeout</c> in nanoseconds, as BRUTAL's <c>nint</c> for <c>uint64_t</c> (section 13, rule 7); not negative.</param>
    /// <returns>
    /// Success at once, without a driver call, for a slot with no successful submit since its fence was last reset;
    /// otherwise <c>vkWaitForFences</c>' result: success once the fence signalled, or <see cref="VkCheck.Error"/>'s
    /// failure (<c>VK_TIMEOUT</c> is <see cref="ErrorKind.Timeout"/>, <c>VK_ERROR_DEVICE_LOST</c> <see cref="ErrorKind.Unavailable"/>).
    /// </returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1, or <paramref name="timeout"/> is negative (the
    /// driver would read it as a <c>uint64_t</c> of 2^63 or more, which never runs out).
    /// </exception>
    /// <remarks>Blocks for at most <paramref name="timeout"/>. Allocates no managed memory.</remarks>
    public Result Wait(int slot, nint timeout)
    {
        FrameSlot frame = Slot(slot);
        ArgumentOutOfRangeException.ThrowIfNegative(timeout);
        if (!frame.Submitted)
        {
            return Result.Success;
        }

        // Sound: the handle is a stack local that outlives the call.
        VkFence fence = frame.Fence;
        return WaitFences(_core.Device, &fence, 1, timeout);
    }

    /// <summary>Reports, without waiting, whether the work last submitted from a slot has completed (<c>IsFrameComplete</c>).</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>
    /// <see langword="true"/> at once, without a driver call, for a slot with no successful submit since its fence was last
    /// reset; otherwise <see langword="true"/> for <c>SUCCESS</c>, <see langword="false"/> for <c>NOT_READY</c>, and
    /// <see cref="VkCheck.Error"/>'s failure for any other result of <c>vkGetFenceStatus</c>.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    /// <remarks>Never blocks. Allocates no managed memory.</remarks>
    public Result<bool> IsComplete(int slot)
    {
        FrameSlot frame = Slot(slot);
        if (!frame.Submitted)
        {
            return true;
        }

        Device device = _core.Device;
        VkResult result = _gate.TryTakeFault(VulkanCall.GetFenceStatus, out VkResult injected) ? injected : device.PInvoke.vkGetFenceStatus.Invoke(device.Handle, frame.Fence);
        if (result == VkResult.NotReady)
        {
            return false;
        }

        Result status = _gate.Check(result, VulkanCall.GetFenceStatus);
        return status.IsFailure ? status.Error : true;
    }

    /// <summary>
    /// Opens a slot for a new frame (<c>BeginFrame</c>): resets its command pool, and with it the command buffer, then the
    /// slot's frame descriptor pools when the slots have them (<see cref="FramePools.Reset"/>).
    /// </summary>
    /// <param name="slot">The slot, whose <see cref="Wait"/> has just succeeded, so none of its work is pending.</param>
    /// <returns>
    /// Success, or the first failure: <c>vkResetCommandPool</c>'s error (<see cref="VkCheck.Error"/>), after which the
    /// descriptor pools aren't reset, or theirs.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    /// <remarks>Allocates no managed memory.</remarks>
    public Result Begin(int slot)
    {
        FrameSlot frame = Slot(slot);
        Device device = _core.Device;
        VkResult result = _gate.TryTakeFault(VulkanCall.ResetCommandPool, out VkResult injected) ? injected : device.PInvoke.vkResetCommandPool.Invoke(device.Handle, frame.Pool, default);
        Result reset = _gate.Check(result, VulkanCall.ResetCommandPool);
        return reset.IsFailure || _descriptors is null ? reset : _descriptors.Reset(slot);
    }

    /// <summary>Begins recording a slot's command buffer for one submit (<c>ONE_TIME_SUBMIT</c>).</summary>
    /// <param name="slot">The slot, opened by <see cref="Begin"/> since its last submit.</param>
    /// <returns>The command buffer, recording, as BRUTAL's struct on the device's table; or <c>vkBeginCommandBuffer</c>'s error.</returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    /// <remarks>Allocates no managed memory.</remarks>
    public Result<CommandBuffer> BeginRecording(int slot)
    {
        FrameSlot frame = Slot(slot);
        Device device = _core.Device;
        VkCommandBufferBeginInfo info = new() { Flags = VkCommandBufferUsageFlags.OneTimeSubmitBit };

        // Sound: the description is a stack local that outlives the call.
        VkResult result = _gate.TryTakeFault(VulkanCall.BeginCommandBuffer, out VkResult injected) ? injected : device.PInvoke.vkBeginCommandBuffer.Invoke(frame.Commands.Handle, &info);
        Result begun = _gate.Check(result, VulkanCall.BeginCommandBuffer);
        return begun.IsFailure ? begun.Error : frame.Commands;
    }

    /// <summary>
    /// Ends a slot's command buffer and submits it on the device's queue with the slot's fence (the end of
    /// <c>Execute</c>), waiting on <paramref name="waits"/> and signalling <paramref name="signals"/>, each at
    /// <c>COLOR_ATTACHMENT_OUTPUT</c> (section 5).
    /// </summary>
    /// <param name="slot">The slot, recording since <see cref="BeginRecording"/>.</param>
    /// <param name="waits">Binary semaphores the submit waits on (the acquired images' acquire semaphores).</param>
    /// <param name="signals">Binary semaphores the submit signals (the acquired images' render-finished semaphores).</param>
    /// <returns>
    /// Success once submitted; or the failed call's error (<see cref="VkCheck.Error"/>). The fence is reset only right
    /// before <c>vkQueueSubmit2</c>, so a failed <c>vkEndCommandBuffer</c> leaves it signalled; the slot's flag is cleared
    /// just before the reset, so after a failed reset or submit the next <see cref="Wait"/> returns at once.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    /// <exception cref="OutOfMemoryException">Growing the scratch block failed; thrown before any driver call, so nothing changed.</exception>
    /// <remarks>
    /// Up to <see cref="StackSemaphores"/> waits and as many signals are described on the stack, more in the
    /// <see cref="SubmitScratch"/> block, which calls the allocator only when it grows. Allocates no managed memory itself.
    /// </remarks>
    public Result Submit(int slot, ReadOnlySpan<VkSemaphore> waits, ReadOnlySpan<VkSemaphore> signals)
    {
        FrameSlot frame = Slot(slot);
        Device device = _core.Device;

        // The descriptions first, so a scratch block that can't grow throws before anything changed.
        VkSemaphoreSubmitInfo* stack = stackalloc VkSemaphoreSubmitInfo[2 * StackSemaphores];
        VkSemaphoreSubmitInfo* semaphores = waits.Length <= StackSemaphores && signals.Length <= StackSemaphores ? stack : _scratch.Reserve(waits.Length + signals.Length);
        Describe(semaphores, waits);
        Describe(semaphores + waits.Length, signals);
        VkCommandBuffer commands = frame.Commands.Handle;
        VkResult result = _gate.TryTakeFault(VulkanCall.EndCommandBuffer, out VkResult injected) ? injected : device.PInvoke.vkEndCommandBuffer.Invoke(commands);
        Result ended = _gate.Check(result, VulkanCall.EndCommandBuffer);
        if (ended.IsFailure)
        {
            return ended;
        }

        // Reset only now, right before the submit, so every failure above leaves the fence signalled; the flag is cleared
        // first, so a failed reset or submit leaves the next wait immediate.
        VkFence fence = frame.Fence;
        frame.Submitted = false;

        // Sound: the handle is a stack local that outlives the call.
        result = _gate.TryTakeFault(VulkanCall.ResetFences, out injected) ? injected : device.PInvoke.vkResetFences.Invoke(device.Handle, 1, &fence);
        Result reset = _gate.Check(result, VulkanCall.ResetFences);
        if (reset.IsFailure)
        {
            return reset;
        }

        // Sound: every pointer is to a stack local of this method or to the scratch block, which nothing frees or grows
        // before the call returns; vkQueueSubmit2 reads the descriptions during the call only.
        VkCommandBufferSubmitInfo buffer = new() { CommandBuffer = commands };
        VkSubmitInfo2 submit = new() { WaitSemaphoreInfoCount = waits.Length, WaitSemaphoreInfos = semaphores, CommandBufferInfoCount = 1, CommandBufferInfos = &buffer, SignalSemaphoreInfoCount = signals.Length, SignalSemaphoreInfos = semaphores + waits.Length };
        result = _gate.TryTakeFault(VulkanCall.QueueSubmit2, out injected) ? injected : device.PInvoke.vkQueueSubmit2.Invoke(_core.Queue, 1, &submit, fence);
        Result submitted = _gate.Check(result, VulkanCall.QueueSubmit2);
        frame.Submitted = submitted.IsSuccess;
        return submitted;
    }

    /// <summary>
    /// Waits, bounded, until the device is idle (section 5): first for every slot whose flag is set, in one
    /// <c>vkWaitForFences</c>, then for <paramref name="presentFences"/>' armed fences in one more, so two waits, each
    /// bounded by <paramref name="timeout"/> and at most twice <paramref name="timeout"/> in all; only then
    /// <c>vkDeviceWaitIdle</c>.
    /// </summary>
    /// <param name="timeout"><c>GpuTimeout</c> in nanoseconds, as BRUTAL's <c>nint</c> for <c>uint64_t</c>; not negative.</param>
    /// <param name="presentFences">A swapchain's present fences (swapchain maintenance1), or <see langword="null"/>.</param>
    /// <returns>
    /// Success once the device is idle; or the first failure, with no later call made: a fence wait's error as in
    /// <see cref="Wait"/> (a failure other than a reported loss marks the gate lost as a timeout), a present-fence wait's
    /// (<see cref="PresentFences.WaitAll"/>), or <c>vkDeviceWaitIdle</c>'s (<see cref="VkCheck.Error"/>).
    /// </returns>
    /// <exception cref="ObjectDisposedException">The slots or the device are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="timeout"/> is negative, which the driver would read as never running out.</exception>
    /// <remarks>
    /// Every submit carries its slot's fence, so once those have signalled <c>vkDeviceWaitIdle</c> has only presentation
    /// left to wait for and returns promptly: a hung GPU makes this return <see cref="ErrorKind.Timeout"/> instead of
    /// blocking forever.
    /// </remarks>
    public Result WaitIdle(nint timeout, PresentFences? presentFences = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(timeout);
        Device device = _core.Device;
        VkFence* fences = stackalloc VkFence[VulkanSwapchain.MaxFramesInFlight];
        int count = 0;
        foreach (FrameSlot frame in _slots)
        {
            if (frame.Submitted)
            {
                fences[count++] = frame.Fence;
            }
        }

        if (count > 0)
        {
            // Sound: the list is a stack local of this method that outlives the call, which reads its first count handles.
            Result waited = WaitFences(device, fences, count, timeout);
            if (waited.IsFailure)
            {
                return waited;
            }
        }

        if (presentFences is not null)
        {
            Result presented = presentFences.WaitAll(device, _gate, timeout);
            if (presented.IsFailure)
            {
                return presented;
            }
        }

        VkResult result = _gate.TryTakeFault(VulkanCall.DeviceWaitIdle, out VkResult injected) ? injected : device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle);
        return _gate.Check(result, VulkanCall.DeviceWaitIdle);
    }

    /// <summary>Frees the scratch block and destroys every created pool (with its command buffer) and fence, newest first; once.</summary>
    /// <exception cref="ObjectDisposedException">The device was disposed first (misuse); nothing is destroyed or freed.</exception>
    /// <remarks>
    /// No submit may still be pending: <see cref="WaitIdle"/> succeeded, or the loss was reported
    /// (<c>VK_ERROR_DEVICE_LOST</c>), after which destroying stays valid. After a timeout loss
    /// (<see cref="VulkanCallGate.LostTimedOut"/>) the native objects are leaked on purpose, because a hung GPU may still
    /// use them (section 5); the scratch block is freed either way, because only the host reads it, during a submit.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Device device = _core.Device;
        _disposed = true;
        _scratch.Dispose();
        if (_gate.LostTimedOut)
        {
            return;
        }

        for (int i = _slots.Length - 1; i >= 0; i--)
        {
            FrameSlot frame = _slots[i];
            if (!frame.Pool.IsNull())
            {
                device.PInvoke.vkDestroyCommandPool.Invoke(device.Handle, frame.Pool, null);
                frame.Pool = default;
            }

            if (!frame.Fence.IsNull())
            {
                device.PInvoke.vkDestroyFence.Invoke(device.Handle, frame.Fence, null);
                frame.Fence = default;
            }
        }
    }

    /// <summary>Writes one entry per semaphore at <c>COLOR_ATTACHMENT_OUTPUT</c>, binary (value 0), device index 0; internal for its host-only test.</summary>
    internal static void Describe(VkSemaphoreSubmitInfo* infos, ReadOnlySpan<VkSemaphore> semaphores)
    {
        for (int i = 0; i < semaphores.Length; i++)
        {
            infos[i] = new VkSemaphoreSubmitInfo { Semaphore = semaphores[i], StageMask = VkPipelineStageFlags2.ColorAttachmentOutputBit };
        }
    }

    private static void ThrowSlotOutOfRange(int slot) =>
        throw new ArgumentOutOfRangeException(nameof(slot), slot, "Not one of the device's frame slots.");

    private FrameSlot Slot(int slot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= (uint)_slots.Length)
        {
            ThrowSlotOutOfRange(slot);
        }

        return _slots[slot];
    }

    // One bounded wait for all the given fences. A failure other than a reported loss marks a timeout loss.
    private Result WaitFences(Device device, VkFence* fences, int count, nint timeout)
    {
        VkResult result = _gate.TryTakeFault(VulkanCall.WaitForFences, out VkResult injected) ? injected : device.PInvoke.vkWaitForFences.Invoke(device.Handle, count, fences, true, timeout);
        Result waited = _gate.Check(result, VulkanCall.WaitForFences);
        if (waited.IsFailure && result != VkResult.ErrorDeviceLost)
        {
            _gate.MarkLost(timedOut: true);
        }

        return waited;
    }

    // Creates a slot's fence, pool and command buffer, storing each handle as soon as it exists.
    private Result CreateObjects(Device device, FrameSlot slot)
    {
        VkFenceCreateInfo fenceInfo = new() { Flags = VkFenceCreateFlags.SignaledBit };
        VkFence fence = default;

        // Sound, for both creations: the descriptions and the handles are stack locals that outlive the calls.
        VkResult result = _gate.TryTakeFault(VulkanCall.CreateFence, out VkResult injected) ? injected : device.PInvoke.vkCreateFence.Invoke(device.Handle, &fenceInfo, null, &fence);
        Result created = _gate.Check(result, VulkanCall.CreateFence);
        if (created.IsFailure)
        {
            return created;
        }

        slot.Fence = fence;
        VkCommandPoolCreateInfo poolInfo = new() { Flags = VkCommandPoolCreateFlags.TransientBit, QueueFamilyIndex = _core.QueueFamily };
        VkCommandPool pool = default;
        result = _gate.TryTakeFault(VulkanCall.CreateCommandPool, out injected) ? injected : device.PInvoke.vkCreateCommandPool.Invoke(device.Handle, &poolInfo, null, &pool);
        created = _gate.Check(result, VulkanCall.CreateCommandPool);
        if (created.IsFailure)
        {
            return created;
        }

        slot.Pool = pool;
        if (_gate.TryTakeFault(VulkanCall.AllocateCommandBuffers, out injected))
        {
            return _gate.Check(injected, VulkanCall.AllocateCommandBuffers);
        }

        // BRUTAL's Abstractions wrapper, because core BRUTAL keeps the allocation internal (section 5); it throws, so this
        // creation-time site converts its exception (section 13, rule 2). The pool frees the buffer when it is destroyed.
        CommandBuffer commands = default;
        try
        {
            device.AllocateCommandBuffers(new VkCommandBufferAllocateInfo { CommandPool = pool, Level = VkCommandBufferLevel.Primary }, new Span<CommandBuffer>(ref commands));
        }
        catch (VkResultError error)
        {
            return VkCheck.FromException(error, AllocateCommandBuffersName);
        }

        slot.Commands = commands;
        return Result.Success;
    }
}
