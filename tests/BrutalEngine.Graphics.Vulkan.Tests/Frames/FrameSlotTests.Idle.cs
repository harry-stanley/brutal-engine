using System;
using System.Threading;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Frames;

// docs/design/graphics-vulkan.md section 5, "WaitIdle": bounded by the slots' fences and the present fences before
// vkDeviceWaitIdle, so it can't block forever on a hung GPU.
public sealed unsafe partial class FrameSlotTests
{
    [Fact]
    public void WaitIdle_OnlySubmittedSlots_AndBounded()
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 3);

            // Nothing submitted: no fence wait at all, but the device still idles (its injected failure comes back).
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorUnknown);
            Assert.Equal(new EngineError(ErrorKind.Native, "vkDeviceWaitIdle failed", (int)VkResult.ErrorUnknown), slots.WaitIdle(_timeout).Error);
            Assert.False(faults.TryTake(VulkanCall.DeviceWaitIdle, out _), "vkDeviceWaitIdle wasn't called with nothing submitted");
            AssertSuccess(slots.WaitIdle(_timeout));
            Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _), "a fence was waited for with nothing submitted");

            // Slot 1 submitted; slot 2's submit failed after its fence was reset, so that fence never signals; slot 0 never
            // submitted. Waiting for slot 2 too would run out of the timeout.
            Frame(slots, 1, [], []);
            AssertSuccess(slots.Wait(2, _timeout));
            AssertSuccess(slots.Begin(2));
            Assert.True(slots.BeginRecording(2).IsSuccess);
            faults.FailNth(VulkanCall.QueueSubmit2, 1, VkResult.ErrorOutOfHostMemory);
            Assert.True(slots.Submit(2, [], []).IsFailure);
            Assert.Equal(VkResult.NotReady, FenceStatus(gpu, slots.GetObjects(2).Fence));
            AssertSuccess(slots.WaitIdle(_timeout));
            Assert.False(gate.IsLost);

            // The submitted slot's fence is waited for, bounded: a timeout there returns before vkDeviceWaitIdle.
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorUnknown);
            Assert.Equal(new EngineError(ErrorKind.Timeout, "vkWaitForFences failed", (int)VkResult.Timeout), slots.WaitIdle(_timeout).Error);
            Assert.False(faults.TryTake(VulkanCall.WaitForFences, out _), "the submitted slot's fence wasn't waited for");
            Assert.True(faults.TryTake(VulkanCall.DeviceWaitIdle, out _), "vkDeviceWaitIdle ran after a fence wait timed out");
            Assert.True(gate.LostTimedOut);
            DisposeAfterLoss(gpu, slots, gate);
        });
    }

    [Theory]
    [InlineData(VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable)]
    public void WaitIdle_AfterTheFences_IdlesTheDevice(VkResult code, ErrorKind kind)
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            Frame(slots, 0, [], []);
            Frame(slots, 1, [], []);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, code);

            Assert.Equal(new EngineError(kind, "vkDeviceWaitIdle failed", (int)code), slots.WaitIdle(_timeout).Error);

            Assert.False(faults.TryTake(VulkanCall.DeviceWaitIdle, out _), "vkDeviceWaitIdle wasn't called");
            Assert.Equal((code == VkResult.ErrorDeviceLost, false), (gate.IsLost, gate.LostTimedOut));
            Assert.Equal(VkResult.Success, FenceStatus(gpu, slots.GetObjects(0).Fence));
            Assert.Equal(VkResult.Success, FenceStatus(gpu, slots.GetObjects(1).Fence));
            AssertSuccess(slots.WaitIdle(_timeout));
            slots.Dispose();
        });
    }

    // With swapchain maintenance1 the idle wait also waits for every present fence a present was enqueued with
    // (PresentFences.WasEnqueued): a present that failed with OUT_OF_HOST_MEMORY wasn't, OUT_OF_DATE_KHR still was.
    // The fence here is never handed to a real present, so a wait for it ends only by timing out: here the injected
    // timeout, and in WaitIdle_RealPresentFenceTimeout_IsTimeoutLoss the driver's own.
    [Theory]
    [InlineData(VkResult.ErrorOutOfHostMemory, false)]
    [InlineData(VkResult.ErrorOutOfDateKHR, true)]
    public void WaitIdle_PresentFences_WaitsOnlyForEnqueuedPresents(VkResult present, bool waits)
    {
        OnEveryGpu(gpu =>
        {
            Device device = gpu.Core.Device;
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            PresentFences fences = new(1);
            AssertSuccess(fences.CreateAll(device, gate));
            AssertSuccess(fences.BeforePresent(device, gate, 0, _timeout));
            fences.AfterPresent(0, present, injected: false);
            Frame(slots, 1, [], []);
            faults.FailNth(VulkanCall.WaitForPresentFence, 1, VkResult.Timeout);
            faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorUnknown);

            Result idle = slots.WaitIdle(_timeout, fences);

            if (waits)
            {
                Assert.Equal(new EngineError(ErrorKind.Timeout, "vkWaitForFences (present fence) failed", (int)VkResult.Timeout), idle.Error);
                Assert.False(faults.TryTake(VulkanCall.WaitForPresentFence, out _), "the enqueued present's fence wasn't waited for");
                Assert.True(faults.TryTake(VulkanCall.DeviceWaitIdle, out _), "vkDeviceWaitIdle ran after a present fence timed out");
                Assert.True(gate.LostTimedOut);
            }
            else
            {
                Assert.Equal(new EngineError(ErrorKind.Native, "vkDeviceWaitIdle failed", (int)VkResult.ErrorUnknown), idle.Error);
                Assert.True(faults.TryTake(VulkanCall.WaitForPresentFence, out _), "the fence of a present that wasn't enqueued was waited for");
                Assert.False(gate.IsLost);
            }

            DisposeAfterLoss(gpu, slots, gate);
            fences.Destroy(device, null);
        });
    }

    [Fact]
    public void WaitIdle_RealSlotTimeout_IsTimeoutLoss()
    {
        OnEveryGpu(gpu =>
        {
            Device device = gpu.Core.Device;
            (FrameSlots slots, _, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            Frame(slots, 1, [], []);
            AssertSuccess(slots.Wait(1, _timeout));

            // Still flagged as submitted, but unsignalled with nothing pending: only the driver's 1 ms timeout ends it.
            VkFence fence = slots.GetObjects(1).Fence;
            Assert.Equal(VkResult.Success, device.PInvoke.vkResetFences.Invoke(device.Handle, 1, &fence));

            Result idle = WaitIdleOnWorker(gpu, slots, null, fence);

            Assert.Equal(new EngineError(ErrorKind.Timeout, "vkWaitForFences failed", (int)VkResult.Timeout), idle.Error);
            Assert.True(gate.LostTimedOut);
            DisposeAfterLoss(gpu, slots, gate);
        });
    }

    [Fact]
    public void WaitIdle_RealPresentFenceTimeout_IsTimeoutLoss()
    {
        OnEveryGpu(gpu =>
        {
            Device device = gpu.Core.Device;
            (FrameSlots slots, _, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            PresentFences fences = new(1);
            AssertSuccess(fences.CreateAll(device, gate));
            AssertSuccess(fences.BeforePresent(device, gate, 0, _timeout));

            // Armed as if its present were enqueued, but never handed to one: only the driver's 1 ms timeout ends it.
            fences.AfterPresent(0, VkResult.Success, injected: false);

            Result idle = WaitIdleOnWorker(gpu, slots, fences, fences.Get(0));

            Assert.Equal(new EngineError(ErrorKind.Timeout, "vkWaitForFences (present fence) failed", (int)VkResult.Timeout), idle.Error);
            Assert.True(gate.LostTimedOut);
            DisposeAfterLoss(gpu, slots, gate);
            fences.Destroy(device, null);
        });
    }

    [Fact]
    public void WaitIdle_NegativeTimeout_Throws()
    {
        (FrameSlots slots, VulkanFaultInjector faults, _) = CreateFaulted(fixture.Gpus[0], 2);
        Frame(slots, 1, [], []);
        faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
        faults.FailNth(VulkanCall.DeviceWaitIdle, 1, VkResult.ErrorUnknown);

        Assert.Equal("timeout", Assert.Throws<ArgumentOutOfRangeException>(() => slots.WaitIdle(-1)).ParamName);

        Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _), "a negative timeout reached the fence wait");
        Assert.True(faults.TryTake(VulkanCall.DeviceWaitIdle, out _), "a negative timeout reached vkDeviceWaitIdle");
        AssertSuccess(slots.WaitIdle(_timeout));
        slots.Dispose();
    }

    [Fact]
    public void WaitIdle_AfterDispose_Throws()
    {
        FrameSlots slots = Create(fixture.Gpus[0], 2, new VulkanCallGate());
        slots.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => slots.WaitIdle(_timeout));
    }

    // WaitIdle with a 1 ms timeout on a worker with a bounded join, so a timeout that isn't passed on fails the row instead
    // of hanging it: the fence is then released with an empty submit before the row fails.
    private static Result WaitIdleOnWorker(Gpu gpu, FrameSlots slots, PresentFences? fences, VkFence release)
    {
        Result idle = Result.Success;
        Exception? thrown = null;
        Thread worker = new(() =>
        {
            try
            {
                idle = slots.WaitIdle(1_000_000, fences);
            }
            catch (Exception exception)
            {
                thrown = exception;
            }
        });
        worker.Start();
        bool joined = worker.Join(TimeSpan.FromSeconds(10));
        if (!joined)
        {
            Assert.Equal(VkResult.Success, gpu.Core.Device.PInvoke.vkQueueSubmit2.Invoke(gpu.Core.Queue, 0, null, release));
            Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "WaitIdle didn't end after the fence signalled");
        }

        Assert.Null(thrown);
        Assert.True(joined, "WaitIdle ignored its 1 ms timeout");
        return idle;
    }
}
