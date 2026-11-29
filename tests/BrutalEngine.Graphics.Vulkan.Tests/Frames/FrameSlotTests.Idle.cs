using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Swapchains;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Frames;

// docs/design/graphics-vulkan.md section 5, "WaitIdle": bounded by the slots' fences and the present fences before
// vkDeviceWaitIdle, so it can't block forever on a hung GPU.
public sealed partial class FrameSlotTests
{
    [Fact]
    public void WaitIdle_OnlySubmittedSlots_AndBounded()
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 3);

            // Nothing submitted: no fence wait at all, then the device idles.
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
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
    // The fence here is never handed to a real present, so a wait for it can only end through the injected timeout.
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
    public void WaitIdle_AfterDispose_Throws()
    {
        FrameSlots slots = Create(fixture.Gpus[0], 2, new VulkanCallGate());
        slots.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => slots.WaitIdle(_timeout));
    }
}
