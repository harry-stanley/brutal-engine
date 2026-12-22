using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Frames;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using BrutalEngine.Graphics.Vulkan.Tests.Validation;
using Xunit;
using Gpu = BrutalEngine.Graphics.Vulkan.Tests.Resources.GpuResourceFixture.Gpu;
using Sizes = BrutalEngine.Graphics.Vulkan.Descriptors.PersistentPools.Sizes;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// The frame descriptor pools (docs/design/graphics-vulkan.md section 8) and the frame slots' reset of them: every rule
/// over a scripted single device, and on every suitable real adapter of one shared validated instance the reset at
/// <c>BeginFrame</c>, growth and its one log line, 1,000 warm frames allocating no managed memory, and on each adapter's
/// own device that destroying leaves nothing for the layer to report. Every wait is bounded.
/// </summary>
public sealed unsafe class FramePoolsTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private const long WaitNanoseconds = 5_000_000_000;
    private static readonly nint _timeout = unchecked((nint)WaitNanoseconds);
    private static readonly VkDescriptorSetLayout _layout = new(0x4242);

    public static TheoryData<VkResult> PoolCodes => new() { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorFragmentedPool };

    public static TheoryData<VkResult, VkResult, bool> RetryPairs
    {
        get
        {
            TheoryData<VkResult, VkResult, bool> rows = [];
            foreach (VkResult first in new[] { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorFragmentedPool })
            {
                foreach (VkResult retry in new[] { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorFragmentedPool })
                {
                    rows.Add(first, retry, false);
                    rows.Add(first, retry, true);
                }
            }

            return rows;
        }
    }

    // A code that isn't a pool code, the kind the gate gives it, whether the gate is marked lost, and whether it comes on the retry.
    public static TheoryData<VkResult, ErrorKind, bool, bool> OtherFailures
    {
        get
        {
            TheoryData<VkResult, ErrorKind, bool, bool> rows = [];
            foreach (bool retry in new[] { false, true })
            {
                rows.Add(VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false, retry);
                rows.Add(VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false, retry);
                rows.Add(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true, retry);
                rows.Add(VkResult.ErrorUnknown, ErrorKind.Native, false, retry);
            }

            return rows;
        }
    }

    [Theory]
    [Trait("Category", "Gpu")]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Reset_AtBeginFrame_ReusesPools(int framesInFlight)
    {
        OnEveryGpu(gpu =>
        {
            ForwardingPools native = new(gpu.Core.Device);
            VulkanCallGate gate = new();
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = PersistentPoolsTests.RealLayout(gpu);
            using FramePools pools = new(native, gate, framesInFlight, new HeapAllocator(), default, PersistentPoolsTests.Small);
            FrameSlots slots = CreateSlots(gpu, framesInFlight, gate, pools);
            int frames = 3 * framesInFlight;

            // Each frame fills its slot's 2-set pool: without the reset, the next frame on the slot would need another pool.
            for (int frame = 0; frame < frames; frame++)
            {
                int slot = frame % framesInFlight;
                AssertSuccess(slots.Wait(slot, _timeout));
                AssertSuccess(slots.Begin(slot));
                Assert.NotEqual(AllocateReal(pools, slot, layout), AllocateReal(pools, slot, layout));
                Assert.True(slots.BeginRecording(slot).IsSuccess);
                AssertSuccess(slots.Submit(slot, [], []));
            }

            // One pool per slot, created by its first frame and reset by every later Begin (the first found no pool).
            Assert.Equal((framesInFlight, frames - framesInFlight, 2 * frames, 0), (native.Creates, native.Resets, native.Allocates, native.Frees));
            Assert.All(Enumerable.Range(0, framesInFlight), slot => Assert.Equal(1, pools.PoolCount(slot)));
            AssertSuccess(slots.WaitIdle(_timeout));
            slots.Dispose();
            Assert.True(sets.Destroy(id));
        });
    }

    // The command pool's reset fails first (the descriptor pools aren't reset), then the descriptor pool's (its error).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Begin_ResetFails_ReturnsTheFirstError()
    {
        OnEveryGpu(gpu =>
        {
            ForwardingPools native = new(gpu.Core.Device);
            VulkanFaultInjector faults = new();
            VulkanCallGate gate = new() { Faults = faults };
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = PersistentPoolsTests.RealLayout(gpu);
            using FramePools pools = new(native, gate, 2, new HeapAllocator(), default, PersistentPoolsTests.Small);
            FrameSlots slots = CreateSlots(gpu, 2, gate, pools);
            _ = AllocateReal(pools, 1, layout);

            faults.FailNth(VulkanCall.ResetCommandPool, 1, VkResult.ErrorOutOfHostMemory);
            Assert.Equal(VkCheck.Error(VkResult.ErrorOutOfHostMemory, VulkanCall.ResetCommandPool), slots.Begin(1).Error);
            Assert.Equal(0, native.Resets);

            faults.FailNth(VulkanCall.ResetDescriptorPool, 1, VkResult.ErrorOutOfDeviceMemory);
            Assert.Equal(VkCheck.Error(VkResult.ErrorOutOfDeviceMemory, VulkanCall.ResetDescriptorPool), slots.Begin(1).Error);
            AssertSuccess(slots.Begin(1));
            Assert.Equal(1, native.Resets);
            slots.Dispose();
            Assert.True(sets.Destroy(id));
        });
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void Create_ChainCountDiffersFromSlots_Throws()
    {
        OnEveryGpu(gpu =>
        {
            using FramePools pools = new(new RecordingPools(), new VulkanCallGate(), 2, new HeapAllocator(), default, PersistentPoolsTests.Small);

            Assert.Equal("descriptors", Assert.Throws<ArgumentException>(() => FrameSlots.Create(gpu.Core, 3, new HeapAllocator(), new VulkanCallGate(), pools)).ParamName);
            Assert.Equal("descriptors", Assert.Throws<ArgumentException>(() => FrameSlots.Create(gpu.Core, 1, new HeapAllocator(), new VulkanCallGate(), pools)).ParamName);
        });
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void Exhausted_GrowsOnceAndLogs()
    {
        OnEveryGpu(gpu =>
        {
            ValidationLog sink = new();
            using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
            ForwardingPools native = new(gpu.Core.Device);
            VulkanFaultInjector faults = new();
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = PersistentPoolsTests.RealLayout(gpu);
            using FramePools pools = new(native, new VulkanCallGate { Faults = faults }, 2, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), PersistentPoolsTests.Small);

            // Two frames on slot 1, each exhausting the first pool on its third set (lavapipe never reports it, so the
            // fault stands in): the first frame adds a pool and logs, the second moves to that pool and does neither.
            for (int frame = 0; frame < 2; frame++)
            {
                AssertSuccess(pools.Reset(1));
                _ = AllocateReal(pools, 1, layout);
                _ = AllocateReal(pools, 1, layout);
                faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
                _ = AllocateReal(pools, 1, layout);
                Assert.Equal((2, 2), (native.Creates, pools.PoolCount(1)));
            }

            Assert.Equal([(LogLevel.Information, "Frame bind groups of slot 1 exhausted their descriptor pools: added pool 2, kept for later frames")], sink.Entries);
            Assert.Equal((0, 6), (pools.PoolCount(0), native.Allocates));
            Assert.True(sets.Destroy(id));
        });
    }

    [Fact]
    [Trait("Category", "Gpu")]
    public void WarmFrames_DoNotAllocate()
    {
        OnEveryGpu(gpu =>
        {
            const int Frames = 1_000;
            const int Failures = 100;
            ForwardingPools native = new(gpu.Core.Device);
            VulkanFaultInjector faults = new();
            VulkanCallGate gate = new() { Faults = faults };
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = PersistentPoolsTests.RealLayout(gpu);
            ValidationLog sink = new() { Record = false };
            using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
            using FramePools pools = new(native, gate, 2, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), PersistentPoolsTests.Small);
            FrameSlots slots = CreateSlots(gpu, 2, gate, pools);
            VkResult[] exhausted = [.. Enumerable.Repeat<VkResult[]>([VkResult.Success, VkResult.ErrorOutOfPoolMemory, VkResult.ErrorOutOfPoolMemory], Failures).SelectMany(round => round)];

            // Warm-up: the same frame as measured, so each slot's chain holds its second pool (the one-time costs: the
            // pools, the chains' native arrays, the first growth's log line and the JIT).
            for (int frame = 0; frame < 4; frame++)
            {
                Assert.True(Frame(slots, pools, faults, frame % 2, layout));
            }

            Assert.Equal(4, native.Creates);
            (long frameBytes, bool ok) = MeasureFrames(slots, pools, faults, layout, Frames);
            AssertSuccess(slots.WaitIdle(_timeout));

            // The failure paths: a non-pool error, the retry's exhaustion in the chain's next pool, a failed reset.
            native.Script(exhausted);
            (long failureBytes, bool failed) = MeasureFailures(slots, pools, faults, layout, Failures);

            // Growth on slot 0, after a set in its first pool: the first exhaustion moves to the second pool, the next three
            // add pools 3 to 5, each logged, the last one past the chain's first array of 4.
            ok &= failed && pools.Reset(0).IsSuccess;
            (long growthBytes, bool grew) = MeasureGrowth(pools, faults, layout, 4);
            ok &= grew;
            Assert.True(ok, "a frame, failure or growth call didn't return what it should");
            Assert.Equal((0L, 0L, 0L), (frameBytes, failureBytes, growthBytes));
            Assert.Equal((7, 5, 5), (native.Creates, sink.Count, pools.PoolCount(0)));
            slots.Dispose();
            Assert.True(sets.Destroy(id));
        });
    }

    // Each adapter's own device, so the layer's report of objects left at vkDestroyDevice reaches the assertion.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Dispose_OwnDevice_LeavesNothingToReport()
    {
        foreach (GpuDevices.Adapter adapter in GpuDevices.Suitable(fixture.Instance))
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            using VulkanDeviceCore core = GpuAllocators.CreateDevice(fixture.Instance, adapter, withoutBudget: false);
            VulkanFaultInjector faults = new();
            VulkanCallGate gate = new() { Faults = faults };
            SetLayoutFactory sets = new(core, gate);
            ulong id = sets.Create(SetLayoutFactoryTests.Layout(SetLayoutFactoryTests.Entries(1))).Value;
            Assert.True(sets.Table.TryGet(id, out SetLayoutFactory.Entry layout));
            TrackingAllocator allocator = new(new HeapAllocator(), "frame pools");
            FramePools pools = new(new PersistentPools.NativePools(core.Device), gate, 2, allocator, default, PersistentPoolsTests.Small);
            _ = AllocateReal(pools, 0, layout.Layout);
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
            _ = AllocateReal(pools, 0, layout.Layout);
            _ = AllocateReal(pools, 1, layout.Layout);
            Assert.Equal((2, 1), (pools.PoolCount(0), pools.PoolCount(1)));
            AssertSuccess(pools.Reset(0));

            pools.Dispose();
            Assert.True(sets.Destroy(id));
            core.Dispose();

            allocator.ThrowIfLeaks();
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{adapter.Candidate.Name}: validation reported something: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }

    [Fact]
    public void Allocate_FirstCall_CreatesAPoolThatCantFreeSets()
    {
        RecordingPools native = new();
        ValidationLog sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
        using FramePools pools = new(native, new VulkanCallGate(), 2, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), Sizes.Default);

        Result<VkDescriptorSet> set = pools.Allocate(1, _layout);

        // No flags (FREE_DESCRIPTOR_SET is 0x1); types UNIFORM_BUFFER 6, STORAGE_BUFFER 7, SAMPLED_IMAGE 2, STORAGE_IMAGE 3,
        // SAMPLER 0 (the Vulkan specification's values).
        (uint flags, int maxSets, nint next, (VkDescriptorType Type, int Count)[] sizes) = Assert.Single(native.Created);
        Assert.Equal((0u, 256, (nint)0), (flags, maxSets, next));
        Assert.Equal([((VkDescriptorType)6, 256), ((VkDescriptorType)7, 256), ((VkDescriptorType)2, 512), ((VkDescriptorType)3, 64), ((VkDescriptorType)0, 256)], sizes);
        Assert.Equal((1, (nint)0, _layout), Assert.Single(native.Allocations));
        Assert.Equal(new VkDescriptorSet(RecordingPools.FirstHandle + 1), set.Value);
        Assert.Equal((0, 1), (pools.PoolCount(0), pools.PoolCount(1)));
        Assert.Empty(sink.Entries);
    }

    // The last of three slots, so a chain indexed by the wrong slot shows, and the log names the slot.
    [Theory]
    [MemberData(nameof(PoolCodes))]
    public void Allocate_ScriptedExhaustion_GrowsOnceAndLogsOnce(VkResult code)
    {
        RecordingPools native = new();
        ValidationLog sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
        using FramePools pools = new(native, new VulkanCallGate(), 3, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(2, _layout));
        native.AllocateResults.Enqueue(code);
        _ = Allocated(pools.Allocate(2, _layout));

        AssertSuccess(pools.Reset(2));
        _ = Allocated(pools.Allocate(2, _layout));
        native.AllocateResults.Enqueue(code);
        _ = Allocated(pools.Allocate(2, _layout));
        _ = Allocated(pools.Allocate(2, _layout));

        nint p1 = RecordingPools.FirstHandle, p2 = p1 + 2;
        Assert.Equal(
            [("create", p1), ("allocate", p1), ("allocate", p1), ("create", p2), ("allocate", p2), ("reset", p1), ("reset", p2), ("allocate", p1), ("allocate", p1), ("allocate", p2), ("allocate", p2)],
            native.Calls);
        Assert.Equal([(LogLevel.Information, "Frame bind groups of slot 2 exhausted their descriptor pools: added pool 2, kept for later frames")], sink.Entries);
        Assert.Equal((0, 0, 2), (pools.PoolCount(0), pools.PoolCount(1), pools.PoolCount(2)));
    }

    // A set no pool can hold: on an empty chain (0), on a chain whose only pool holds a set (1), on a reset chain of two
    // pools (2), and on one whose first pool holds a set after the reset (3). The first call makes at most one pool, the
    // second none, both are OutOfMemory, and the chain stays on its first pool, where a set that fits still goes.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Allocate_SetThatNeverFits_IsOutOfMemoryWithoutGrowthOrMove(int chain)
    {
        RecordingPools native = new();
        ValidationLog sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
        using FramePools pools = new(native, new VulkanCallGate(), 1, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), PersistentPoolsTests.Small);
        if (chain >= 2)
        {
            _ = Allocated(pools.Allocate(0, _layout));
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = Allocated(pools.Allocate(0, _layout));
            AssertSuccess(pools.Reset(0));
        }

        if (chain is 1 or 3)
        {
            _ = Allocated(pools.Allocate(0, _layout));
        }

        int setup = native.Calls.Count, poolsBefore = chain == 0 ? 1 : 2, logged = chain == 0 ? 0 : 1;
        for (int i = chain is 1 or 3 ? 4 : 2; i > 0; i--)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        }

        EngineError never = new(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)VkResult.ErrorOutOfPoolMemory);
        Assert.Equal(never, pools.Allocate(0, _layout).Error);
        Assert.Equal(poolsBefore, pools.PoolCount(0));
        Assert.Equal(never, pools.Allocate(0, _layout).Error);
        Assert.Equal(poolsBefore, pools.PoolCount(0));
        _ = Allocated(pools.Allocate(0, _layout));

        // Pools by creation order, 1 first.
        Dictionary<nint, int> order = [];
        foreach ((string call, nint pool) in native.Calls.Where(c => c.Call == "create"))
        {
            order[pool] = order.Count + 1;
        }

        (string, int)[] expected = chain switch
        {
            0 => [("create", 1), ("allocate", 1), ("allocate", 1), ("allocate", 1)],
            1 => [("allocate", 1), ("create", 2), ("allocate", 2), ("allocate", 1), ("allocate", 2), ("allocate", 1)],
            2 => [("allocate", 1), ("allocate", 1), ("allocate", 1)],
            _ => [("allocate", 1), ("allocate", 2), ("allocate", 1), ("allocate", 2), ("allocate", 1)],
        };
        Assert.Equal(expected, native.Calls.Skip(chain == 0 ? 0 : setup).Select(c => (c.Call, order[c.Pool])));
        Assert.Equal(logged, sink.Entries.Count);
        Assert.Equal(poolsBefore, pools.PoolCount(0));
    }

    // The retry runs in a new pool (the chain had one), or in the chain's existing next pool (after a reset).
    [Theory]
    [MemberData(nameof(RetryPairs))]
    public void Allocate_RetryExhausted_IsOutOfMemoryAfterOneRetry(VkResult first, VkResult retry, bool existingPool)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using FramePools pools = new(native, gate, 1, new HeapAllocator(), default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        if (existingPool)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = Allocated(pools.Allocate(0, _layout));
            AssertSuccess(pools.Reset(0));
            _ = Allocated(pools.Allocate(0, _layout));
        }

        native.Calls.Clear();
        native.AllocateResults.Enqueue(first);
        native.AllocateResults.Enqueue(retry);

        Result<VkDescriptorSet> failed = pools.Allocate(0, _layout);

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)retry), failed.Error);
        Assert.Equal((existingPool ? 0 : 1, 2), (native.CallCount("create"), native.CallCount("allocate")));
        Assert.Equal(2, pools.PoolCount(0));
        Assert.False(gate.IsLost);
    }

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public void Allocate_OtherFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost, bool onRetry)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using FramePools pools = new(native, gate, 1, new HeapAllocator(), default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        if (onRetry)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorFragmentedPool);
        }

        native.AllocateResults.Enqueue(code);

        Assert.Equal(new EngineError(kind, "vkAllocateDescriptorSets failed", (int)code), pools.Allocate(0, _layout).Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((onRetry ? 2 : 1, onRetry ? 3 : 2), (native.CallCount("create"), native.CallCount("allocate")));
    }

    [Theory]
    [InlineData(VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    public void Allocate_PoolCreationFails_ReturnsTheGatesErrorAndLogsNothing(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new();
        ValidationLog sink = new();
        using Logger logger = new(new LoggerOptions { Sinks = [sink], MinimumLevel = LogLevel.Trace });
        VulkanCallGate gate = new();
        using FramePools pools = new(native, gate, 1, new HeapAllocator(), logger.CreateCategory("Graphics.Vulkan"), PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        native.CreateResult = code;

        Assert.Equal(new EngineError(kind, "vkCreateDescriptorPool failed", (int)code), pools.Allocate(0, _layout).Error);
        Assert.Equal((lost, 1), (gate.IsLost, pools.PoolCount(0)));
        Assert.Empty(sink.Entries);

        // The chain stayed on its first pool and still has no second, so the next exhaustion creates it (the third creation
        // call, after the failed one).
        native.CreateResult = VkResult.Success;
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        _ = Allocated(pools.Allocate(0, _layout));
        Assert.Equal((2, 3), (pools.PoolCount(0), native.CallCount("create")));
        Assert.Single(sink.Entries);
    }

    [Fact]
    public void Calls_InjectedFaults_SkipTheCalls()
    {
        RecordingPools native = new();
        VulkanFaultInjector faults = new();
        using FramePools pools = new(native, new VulkanCallGate { Faults = faults }, 1, new HeapAllocator(), default, PersistentPoolsTests.Small);
        faults.FailNth(VulkanCall.CreateDescriptorPool, 1, VkResult.ErrorOutOfHostMemory);
        Assert.Equal(ErrorKind.OutOfMemory, pools.Allocate(0, _layout).Error.Kind);
        _ = Allocated(pools.Allocate(0, _layout));
        faults.FailNth(VulkanCall.ResetDescriptorPool, 1, VkResult.ErrorDeviceLost);
        faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Equal(ErrorKind.Unavailable, pools.Reset(0).Error.Kind);
        Assert.Equal(ErrorKind.OutOfMemory, pools.Allocate(0, _layout).Error.Kind);

        Assert.Equal([("create", RecordingPools.FirstHandle), ("allocate", RecordingPools.FirstHandle)], native.Calls);
    }

    // Slot 1 of 3 has two pools and slot 2 one: a reset touches only its slot's pools, oldest first, and makes the first current.
    [Fact]
    public void Reset_ResetsTheSlotsPoolsOnly()
    {
        RecordingPools native = new();
        using FramePools pools = new(native, new VulkanCallGate(), 3, new HeapAllocator(), default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(1, _layout));
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        _ = Allocated(pools.Allocate(1, _layout));
        _ = Allocated(pools.Allocate(2, _layout));
        List<nint> created = [.. native.Calls.Where(c => c.Call == "create").Select(c => c.Pool)];
        native.Calls.Clear();

        AssertSuccess(pools.Reset(0));
        AssertSuccess(pools.Reset(1));
        _ = Allocated(pools.Allocate(1, _layout));

        Assert.Equal([("reset", created[0]), ("reset", created[1]), ("allocate", created[0])], native.Calls);
    }

    [Theory]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    [InlineData(VkResult.ErrorUnknown, ErrorKind.Native, false)]
    public void Reset_Failure_ReturnsTheGatesErrorAndKeepsTheCurrentPool(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using FramePools pools = new(native, gate, 1, new HeapAllocator(), default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        _ = Allocated(pools.Allocate(0, _layout));
        native.ResetResult = code;
        native.Calls.Clear();

        Assert.Equal(new EngineError(kind, "vkResetDescriptorPool failed", (int)code), pools.Reset(0).Error);
        Assert.Equal(lost, gate.IsLost);
        _ = Allocated(pools.Allocate(0, _layout));

        // The first failed reset stopped the loop, and the second pool is still the current one.
        nint p1 = RecordingPools.FirstHandle, p2 = p1 + 2;
        Assert.Equal([("reset", p1), ("allocate", p2)], native.Calls);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Calls_SlotOutOfRange_Throw(int framesInFlight)
    {
        RecordingPools native = new();
        using FramePools pools = new(native, new VulkanCallGate(), framesInFlight, new HeapAllocator(), default, PersistentPoolsTests.Small);
        Assert.Equal(framesInFlight, pools.Count);
        foreach (int slot in new[] { -1, framesInFlight, int.MinValue })
        {
            Assert.Equal("slot", Assert.Throws<ArgumentOutOfRangeException>(() => pools.Allocate(slot, _layout)).ParamName);
            Assert.Equal("slot", Assert.Throws<ArgumentOutOfRangeException>(() => pools.Reset(slot)).ParamName);
            Assert.Equal("slot", Assert.Throws<ArgumentOutOfRangeException>(() => pools.PoolCount(slot)).ParamName);
        }

        // Every slot in range has a chain of its own.
        for (int slot = 0; slot < framesInFlight; slot++)
        {
            _ = Allocated(pools.Allocate(slot, _layout));
            Assert.Equal(1, pools.PoolCount(slot));
        }

        Assert.Equal(framesInFlight, native.CallCount("create"));
        Assert.DoesNotContain(native.Calls, c => c.Call is not ("create" or "allocate"));
    }

    // A chain grows past its first array of 4 pools and keeps every pool; disposal destroys each once, newest first from
    // the last slot, and frees every array.
    [Fact]
    public void Allocate_ManyGrowths_KeepsEveryPoolAndFreesTheArrays()
    {
        RecordingPools native = new();
        TrackingAllocator allocator = new(new HeapAllocator(), "chains");
        FramePools pools = new(native, new VulkanCallGate(), 2, allocator, default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        _ = Allocated(pools.Allocate(1, _layout));
        for (int i = 1; i < 5; i++)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = Allocated(pools.Allocate(1, _layout));
        }

        _ = Allocated(pools.Allocate(1, _layout));
        Assert.Equal((1, 5), (pools.PoolCount(0), pools.PoolCount(1)));
        Assert.Equal(2, allocator.LiveAllocationCount);
        List<nint> created = [.. native.Calls.Where(c => c.Call == "create").Select(c => c.Pool)];
        native.Calls.Clear();

        pools.Dispose();
        pools.Dispose();

        Assert.Equal(new[] { created[5], created[4], created[3], created[2], created[1], created[0] }.Select(pool => ("destroy", pool)), native.Calls);
        allocator.ThrowIfLeaks();
        Assert.Throws<ObjectDisposedException>(() => pools.Allocate(0, _layout));
        Assert.Throws<ObjectDisposedException>(() => pools.Reset(0));
    }

    [Fact]
    public void Allocate_ArrayCantGrow_ThrowsBeforeCreatingAPool()
    {
        RecordingPools native = new();
        FailingAllocator allocator = new();
        using FramePools pools = new(native, new VulkanCallGate(), 1, allocator, default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        for (int i = 1; i < FramePools.InitialCapacity; i++)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = Allocated(pools.Allocate(0, _layout));
        }

        allocator.Fail = true;
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        Assert.Throws<OutOfMemoryException>(() => pools.Allocate(0, _layout));
        Assert.Equal((4, 4), (pools.PoolCount(0), native.CallCount("create")));

        // The chain stayed on its fourth pool, so the next exhaustion grows it.
        allocator.Fail = false;
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        _ = Allocated(pools.Allocate(0, _layout));
        Assert.Equal((5, 5), (pools.PoolCount(0), native.CallCount("create")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_AfterLoss_DestroysUnlessTimedOutAndFreesTheArrays(bool timedOut)
    {
        RecordingPools native = new();
        TrackingAllocator allocator = new(new HeapAllocator(), "chains");
        VulkanCallGate gate = new();
        FramePools pools = new(native, gate, 2, allocator, default, PersistentPoolsTests.Small);
        _ = Allocated(pools.Allocate(0, _layout));
        _ = Allocated(pools.Allocate(1, _layout));
        native.Calls.Clear();
        gate.MarkLost(timedOut);

        pools.Dispose();

        Assert.Equal(timedOut ? 0 : 2, native.CallCount("destroy"));
        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void Constructor_InvalidArguments_Throw()
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        HeapAllocator heap = new();
        Sizes small = PersistentPoolsTests.Small;
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new FramePools(null!, gate, 1, heap, default, small)).ParamName);
        Assert.Equal("gate", Assert.Throws<ArgumentNullException>(() => new FramePools(native, null!, 1, heap, default, small)).ParamName);
        Assert.Equal("allocator", Assert.Throws<ArgumentNullException>(() => new FramePools(native, gate, 1, null!, default, small)).ParamName);
        Assert.Equal("framesInFlight", Assert.Throws<ArgumentOutOfRangeException>(() => new FramePools(native, gate, 0, heap, default, small)).ParamName);
        Assert.Equal("sizes", Assert.Throws<ArgumentOutOfRangeException>(() => new FramePools(native, gate, 1, heap, default, small with { SampledImages = 0 })).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new FramePools(null!, gate, 1, heap, default)).ParamName);
    }

    private static void AssertSuccess(Result result) => Assert.True(result.IsSuccess, result.ToString());

    private static VkDescriptorSet Allocated(Result<VkDescriptorSet> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        Assert.NotEqual(0, result.Value.VkHandle);
        return result.Value;
    }

    private static nint AllocateReal(FramePools pools, int slot, VkDescriptorSetLayout layout) => Allocated(pools.Allocate(slot, layout)).VkHandle;

    private static FrameSlots CreateSlots(Gpu gpu, int count, VulkanCallGate gate, FramePools pools)
    {
        Result<FrameSlots> created = FrameSlots.Create(gpu.Core, count, new HeapAllocator(), gate, pools);
        Assert.True(created.IsSuccess, $"{gpu.Name}: {created}");
        return created.Value;
    }

    // One warm frame on a slot: wait, open (which resets the slot's pools), one set, then a set after the first pool
    // reports exhaustion, so the chain moves to its second pool, then an empty submit. Returns whether every call succeeded.
    private static bool Frame(FrameSlots slots, FramePools pools, VulkanFaultInjector faults, int slot, VkDescriptorSetLayout layout)
    {
        bool ok = slots.Wait(slot, _timeout).IsSuccess;
        ok &= slots.Begin(slot).IsSuccess;
        ok &= pools.Allocate(slot, layout).IsSuccess;
        faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
        ok &= pools.Allocate(slot, layout).IsSuccess;
        ok &= slots.BeginRecording(slot).IsSuccess;
        ok &= slots.Submit(slot, [], []).IsSuccess;
        return ok;
    }

    // Runs warm frames on alternating slots; returns the managed bytes they allocated and whether every call succeeded.
    private static (long Bytes, bool Ok) MeasureFrames(FrameSlots slots, FramePools pools, VulkanFaultInjector faults, VkDescriptorSetLayout layout, int frames)
    {
        bool ok = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < frames; frame++)
        {
            ok &= Frame(slots, pools, faults, frame % 2, layout);
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before, ok);
    }

    // Runs the failure paths on slot 1, the retry's exhaustion scripted by the caller; returns the bytes and whether each failed as it should.
    private static (long Bytes, bool Ok) MeasureFailures(FrameSlots slots, FramePools pools, VulkanFaultInjector faults, VkDescriptorSetLayout layout, int rounds)
    {
        bool ok = true;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < rounds; i++)
        {
            ok &= pools.Reset(1).IsSuccess;
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfHostMemory);
            ok &= pools.Allocate(1, layout).Error.Kind == ErrorKind.OutOfMemory;
            ok &= pools.Allocate(1, layout).IsSuccess;
            ok &= pools.Allocate(1, layout).Error.Message == PersistentPools.Exhausted;
            faults.FailNth(VulkanCall.ResetDescriptorPool, 1, VkResult.ErrorOutOfHostMemory);
            ok &= slots.Begin(1).IsFailure;
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before, ok);
    }

    // Allocates on slot 0 after an injected exhaustion each time; returns the bytes and whether every allocation succeeded.
    private static (long Bytes, bool Ok) MeasureGrowth(FramePools pools, VulkanFaultInjector faults, VkDescriptorSetLayout layout, int count)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool ok = pools.Allocate(0, layout).IsSuccess;
        for (int i = 0; i < count; i++)
        {
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
            ok &= pools.Allocate(0, layout).IsSuccess;
        }

        return (GC.GetAllocatedBytesForCurrentThread() - before, ok);
    }

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<Gpu> body)
    {
        foreach (Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}");
        }
    }

    // Fails on demand the way INativeAllocator documents for exhausted memory: while Fail is set it asks the heap for a
    // block it can't satisfy, so the runtime throws OutOfMemoryException.
    private sealed class FailingAllocator : INativeAllocator
    {
        private readonly HeapAllocator _heap = new();

        public bool Fail { get; set; }

        public void* Allocate(nuint byteCount, nuint alignment, [CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0) =>
            _heap.Allocate(Fail ? nuint.MaxValue / 2 : byteCount, alignment, callerFile, callerLine);

        public void Free(void* memory) => _heap.Free(memory);
    }
}
