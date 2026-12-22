using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime;
using System.Threading;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;

namespace BrutalEngine.Graphics.Vulkan.Tests.Frames;

// docs/design/graphics-vulkan.md section 5: the frame slots on every suitable adapter of one validated instance per class
// (on the dev host the RTX and lavapipe). Every row gets its own gate and fault injector, and checks that the instance's
// validation errors and warnings didn't change. Every wait is bounded by WaitNanoseconds.
[Trait("Category", "Gpu")]
public sealed unsafe partial class FrameSlotTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SubmitThenWait_RealDevice_Completes(int framesInFlight)
    {
        OnEveryGpu(gpu =>
        {
            VulkanCallGate gate = new();
            FrameSlots slots = Create(gpu, framesInFlight, gate);
            Assert.Equal(framesInFlight, slots.Count);
            VkFence[] fences = [.. Enumerable.Range(0, framesInFlight).Select(slot => slots.GetObjects(slot).Fence)];
            Assert.DoesNotContain(fences, fence => fence.IsNull());
            Assert.Equal(framesInFlight, fences.Distinct().Count());
            Assert.All(fences, fence => Assert.Equal(VkResult.Success, FenceStatus(gpu, fence)));
            HashSet<nint> buffers = [];

            // Past every slot twice, so each fence is reset and signalled again and each pool is reset after a submit.
            for (int frame = 0; frame < (2 * framesInFlight) + 1; frame++)
            {
                int slot = frame % framesInFlight;
                AssertSuccess(slots.Wait(slot, _timeout));
                Assert.Equal(VkResult.Success, FenceStatus(gpu, fences[slot]));
                AssertSuccess(slots.Begin(slot));
                Result<CommandBuffer> recording = slots.BeginRecording(slot);
                Assert.True(recording.IsSuccess, recording.ToString());
                Assert.False(recording.Value.IsNull());
                _ = buffers.Add(recording.Value.VkHandle);
                AssertSuccess(slots.Submit(slot, [], []));
            }

            Assert.Equal(framesInFlight, buffers.Count);
            for (int slot = 0; slot < framesInFlight; slot++)
            {
                AssertSuccess(slots.Wait(slot, _timeout));
                Assert.Equal(VkResult.Success, FenceStatus(gpu, fences[slot]));
                Result<bool> complete = slots.IsComplete(slot);
                Assert.True(complete.IsSuccess && complete.Value, complete.ToString());
            }

            Assert.False(gate.IsLost);
            slots.Dispose();
        });
    }

    [Fact]
    public void Wait_NeverSubmitted_ReturnsAtOnce()
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 3);
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            faults.FailNth(VulkanCall.GetFenceStatus, 1, VkResult.ErrorDeviceLost);

            for (int slot = 0; slot < 3; slot++)
            {
                AssertSuccess(slots.Wait(slot, _timeout));
                Assert.True(slots.IsComplete(slot).Value);
            }

            // Opened and recording, but not submitted: still nothing to wait for.
            AssertSuccess(slots.Begin(1));
            Assert.True(slots.BeginRecording(1).IsSuccess);
            AssertSuccess(slots.Wait(1, _timeout));
            Assert.True(slots.IsComplete(1).Value);

            Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _), "a fence was waited for");
            Assert.True(faults.TryTake(VulkanCall.GetFenceStatus, out _), "a fence was polled");
            Assert.False(gate.IsLost);
            slots.Dispose();
        });
    }

    [Theory]
    [InlineData((int)VulkanCall.EndCommandBuffer, false, false)]
    [InlineData((int)VulkanCall.EndCommandBuffer, true, true)] // the last frame's submit still carries the signalled fence
    [InlineData((int)VulkanCall.ResetFences, false, false)]
    [InlineData((int)VulkanCall.ResetFences, true, false)]
    [InlineData((int)VulkanCall.QueueSubmit2, false, false)]
    [InlineData((int)VulkanCall.QueueSubmit2, true, false)]
    public void Wait_AfterFailedSubmit_ReturnsAtOnce(int call, bool afterFrame, bool waitsOnFence)
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            if (afterFrame)
            {
                Frame(slots, 1, [], []);
                AssertSuccess(slots.Wait(1, _timeout));
            }

            AssertSuccess(slots.Begin(1));
            Assert.True(slots.BeginRecording(1).IsSuccess);
            faults.FailNth((VulkanCall)call, 1, VkResult.ErrorOutOfDeviceMemory);

            Result failed = slots.Submit(1, [], []);

            Assert.Equal(VkCheck.Error(VkResult.ErrorOutOfDeviceMemory, (VulkanCall)call), failed.Error);
            Assert.False(faults.TryTake((VulkanCall)call, out _), "the fault didn't fire");

            // The fence is reset only right before the submit: a failure before that leaves it signalled.
            VkResult expectedFence = call == (int)VulkanCall.QueueSubmit2 ? VkResult.NotReady : VkResult.Success;
            Assert.Equal(expectedFence, FenceStatus(gpu, slots.GetObjects(1).Fence));
            if (waitsOnFence)
            {
                AssertSuccess(slots.Wait(1, _timeout));
                Assert.True(slots.IsComplete(1).Value);
            }
            else
            {
                faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
                faults.FailNth(VulkanCall.GetFenceStatus, 1, VkResult.ErrorDeviceLost);
                AssertSuccess(slots.Wait(1, _timeout));
                Assert.True(slots.IsComplete(1).Value);
                Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _), "the fence of a failed submit was waited for");
                Assert.True(faults.TryTake(VulkanCall.GetFenceStatus, out _), "the fence of a failed submit was polled");
            }

            // The slot is reused as usual, and its next submit signals the fence again.
            Frame(slots, 1, [], []);
            AssertSuccess(slots.Wait(1, _timeout));
            Assert.Equal(VkResult.Success, FenceStatus(gpu, slots.GetObjects(1).Fence));
            Assert.False(gate.IsLost);
            slots.Dispose();
        });
    }

    [Theory]
    [InlineData(VkResult.Timeout, ErrorKind.Timeout, true)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, false)]
    [InlineData(VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, true)]
    [InlineData(VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, true)]
    [InlineData(VkResult.ErrorUnknown, ErrorKind.Native, true)]
    public void Wait_InjectedResult_MapsKind(VkResult code, ErrorKind kind, bool timedOut)
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            Frame(slots, 1, [], []);
            faults.FailNth(VulkanCall.WaitForFences, 1, code);

            Result waited = slots.Wait(1, _timeout);

            Assert.Equal(new EngineError(kind, "vkWaitForFences failed", (int)code), waited.Error);
            Assert.False(faults.TryTake(VulkanCall.WaitForFences, out _), "the fault didn't fire");

            // A wait that fails without a reported loss can't prove the work finished: a timeout loss.
            Assert.Equal((true, timedOut), (gate.IsLost, gate.LostTimedOut));
            AssertSuccess(slots.Wait(1, _timeout));
            DisposeAfterLoss(gpu, slots, gate);
        });
    }

    [Fact]
    public void IsComplete_NotReady_IsFalse()
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            Frame(slots, 1, [], []);
            faults.FailNth(VulkanCall.GetFenceStatus, 1, VkResult.NotReady);

            Result<bool> running = slots.IsComplete(1);

            Assert.True(running.IsSuccess, running.ToString());
            Assert.False(running.Value);
            Assert.False(faults.TryTake(VulkanCall.GetFenceStatus, out _), "the fault didn't fire");
            Assert.False(gate.IsLost);

            // The driver's own answer once the frame is done, then the failures, which a poll doesn't treat as a timeout.
            AssertSuccess(slots.Wait(1, _timeout));
            Result<bool> done = slots.IsComplete(1);
            Assert.True(done.IsSuccess && done.Value, done.ToString());
            faults.FailNth(VulkanCall.GetFenceStatus, 1, VkResult.ErrorOutOfHostMemory);
            Assert.Equal(new EngineError(ErrorKind.OutOfMemory, "vkGetFenceStatus failed", (int)VkResult.ErrorOutOfHostMemory), slots.IsComplete(1).Error);
            Assert.False(gate.IsLost);
            faults.FailNth(VulkanCall.GetFenceStatus, 1, VkResult.ErrorDeviceLost);
            Assert.Equal(new EngineError(ErrorKind.Unavailable, "vkGetFenceStatus failed", (int)VkResult.ErrorDeviceLost), slots.IsComplete(1).Error);
            Assert.Equal((true, false), (gate.IsLost, gate.LostTimedOut));
            slots.Dispose();
        });
    }

    [Theory]
    [InlineData((int)VulkanCall.ResetCommandPool)]
    [InlineData((int)VulkanCall.BeginCommandBuffer)]
    public void Begin_InjectedFailure_ReportsTheCall(int call)
    {
        OnEveryGpu(gpu =>
        {
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            faults.FailNth((VulkanCall)call, 1, VkResult.ErrorOutOfHostMemory);
            EngineError expected = VkCheck.Error(VkResult.ErrorOutOfHostMemory, (VulkanCall)call);

            if (call == (int)VulkanCall.ResetCommandPool)
            {
                Assert.Equal(expected, slots.Begin(1).Error);
            }
            else
            {
                AssertSuccess(slots.Begin(1));
                Assert.Equal(expected, slots.BeginRecording(1).Error);
            }

            Assert.False(faults.TryTake((VulkanCall)call, out _), "the fault didn't fire");
            Assert.False(gate.IsLost);
            Frame(slots, 1, [], []);
            AssertSuccess(slots.Wait(1, _timeout));
            slots.Dispose();
        });
    }

    [Fact]
    public void Submit_EightWaitsAndSignals_StaysOnTheStack()
    {
        OnEveryGpu(gpu =>
        {
            TrackingAllocator allocator = new(new HeapAllocator(), nameof(Submit_EightWaitsAndSignals_StaysOnTheStack));
            VkSemaphore[] first = CreateSemaphores(gpu, 8);
            VkSemaphore[] second = CreateSemaphores(gpu, 8);
            FrameSlots slots = Create(gpu, 2, new VulkanCallGate(), allocator);

            Frame(slots, 0, [], first);
            Frame(slots, 1, first, second);
            Frame(slots, 0, second, []);

            Assert.Equal(0, allocator.TotalAllocationCount);
            Finish(gpu, slots);
            DestroySemaphores(gpu, [.. first, .. second]);
        });
    }

    [Fact]
    public void Submit_NineWaits_UsesScratchWithoutLeak()
    {
        OnEveryGpu(gpu =>
        {
            TrackingAllocator allocator = new(new HeapAllocator(), nameof(Submit_NineWaits_UsesScratchWithoutLeak));
            VkSemaphore[] first = CreateSemaphores(gpu, 9);
            VkSemaphore[] second = CreateSemaphores(gpu, 9);
            FrameSlots slots = Create(gpu, 2, new VulkanCallGate(), allocator);

            // Nine signals: the first growth, 16 entries of 48 bytes. The layer checks every wait has a pending signal
            // and no signal lands on a semaphore still signalled, which proves where each list was written.
            Frame(slots, 0, [], first);
            Assert.Equal((1L, 1, 16L * 48), (allocator.TotalAllocationCount, allocator.LiveAllocationCount, allocator.LiveBytes));

            // Nine waits and nine signals: 18 entries, so the block doubles once, and later submits reuse it.
            Frame(slots, 1, first, second);
            Assert.Equal((2L, 1, 32L * 48), (allocator.TotalAllocationCount, allocator.LiveAllocationCount, allocator.LiveBytes));
            Frame(slots, 0, second, first);
            Frame(slots, 1, first, []);
            Assert.Equal((2L, 1), (allocator.TotalAllocationCount, allocator.LiveAllocationCount));

            Finish(gpu, slots);
            allocator.ThrowIfLeaks();
            DestroySemaphores(gpu, [.. first, .. second]);
        });
    }

    [Fact]
    public void Submit_NineWaitsNoSignals_UsesScratch()
    {
        OnEveryGpu(gpu =>
        {
            TrackingAllocator allocator = new(new HeapAllocator(), nameof(Submit_NineWaitsNoSignals_UsesScratch));
            VkSemaphore[] semaphores = CreateSemaphores(gpu, 9);
            FrameSlots slots = Create(gpu, 2, new VulkanCallGate(), allocator);

            // Signalled 8 and 1 at a time, both on the stack; then nine waits alone take the first growth.
            Frame(slots, 0, [], semaphores.AsSpan(0, 8));
            Frame(slots, 1, [], semaphores.AsSpan(8));
            Assert.Equal(0, allocator.TotalAllocationCount);
            Frame(slots, 0, semaphores, []);
            Assert.Equal((1L, 16L * 48), (allocator.TotalAllocationCount, allocator.LiveBytes));

            Finish(gpu, slots);
            allocator.ThrowIfLeaks();
            DestroySemaphores(gpu, semaphores);
        });
    }

    [Fact]
    public void Wait_RealTimeout_IsTimeoutLoss()
    {
        OnEveryGpu(gpu =>
        {
            Device device = gpu.Core.Device;
            (FrameSlots slots, _, VulkanCallGate gate) = CreateFaulted(gpu, 2);
            Frame(slots, 1, [], []);
            AssertSuccess(slots.Wait(1, _timeout));

            // The slot still counts as submitted, but its fence is unsignalled with nothing pending: only the driver's
            // own 1 ms timeout ends the wait. On a worker with a bounded join, so a timeout that isn't passed on fails
            // the row (after an empty submit signals the fence) instead of hanging it.
            VkFence fence = slots.GetObjects(1).Fence;
            Assert.Equal(VkResult.Success, device.PInvoke.vkResetFences.Invoke(device.Handle, 1, &fence));
            Result waited = Result.Success;
            Exception? thrown = null;
            Thread worker = new(() =>
            {
                try
                {
                    waited = slots.Wait(1, 1_000_000);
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
                Assert.Equal(VkResult.Success, device.PInvoke.vkQueueSubmit2.Invoke(gpu.Core.Queue, 0, null, fence));
                Assert.True(worker.Join(TimeSpan.FromSeconds(10)), "the wait didn't end after the fence signalled");
            }

            Assert.Null(thrown);
            Assert.True(joined, "the wait ignored its 1 ms timeout");
            Assert.Equal(new EngineError(ErrorKind.Timeout, "vkWaitForFences failed", (int)VkResult.Timeout), waited.Error);
            Assert.True(gate.LostTimedOut);
            DisposeAfterLoss(gpu, slots, gate);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Wait_NegativeTimeout_Throws(bool submitted)
    {
        (FrameSlots slots, VulkanFaultInjector faults, _) = CreateFaulted(fixture.Gpus[0], 2);
        if (submitted)
        {
            Frame(slots, 1, [], []);
        }

        faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
        Assert.Equal("timeout", Assert.Throws<ArgumentOutOfRangeException>(() => slots.Wait(1, -1)).ParamName);
        Assert.True(faults.TryTake(VulkanCall.WaitForFences, out _), "a negative timeout reached the driver");
        AssertSuccess(slots.Wait(1, _timeout));
        slots.Dispose();
    }

    [Fact]
    public void Frames_DoNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            const int Frames = 1000;
            TrackingAllocator allocator = new(new HeapAllocator(), nameof(Frames_DoNotAllocate));
            VkSemaphore[][] chains = [CreateSemaphores(gpu, 1), CreateSemaphores(gpu, 1), CreateSemaphores(gpu, 9), CreateSemaphores(gpu, 9)];
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2, allocator);

            // Warm-up of every measured call, the scratch block's one growth included (named in the PR). The last frame
            // also reads what the loop reads (both results' values, the command buffer's handle, an empty wait list from
            // a conditional, which is Array.Empty), so no member runs for the first time inside the window. A first call
            // JIT-compiles the member on this thread, and a generic type used for the first time (EmptyArray of
            // VkSemaphore) takes a slot in the runtime's statics table; when the table's current bucket is full, the
            // runtime allocates the next one on the thread asking. In a long test process that boundary can fall inside
            // the window: an object[4080] of 32,664 bytes.
            Frame(slots, 0, [], chains[2]);
            Frame(slots, 1, chains[2], chains[3]);
            ReadOnlySpan<VkSemaphore> noSignals = gate.IsLost ? chains[0] : [];
            AssertSuccess(slots.Wait(0, _timeout));
            Result<bool> warmComplete = slots.IsComplete(0);
            Assert.True(warmComplete.IsSuccess && warmComplete.Value);
            AssertSuccess(slots.Begin(0));
            Result<CommandBuffer> warmRecording = slots.BeginRecording(0);
            Assert.True(warmRecording.IsSuccess && warmRecording.Value.VkHandle != 0);
            AssertSuccess(slots.Submit(0, chains[3], noSignals));
            AssertSuccess(slots.Wait(0, _timeout));
            AssertSuccess(slots.Wait(1, _timeout));
            _ = slots.IsComplete(0);

            // Half the frames on the stack path (one wait, one signal), half on the scratch path (nine of each), each frame
            // waiting on what the previous one signalled.
            bool ok = true;
            long checksum = 0;
            long compiled = JitInfo.GetCompiledMethodCount(currentThread: true);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < Frames; frame++)
            {
                int slot = frame % 2;
                int phase = frame < Frames / 2 ? 0 : 2;
                int step = frame - (phase == 0 ? 0 : Frames / 2);
                ReadOnlySpan<VkSemaphore> waits = step == 0 ? [] : chains[phase + ((step - 1) % 2)];
                ok &= slots.Wait(slot, _timeout).IsSuccess;
                Result<bool> complete = slots.IsComplete(slot);
                ok &= complete.IsSuccess && complete.Value;
                ok &= slots.Begin(slot).IsSuccess;
                Result<CommandBuffer> recording = slots.BeginRecording(slot);
                ok &= recording.IsSuccess;
                checksum += recording.Value.VkHandle & 1;
                ok &= slots.Submit(slot, waits, chains[phase + (step % 2)]).IsSuccess;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            long compiledInWindow = JitInfo.GetCompiledMethodCount(currentThread: true) - compiled;
            Assert.True(ok && checksum >= 0);

            // Nothing was compiled on this thread inside the window, so no first-use runtime work could allocate there.
            Assert.Equal(0, compiledInWindow);
            Assert.Equal(0, allocated);

            // The failure branches, each measured on its own: a poll that isn't done, failed opens and submits, then a
            // wait that times out (which marks the timeout loss).
            (int failures, long failed) = (0, 0L);
            AssertSuccess(slots.Wait(0, _timeout));
            AssertSuccess(slots.Wait(1, _timeout));
            failed += Measure(faults, VulkanCall.GetFenceStatus, VkResult.NotReady, () => failures += slots.IsComplete(1).Value ? 0 : 1);
            failed += Measure(faults, VulkanCall.GetFenceStatus, VkResult.ErrorOutOfHostMemory, () => failures += slots.IsComplete(1).IsFailure ? 1 : 0);
            failed += Measure(faults, VulkanCall.ResetCommandPool, VkResult.ErrorOutOfHostMemory, () => failures += slots.Begin(0).IsFailure ? 1 : 0);
            AssertSuccess(slots.Begin(0));
            failed += Measure(faults, VulkanCall.BeginCommandBuffer, VkResult.ErrorOutOfHostMemory, () => failures += slots.BeginRecording(0).IsFailure ? 1 : 0);
            Assert.True(slots.BeginRecording(0).IsSuccess);
            failed += Measure(faults, VulkanCall.EndCommandBuffer, VkResult.ErrorOutOfHostMemory, () => failures += slots.Submit(0, [], []).IsFailure ? 1 : 0);
            AssertSuccess(slots.Begin(0));
            Assert.True(slots.BeginRecording(0).IsSuccess);
            failed += Measure(faults, VulkanCall.ResetFences, VkResult.ErrorOutOfHostMemory, () => failures += slots.Submit(0, [], chains[0]).IsFailure ? 1 : 0);
            AssertSuccess(slots.Begin(0));
            Assert.True(slots.BeginRecording(0).IsSuccess);
            failed += Measure(faults, VulkanCall.QueueSubmit2, VkResult.ErrorOutOfHostMemory, () => failures += slots.Submit(0, chains[2], chains[3]).IsFailure ? 1 : 0);
            long early = GC.GetAllocatedBytesForCurrentThread(); // slot 0's submit failed, so its wait and poll return at once
            failures += slots.Wait(0, _timeout).IsSuccess && slots.IsComplete(0).Value ? 1 : 0;
            failed += GC.GetAllocatedBytesForCurrentThread() - early;
            failed += Measure(faults, VulkanCall.WaitForFences, VkResult.Timeout, () => failures += slots.Wait(1, _timeout).IsFailure ? 1 : 0);
            Assert.Equal(9, failures);
            Assert.Equal(0, failed);
            Assert.True(gate.LostTimedOut);

            DisposeAfterLoss(gpu, slots, gate);
            allocator.ThrowIfLeaks();
            DestroySemaphores(gpu, [.. chains.SelectMany(chain => chain)]);
        });
    }

    [Theory]
    [InlineData(-1, 0)]
    [InlineData((int)VulkanCall.CreateFence, 1)]
    [InlineData((int)VulkanCall.CreateFence, 3)]
    [InlineData((int)VulkanCall.CreateCommandPool, 1)]
    [InlineData((int)VulkanCall.CreateCommandPool, 3)]
    [InlineData((int)VulkanCall.AllocateCommandBuffers, 1)]
    [InlineData((int)VulkanCall.AllocateCommandBuffers, 3)]
    public void Create_FailedCall_DestroysPartialState(int call, int occurrence)
    {
        // Each row on a device of its own, so the layer's report of objects left at vkDestroyDevice belongs to it.
        List<GpuDevices.Adapter> adapters = GpuDevices.Suitable(fixture.Instance);
        Assert.NotEmpty(adapters);
        foreach (GpuDevices.Adapter adapter in adapters)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            using (VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false))
            {
                VulkanFaultInjector faults = new();
                if (call >= 0)
                {
                    faults.FailNth((VulkanCall)call, occurrence, VkResult.ErrorOutOfDeviceMemory);
                }

                Result<FrameSlots> created = FrameSlots.Create(core, 3, new HeapAllocator(), new VulkanCallGate { Faults = faults });
                if (call < 0)
                {
                    Assert.True(created.IsSuccess, created.ToString());
                    created.Value.Dispose();
                }
                else
                {
                    Assert.Equal(VkCheck.Error(VkResult.ErrorOutOfDeviceMemory, (VulkanCall)call), created.Error);
                    Assert.False(faults.TryTake((VulkanCall)call, out _), "the fault didn't fire");
                }
            }

            Assert.Equal(counts, (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
        }
    }

    [Theory]
    [InlineData((int)VulkanCall.CreateFence, 1)]
    [InlineData((int)VulkanCall.CreateFence, 3)]
    [InlineData((int)VulkanCall.CreateCommandPool, 1)]
    [InlineData((int)VulkanCall.CreateCommandPool, 3)]
    [InlineData((int)VulkanCall.AllocateCommandBuffers, 1)]
    [InlineData((int)VulkanCall.AllocateCommandBuffers, 3)]
    public void Create_StepThrows_DestroysPartialState(int call, int occurrence)
    {
        // Each row on a device of its own, as above. A throw at the first fence leaves nothing to destroy.
        List<GpuDevices.Adapter> adapters = GpuDevices.Suitable(fixture.Instance);
        Assert.NotEmpty(adapters);
        foreach (GpuDevices.Adapter adapter in adapters)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            using (VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false))
            {
                InsufficientMemoryException injected = new("injected in the slots' creation");
                VulkanFaultInjector faults = new();
                faults.ThrowNth((VulkanCall)call, occurrence, injected);

                Assert.Same(injected, Assert.Throws<InsufficientMemoryException>(() => FrameSlots.Create(core, 3, new HeapAllocator(), new VulkanCallGate { Faults = faults })));
            }

            Assert.Equal(counts, (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings));
        }
    }

    [Fact]
    public void Create_InvalidArguments_Throw()
    {
        Gpu gpu = fixture.Gpus[0];
        HeapAllocator heap = new();
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => FrameSlots.Create(null!, 2, heap, new VulkanCallGate())).ParamName);
        Assert.Equal("allocator", Assert.Throws<ArgumentNullException>(() => FrameSlots.Create(gpu.Core, 2, null!, new VulkanCallGate())).ParamName);
        Assert.Equal("gate", Assert.Throws<ArgumentNullException>(() => FrameSlots.Create(gpu.Core, 2, heap, null!)).ParamName);
        Assert.Equal("framesInFlight", Assert.Throws<ArgumentOutOfRangeException>(() => FrameSlots.Create(gpu.Core, 0, heap, new VulkanCallGate())).ParamName);
        Assert.Equal("framesInFlight", Assert.Throws<ArgumentOutOfRangeException>(() => FrameSlots.Create(gpu.Core, 4, heap, new VulkanCallGate())).ParamName);
        Assert.Equal("framesInFlight", Assert.Throws<ArgumentOutOfRangeException>(() => FrameSlots.Create(gpu.Core, -1, heap, new VulkanCallGate())).ParamName);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    [InlineData(int.MinValue)]
    public void Members_SlotOutOfRange_Throw(int slot)
    {
        Gpu gpu = fixture.Gpus[0];
        FrameSlots slots = Create(gpu, 2, new VulkanCallGate());
        AssertSlotError(() => slots.Wait(slot, _timeout));
        AssertSlotError(() => slots.IsComplete(slot));
        AssertSlotError(() => slots.Begin(slot));
        AssertSlotError(() => slots.BeginRecording(slot));
        AssertSlotError(() => slots.Submit(slot, [], []));
        AssertSlotError(() => slots.GetObjects(slot));
        slots.Dispose();
    }

    [Fact]
    public void Members_AfterDispose_Throw()
    {
        Gpu gpu = fixture.Gpus[0];
        FrameSlots slots = Create(gpu, 2, new VulkanCallGate());
        slots.Dispose();
        slots.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(() => slots.Wait(0, _timeout));
        _ = Assert.Throws<ObjectDisposedException>(() => slots.IsComplete(0));
        _ = Assert.Throws<ObjectDisposedException>(() => slots.Begin(0));
        _ = Assert.Throws<ObjectDisposedException>(() => slots.BeginRecording(0));
        _ = Assert.Throws<ObjectDisposedException>(() => slots.Submit(0, [], []));
        _ = Assert.Throws<ObjectDisposedException>(() => slots.GetObjects(0));
    }

    [Fact]
    public void Dispose_AfterTimeoutLoss_KeepsNativeObjects()
    {
        OnEveryGpu(gpu =>
        {
            TrackingAllocator allocator = new(new HeapAllocator(), nameof(Dispose_AfterTimeoutLoss_KeepsNativeObjects));
            VkSemaphore[] signals = CreateSemaphores(gpu, 9);
            (FrameSlots slots, VulkanFaultInjector faults, VulkanCallGate gate) = CreateFaulted(gpu, 2, allocator);
            Frame(slots, 1, [], signals);
            faults.FailNth(VulkanCall.WaitForFences, 1, VkResult.Timeout);
            Assert.Equal(ErrorKind.Timeout, slots.Wait(1, _timeout).Error.Kind);
            Assert.True(gate.LostTimedOut);

            // The scratch block is host memory only a submit reads, so it is freed; the fences and pools are kept, which
            // the raw destroys after it prove: destroying a handle twice is reported by the layer.
            DisposeAfterLoss(gpu, slots, gate);
            allocator.ThrowIfLeaks();
            DestroySemaphores(gpu, signals);
        });
    }

    private static void AssertSuccess(Result result) => Assert.True(result.IsSuccess, result.ToString());

    private static void AssertSlotError(Func<object> call) =>
        Assert.Equal("slot", Assert.Throws<ArgumentOutOfRangeException>(call).ParamName);

    private static (FrameSlots Slots, VulkanFaultInjector Faults, VulkanCallGate Gate) CreateFaulted(Gpu gpu, int count, INativeAllocator? allocator = null)
    {
        VulkanFaultInjector faults = new();
        VulkanCallGate gate = new() { Faults = faults };
        return (Create(gpu, count, gate, allocator), faults, gate);
    }

    private static FrameSlots Create(Gpu gpu, int count, VulkanCallGate gate, INativeAllocator? allocator = null)
    {
        Result<FrameSlots> created = FrameSlots.Create(gpu.Core, count, allocator ?? new HeapAllocator(), gate);
        Assert.True(created.IsSuccess, $"{gpu.Name}: {created}");
        return created.Value;
    }

    // One whole frame on a slot: wait, open, record nothing, submit.
    private static void Frame(FrameSlots slots, int slot, ReadOnlySpan<VkSemaphore> waits, ReadOnlySpan<VkSemaphore> signals)
    {
        AssertSuccess(slots.Wait(slot, _timeout));
        AssertSuccess(slots.Begin(slot));
        Assert.True(slots.BeginRecording(slot).IsSuccess);
        AssertSuccess(slots.Submit(slot, waits, signals));
    }

    // Waits for every slot, then disposes.
    private static void Finish(Gpu gpu, FrameSlots slots)
    {
        for (int slot = 0; slot < slots.Count; slot++)
        {
            AssertSuccess(slots.Wait(slot, _timeout));
        }

        Assert.Equal(VkResult.Success, gpu.Core.Device.PInvoke.vkDeviceWaitIdle.Invoke(gpu.Core.Device.Handle));
        slots.Dispose();
    }

    // Disposes slots whose gate is lost; after a timeout loss the slots keep their fences and pools, which the test then
    // destroys itself once the queue is idle, so the device's destruction reports no leak.
    private static void DisposeAfterLoss(Gpu gpu, FrameSlots slots, VulkanCallGate gate)
    {
        Device device = gpu.Core.Device;
        Assert.Equal(VkResult.Success, device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle));
        (VkFence Fence, VkCommandPool Pool)[] kept = [.. Enumerable.Range(0, slots.Count).Select(slots.GetObjects)];
        slots.Dispose();
        foreach ((VkFence fence, VkCommandPool pool) in gate.LostTimedOut ? kept : [])
        {
            device.PInvoke.vkDestroyCommandPool.Invoke(device.Handle, pool, null);
            device.PInvoke.vkDestroyFence.Invoke(device.Handle, fence, null);
        }
    }

    private static VkResult FenceStatus(Gpu gpu, VkFence fence) =>
        gpu.Core.Device.PInvoke.vkGetFenceStatus.Invoke(gpu.Core.Device.Handle, fence);

    private static VkSemaphore[] CreateSemaphores(Gpu gpu, int count)
    {
        Device device = gpu.Core.Device;
        var semaphores = new VkSemaphore[count];
        VkSemaphoreCreateInfo info = new();
        for (int i = 0; i < count; i++)
        {
            VkSemaphore semaphore = default;
            Assert.Equal(VkResult.Success, device.PInvoke.vkCreateSemaphore.Invoke(device.Handle, &info, null, &semaphore));
            semaphores[i] = semaphore;
        }

        return semaphores;
    }

    // Destroys test semaphores once the device is idle.
    private static void DestroySemaphores(Gpu gpu, VkSemaphore[] semaphores)
    {
        Device device = gpu.Core.Device;
        Assert.Equal(VkResult.Success, device.PInvoke.vkDeviceWaitIdle.Invoke(device.Handle));
        foreach (VkSemaphore semaphore in semaphores)
        {
            device.PInvoke.vkDestroySemaphore.Invoke(device.Handle, semaphore, null);
        }
    }

    // Arms one fault, then measures the managed bytes the call allocates.
    private static long Measure(VulkanFaultInjector faults, VulkanCall call, VkResult result, Action body)
    {
        faults.FailNth(call, 1, result);
        long before = GC.GetAllocatedBytesForCurrentThread();
        body();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.False(faults.TryTake(call, out _), $"the {call} fault didn't fire");
        return allocated;
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            TestContext.Current.TestOutputHelper?.WriteLine(gpu.Name);
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }
}
