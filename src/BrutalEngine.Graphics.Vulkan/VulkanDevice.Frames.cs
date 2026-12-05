using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan;

/// <summary>The device's frames (docs/design/graphics-vulkan.md section 5): waits, opens, records and submits per slot.</summary>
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
    /// Records and submits a planned frame: begins the slot's command buffer, records the plan (ending with the host-read
    /// barrier when a copy wrote a <see cref="BackendMemory.HostReadback"/> buffer), then ends it and submits it with the
    /// slot's fence.
    /// </summary>
    /// <param name="plan">The frame's plan, valid during the call only.</param>
    /// <returns>
    /// Success once submitted; or the first failure (beginning, a record the recorder refuses, ending or submitting),
    /// after which the slot's fence is still signalled unless the submit itself failed; or the gate's loss without a
    /// driver call.
    /// </returns>
    /// <exception cref="InvalidOperationException">The command stream is malformed (a front-end bug).</exception>
    /// <remarks>Allocates nothing.</remarks>
    public Result Execute(in FramePlan plan)
    {
        if (_gate.IsLost)
        {
            return _gate.LostError;
        }

        int slot = plan.FrameSlot;
        Result<CommandBuffer> begun = _slots.BeginRecording(slot);
        if (!begun.TryGetValue(out CommandBuffer commands))
        {
            return begun.Error;
        }

        Result recorded = _recorder.Record(commands.Handle, plan, Context);
        return recorded.IsFailure ? recorded : _slots.Submit(slot, ReadOnlySpan<VkSemaphore>.Empty, ReadOnlySpan<VkSemaphore>.Empty);
    }

    /// <summary>
    /// Waits, bounded, until the device has finished all submitted work: every pending slot's fence, each wait bounded by
    /// <c>GpuTimeout</c>, then <c>vkDeviceWaitIdle</c>.
    /// </summary>
    /// <returns>Success, the first failure with its native code (a timeout marks the device lost as one), or the gate's loss without a driver call.</returns>
    /// <remarks>Allocates nothing.</remarks>
    public Result WaitIdle() => _gate.IsLost ? _gate.LostError : _slots.WaitIdle(_timeout);
}
