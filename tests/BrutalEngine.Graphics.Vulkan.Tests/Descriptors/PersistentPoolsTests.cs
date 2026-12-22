using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Devices;
using BrutalEngine.Graphics.Vulkan.Tests.Memory;
using BrutalEngine.Graphics.Vulkan.Tests.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;
using Xunit;
using PooledSet = BrutalEngine.Graphics.Vulkan.Descriptors.PersistentPools.PooledSet;
using Sizes = BrutalEngine.Graphics.Vulkan.Descriptors.PersistentPools.Sizes;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// The persistent descriptor pools (docs/design/graphics-vulkan.md section 8): every rule over a scripted single device
/// (exact native calls on every host), and on every suitable real adapter of one shared validated instance growth, the
/// retry's failure through the fault injector, and on each adapter's own device that freeing and destroying leave nothing
/// for the layer to report.
/// </summary>
public sealed class PersistentPoolsTests(GpuResourceFixture fixture) : IClassFixture<GpuResourceFixture>
{
    private static readonly VkDescriptorSetLayout _layout = new(0x4242);

    public static TheoryData<VkResult> PoolCodes => new() { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorFragmentedPool };

    public static TheoryData<VkResult, VkResult> PoolCodePairs => new()
    {
        { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorOutOfPoolMemory },
        { VkResult.ErrorOutOfPoolMemory, VkResult.ErrorFragmentedPool },
        { VkResult.ErrorFragmentedPool, VkResult.ErrorOutOfPoolMemory },
        { VkResult.ErrorFragmentedPool, VkResult.ErrorFragmentedPool },
    };

    // A code that isn't a pool code, the kind the gate gives it, and whether the gate is marked lost.
    public static TheoryData<VkResult, ErrorKind, bool> OtherFailures => new()
    {
        { VkResult.ErrorOutOfHostMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false },
        { VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true },
        { VkResult.ErrorFragmentation, ErrorKind.Native, false },
        { VkResult.ErrorUnknown, ErrorKind.Native, false },
    };

    [Fact]
    [Trait("Category", "Gpu")]
    public void Allocate_Exhausted_AddsPoolAndRetries()
    {
        OnEveryGpu(gpu =>
        {
            VulkanFaultInjector faults = new();
            VulkanCallGate gate = new() { Faults = faults };
            ForwardingPools native = new(gpu.Core.Device);
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = RealLayout(gpu);
            using PersistentPools pools = new(native, gate, Small);
            PooledSet first = AssertAllocated(pools.Allocate(layout));

            // The newest pool reports it is full (lavapipe never does, so the fault stands in): a pool is added and the
            // retry, a real allocation, succeeds there.
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
            PooledSet second = AssertAllocated(pools.Allocate(layout));

            Assert.Equal((2, 2), (pools.PoolCount, native.Creates));
            Assert.NotEqual(first.Pool, second.Pool);
            Assert.Equal(2, native.Allocates);
            PooledSet third = AssertAllocated(pools.Allocate(layout));
            Assert.Equal(second.Pool, third.Pool);
            foreach (PooledSet set in new[] { first, second, third })
            {
                Assert.True(pools.Free(set).IsSuccess);
            }

            Assert.Equal(3, native.Frees);
            Assert.False(gate.IsLost);
            Assert.True(sets.Destroy(id));
        });
    }

    [Theory]
    [Trait("Category", "Gpu")]
    [MemberData(nameof(PoolCodes))]
    public void Allocate_RetryFails_IsOutOfMemory(VkResult code)
    {
        OnEveryGpu(gpu =>
        {
            VulkanFaultInjector faults = new();
            VulkanCallGate gate = new() { Faults = faults };
            ForwardingPools native = new(gpu.Core.Device);
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = RealLayout(gpu);
            using PersistentPools pools = new(native, gate, Small);
            PooledSet first = AssertAllocated(pools.Allocate(layout));

            // The first attempt fails, the pool is really created, and the fault armed then fails the retry.
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
            native.OnCreate = () => faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, code);
            Result<PooledSet> failed = pools.Allocate(layout);
            native.OnCreate = null;

            Assert.Equal(new EngineError(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)code), failed.Error);
            Assert.Equal((2, 2, 1), (pools.PoolCount, native.Creates, native.Allocates));
            Assert.False(gate.IsLost);

            // The added pool stays the newest, and a later allocation succeeds in it with no other pool.
            PooledSet later = AssertAllocated(pools.Allocate(layout));
            Assert.NotEqual(first.Pool, later.Pool);
            Assert.Equal((2, 2), (pools.PoolCount, native.Allocates));
            Assert.True(pools.Free(first).IsSuccess && pools.Free(later).IsSuccess);
            Assert.True(sets.Destroy(id));
        });
    }

    // Each adapter's own device, so the layer's report of objects left at vkDestroyDevice reaches the assertion.
    [Fact]
    [Trait("Category", "Gpu")]
    public void FreeAndDispose_OwnDevice_LeaveNothingToReport()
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
            PersistentPools pools = new(new PersistentPools.NativePools(core.Device), gate, Small);
            List<PooledSet> allocated = [AssertAllocated(pools.Allocate(layout.Layout))];
            faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorFragmentedPool);
            allocated.Add(AssertAllocated(pools.Allocate(layout.Layout)));
            allocated.Add(AssertAllocated(pools.Allocate(layout.Layout)));
            Assert.Equal(2, pools.PoolCount);

            // One set freed, two left for the pools' destruction to free.
            Assert.True(pools.Free(allocated[1]).IsSuccess);
            pools.Dispose();
            Assert.True(sets.Destroy(id));
            core.Dispose();

            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{adapter.Candidate.Name}: {Reported(counts)}");
        }
    }

    // A real free, then the same set freed again with the raw call: only a set the pools really freed makes the layer
    // report the second free (lavapipe accepts a skipped free silently, so the scripted rows can't see one).
    [Fact]
    [Trait("Category", "Gpu")]
    public void Free_ThenFreedAgainRaw_IsReportedAsAnInvalidFree()
    {
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            (SetLayoutFactory sets, ulong id, VkDescriptorSetLayout layout) = RealLayout(gpu);
            using PersistentPools pools = new(gpu.Core, gpu.Gate);
            PooledSet kept = AssertAllocated(pools.Allocate(layout));
            PooledSet freed = AssertAllocated(pools.Allocate(layout));
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            int entries = fixture.Sink.Entries.Count;

            Assert.True(pools.Free(freed).IsSuccess);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {Reported(counts)}");
            Assert.Equal(VkResult.Success, FreeRaw(gpu.Core.Device, freed));

            Assert.True(fixture.Instance.ValidationErrors > counts.Errors, $"{gpu.Name}: the second free wasn't reported, so the first didn't free the set");
            Assert.Contains(fixture.Sink.Entries.Skip(entries), e => e.Message.Contains("vkFreeDescriptorSets", StringComparison.Ordinal));
            Assert.True(pools.Free(kept).IsSuccess);
            Assert.True(sets.Destroy(id));
        }
    }

    // A set no pool can hold: on an empty chain, on a chain whose newest pool has a live set, and on one whose only set
    // was freed. The first call makes at most one pool, every later call none, and a set that fits still allocates.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Allocate_SetThatNeverFits_IsOutOfMemoryWithoutGrowth(int chain)
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Small);
        if (chain > 0)
        {
            PooledSet first = AssertAllocated(pools.Allocate(_layout));
            Assert.True(chain == 1 || pools.Free(first).IsSuccess);
        }

        native.Calls.Clear();
        EngineError never = new(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)VkResult.ErrorOutOfPoolMemory);
        for (int i = chain == 1 ? 3 : 2; i > 0; i--)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        }

        Assert.Equal(never, pools.Allocate(_layout).Error);
        int poolsAfterFirst = pools.PoolCount;
        Assert.Equal(never, pools.Allocate(_layout).Error);
        PooledSet fits = AssertAllocated(pools.Allocate(_layout));

        // The newest pool after the first call is where every later attempt runs.
        nint p1 = RecordingPools.FirstHandle, p2 = p1 + 2;
        (string, nint)[] expected = chain switch
        {
            0 => [("create", p1), ("allocate", p1), ("allocate", p1), ("allocate", p1)],
            1 => [("allocate", p1), ("create", p2), ("allocate", p2), ("allocate", p2), ("allocate", p2)],
            _ => [("allocate", p1), ("allocate", p1), ("allocate", p1)],
        };
        Assert.Equal(expected, native.Calls);
        Assert.Equal((chain == 1 ? 2 : 1, poolsAfterFirst), (pools.PoolCount, pools.PoolCount));
        Assert.Equal(expected[^1].Item2, fits.Pool.VkHandle);
    }

    [Fact]
    public void Allocate_FirstCall_CreatesOnePoolOfTheDocumentedSize()
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Sizes.Default);

        PooledSet set = AssertAllocated(pools.Allocate(_layout));

        // VK_DESCRIPTOR_POOL_CREATE_FREE_DESCRIPTOR_SET_BIT is 0x1; types UNIFORM_BUFFER 6, STORAGE_BUFFER 7,
        // SAMPLED_IMAGE 2, STORAGE_IMAGE 3, SAMPLER 0 (the Vulkan specification's values).
        (uint flags, int maxSets, nint next, (VkDescriptorType Type, int Count)[] sizes) = Assert.Single(native.Created);
        Assert.Equal((0x1u, 256, (nint)0), (flags, maxSets, next));
        Assert.Equal([((VkDescriptorType)6, 256), ((VkDescriptorType)7, 256), ((VkDescriptorType)2, 512), ((VkDescriptorType)3, 64), ((VkDescriptorType)0, 256)], sizes);
        Assert.Equal((1, (nint)0, _layout), Assert.Single(native.Allocations));
        Assert.Equal([("create", RecordingPools.FirstHandle), ("allocate", RecordingPools.FirstHandle)], native.Calls);
        Assert.Equal(new PooledSet(new VkDescriptorPool(RecordingPools.FirstHandle), new VkDescriptorSet(RecordingPools.FirstHandle + 1)), set);
        Assert.Equal(1, pools.PoolCount);
    }

    [Fact]
    public void Sizes_Default_IsTheNotesSize() =>
        Assert.Equal(new Sizes(MaxSets: 256, UniformBuffers: 256, StorageBuffers: 256, SampledImages: 512, StorageImages: 64, Samplers: 256), Sizes.Default);

    [Theory]
    [MemberData(nameof(PoolCodes))]
    public void Allocate_ScriptedExhaustion_AddsPoolAndRetriesThere(VkResult code)
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Small);
        PooledSet first = AssertAllocated(pools.Allocate(_layout));
        native.AllocateResults.Enqueue(code);

        PooledSet second = AssertAllocated(pools.Allocate(_layout));
        PooledSet third = AssertAllocated(pools.Allocate(_layout));

        nint p1 = RecordingPools.FirstHandle, p2 = p1 + 2;
        Assert.Equal([("create", p1), ("allocate", p1), ("allocate", p1), ("create", p2), ("allocate", p2), ("allocate", p2)], native.Calls);
        Assert.Equal((p1, p2, p2), (first.Pool.VkHandle, second.Pool.VkHandle, third.Pool.VkHandle));
        Assert.Equal(2, native.Created.Count(c => c.Flags == 0x1u && c.MaxSets == Small.MaxSets));
        Assert.Equal(2, pools.PoolCount);
    }

    // The chain grows past its first array of 4, and every pool survives the copy: each is destroyed once, newest first.
    [Fact]
    public void Allocate_ManyGrowths_KeepsEveryPool()
    {
        RecordingPools native = new();
        PersistentPools pools = new(native, new VulkanCallGate(), Small);
        _ = AssertAllocated(pools.Allocate(_layout));
        for (int i = 1; i < 6; i++)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = AssertAllocated(pools.Allocate(_layout));
        }

        Assert.Equal(6, pools.PoolCount);
        List<nint> created = [.. native.Calls.Where(c => c.Call == "create").Select(c => c.Pool)];
        native.Calls.Clear();

        pools.Dispose();

        Assert.Equal(Enumerable.Reverse(created).Select(pool => ("destroy", pool)), native.Calls);
    }

    [Theory]
    [MemberData(nameof(PoolCodePairs))]
    public void Allocate_RetryExhausted_IsOutOfMemoryAfterOneRetry(VkResult first, VkResult retry)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using PersistentPools pools = new(native, gate, Small);
        _ = AssertAllocated(pools.Allocate(_layout));
        native.AllocateResults.Enqueue(first);
        native.AllocateResults.Enqueue(retry);

        Result<PooledSet> failed = pools.Allocate(_layout);

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)retry), failed.Error);
        Assert.Equal((2, 3), (native.CallCount("create"), native.CallCount("allocate")));
        Assert.False(gate.IsLost);
    }

    // The chain's first allocation already ran in a new pool, so a pool code there is the retry's failure.
    [Theory]
    [MemberData(nameof(PoolCodes))]
    public void Allocate_EmptyChainExhausted_IsOutOfMemoryWithOnePool(VkResult code)
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Small);
        native.AllocateResults.Enqueue(code);

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)code), pools.Allocate(_layout).Error);
        Assert.Equal((1, 1, 1), (native.CallCount("create"), native.CallCount("allocate"), pools.PoolCount));
    }

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public void Allocate_OtherFailure_ReturnsTheGatesErrorWithoutAPool(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using PersistentPools pools = new(native, gate, Small);
        _ = AssertAllocated(pools.Allocate(_layout));
        native.AllocateResults.Enqueue(code);

        Result<PooledSet> failed = pools.Allocate(_layout);

        Assert.Equal(new EngineError(kind, "vkAllocateDescriptorSets failed", (int)code), failed.Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 2, 1), (native.CallCount("create"), native.CallCount("allocate"), pools.PoolCount));
    }

    [Theory]
    [MemberData(nameof(OtherFailures))]
    public void Allocate_OtherFailureOnTheRetry_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using PersistentPools pools = new(native, gate, Small);
        native.AllocateResults.Enqueue(code);

        Assert.Equal(new EngineError(kind, "vkAllocateDescriptorSets failed", (int)code), pools.Allocate(_layout).Error);
        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 1), (native.CallCount("create"), native.CallCount("allocate")));
    }

    [Theory]
    [InlineData(VkResult.ErrorOutOfDeviceMemory, ErrorKind.OutOfMemory, false)]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    [InlineData(VkResult.ErrorFragmentation, ErrorKind.Native, false)]
    public void Allocate_PoolCreationFails_ReturnsTheGatesErrorAndAddsNothing(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        using PersistentPools pools = new(native, gate, Small);
        PooledSet first = AssertAllocated(pools.Allocate(_layout));
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        native.CreateResult = code;

        Assert.Equal(new EngineError(kind, "vkCreateDescriptorPool failed", (int)code), pools.Allocate(_layout).Error);

        Assert.Equal(lost, gate.IsLost);
        Assert.Equal((1, 2), (pools.PoolCount, native.CallCount("allocate")));

        // Nothing was added, so the next exhaustion creates the second pool.
        native.CreateResult = VkResult.Success;
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        Assert.NotEqual(first.Pool, AssertAllocated(pools.Allocate(_layout)).Pool);
        Assert.Equal(2, pools.PoolCount);
    }

    // Occurrence 1 of each call is injected: no native call runs for it.
    [Fact]
    public void Allocate_InjectedFaults_SkipTheCalls()
    {
        RecordingPools native = new();
        VulkanFaultInjector faults = new();
        using PersistentPools pools = new(native, new VulkanCallGate { Faults = faults }, Small);
        faults.FailNth(VulkanCall.CreateDescriptorPool, 1, VkResult.ErrorOutOfHostMemory);

        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, "vkCreateDescriptorPool failed", (int)VkResult.ErrorOutOfHostMemory), pools.Allocate(_layout).Error);
        Assert.Empty(native.Calls);

        faults.FailNth(VulkanCall.AllocateDescriptorSets, 1, VkResult.ErrorOutOfPoolMemory);
        Assert.Equal(new EngineError(ErrorKind.OutOfMemory, PersistentPools.Exhausted, (int)VkResult.ErrorOutOfPoolMemory), pools.Allocate(_layout).Error);
        Assert.Equal([("create", RecordingPools.FirstHandle)], native.Calls);
    }

    // Two pools, so each set must name its own pool, not the first or the newest.
    [Fact]
    public void Free_ReturnsEachSetToItsOwnPool()
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Small);
        PooledSet older = AssertAllocated(pools.Allocate(_layout));
        native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
        PooledSet newer = AssertAllocated(pools.Allocate(_layout));
        native.Calls.Clear();

        Assert.True(pools.Free(older).IsSuccess);
        Assert.True(pools.Free(newer).IsSuccess);

        Assert.Equal([("free", older.Pool.VkHandle), ("free", newer.Pool.VkHandle)], native.Calls);
        Assert.Equal([(1, older.Set), (1, newer.Set)], native.Freed);
    }

    [Theory]
    [InlineData(VkResult.ErrorDeviceLost, ErrorKind.Unavailable, true)]
    [InlineData(VkResult.ErrorUnknown, ErrorKind.Native, false)]
    public void Free_NativeFailure_ReturnsTheGatesError(VkResult code, ErrorKind kind, bool lost)
    {
        RecordingPools native = new() { FreeResult = code };
        VulkanCallGate gate = new();
        using PersistentPools pools = new(native, gate, Small);
        PooledSet set = AssertAllocated(pools.Allocate(_layout));

        Assert.Equal(new EngineError(kind, "vkFreeDescriptorSets failed", (int)code), pools.Free(set).Error);
        Assert.Equal(lost, gate.IsLost);
    }

    [Fact]
    public void Free_InjectedFault_SkipsTheCall()
    {
        RecordingPools native = new();
        VulkanFaultInjector faults = new();
        using PersistentPools pools = new(native, new VulkanCallGate { Faults = faults }, Small);
        PooledSet set = AssertAllocated(pools.Allocate(_layout));
        faults.FailNth(VulkanCall.FreeDescriptorSets, 1, VkResult.ErrorDeviceLost);

        Assert.Equal(ErrorKind.Unavailable, pools.Free(set).Error.Kind);
        Assert.Empty(native.Freed);
    }

    // A pool that isn't in the chain (another chain's, or none), on an empty chain and on one with two pools.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(0, 0x9999)]
    [InlineData(2, 0)]
    [InlineData(2, 0x9999)]
    public void Free_PoolNotInTheChain_ThrowsBeforeAnyCall(int poolCount, nint pool)
    {
        RecordingPools native = new();
        using PersistentPools pools = new(native, new VulkanCallGate(), Small);
        for (int i = 0; i < poolCount; i++)
        {
            if (i > 0)
            {
                native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            }

            _ = AssertAllocated(pools.Allocate(_layout));
        }

        Assert.Equal(poolCount, pools.PoolCount);
        Assert.Equal("set", Assert.Throws<ArgumentException>(() => pools.Free(new PooledSet(new VkDescriptorPool(pool), new VkDescriptorSet(0x1234)))).ParamName);
        Assert.Empty(native.Freed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Dispose_DestroysEveryPoolNewestFirstOnce(bool lost, bool timedOut)
    {
        RecordingPools native = new();
        VulkanCallGate gate = new();
        PersistentPools pools = new(native, gate, Small);
        _ = AssertAllocated(pools.Allocate(_layout));
        for (int i = 1; i < 3; i++)
        {
            native.AllocateResults.Enqueue(VkResult.ErrorOutOfPoolMemory);
            _ = AssertAllocated(pools.Allocate(_layout));
        }

        List<nint> created = [.. native.Calls.Where(c => c.Call == "create").Select(c => c.Pool)];
        Assert.Equal(3, created.Count);
        native.Calls.Clear();
        if (lost)
        {
            gate.MarkLost(timedOut);
        }

        pools.Dispose();
        pools.Dispose();

        // After a reported loss destroying stays valid; after a timeout loss the pools are leaked on purpose.
        Assert.Equal(timedOut ? [] : [("destroy", created[2]), ("destroy", created[1]), ("destroy", created[0])], native.Calls);
        Assert.Throws<ObjectDisposedException>(() => pools.Allocate(_layout));
        Assert.Throws<ObjectDisposedException>(() => pools.Free(new PooledSet(new VkDescriptorPool(created[0]), default)));
    }

    [Theory]
    [InlineData(0, 1, 1, 1, 1, 1)]
    [InlineData(1, 0, 1, 1, 1, 1)]
    [InlineData(1, 1, 0, 1, 1, 1)]
    [InlineData(1, 1, 1, 0, 1, 1)]
    [InlineData(1, 1, 1, 1, 0, 1)]
    [InlineData(1, 1, 1, 1, 1, 0)]
    [InlineData(1, 1, 1, 1, 1, -1)]
    [InlineData(int.MinValue, 1, 1, 1, 1, 1)]
    public void Constructor_CountBelowOne_Throws(int sets, int uniforms, int storage, int sampled, int images, int samplers)
    {
        Sizes sizes = new(sets, uniforms, storage, sampled, images, samplers);

        Assert.Equal("sizes", Assert.Throws<ArgumentOutOfRangeException>(() => new PersistentPools(new RecordingPools(), new VulkanCallGate(), sizes)).ParamName);
        Assert.Equal(new Sizes(1, 1, 1, 1, 1, 1), new Sizes(1, 1, 1, 1, 1, 1).Validated());
    }

    [Fact]
    public void Constructor_NullArguments_Throw()
    {
        Assert.Equal("native", Assert.Throws<ArgumentNullException>(() => new PersistentPools(null!, new VulkanCallGate(), Small)).ParamName);
        Assert.Equal("gate", Assert.Throws<ArgumentNullException>(() => new PersistentPools(new RecordingPools(), null!, Small)).ParamName);
        Assert.Equal("core", Assert.Throws<ArgumentNullException>(() => new PersistentPools(null!, new VulkanCallGate())).ParamName);
    }

    // Two sets per pool, so tests reach growth quickly.
    internal static Sizes Small => new(2, 2, 2, 2, 2, 2);

    internal static PooledSet AssertAllocated(Result<PooledSet> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        Assert.NotEqual(0, result.Value.Pool.VkHandle);
        Assert.NotEqual(0, result.Value.Set.VkHandle);
        return result.Value;
    }

    // A real one-binding layout on the shared device; the row destroys it through the returned factory.
    internal static (SetLayoutFactory Sets, ulong Id, VkDescriptorSetLayout Layout) RealLayout(GpuResourceFixture.Gpu gpu)
    {
        SetLayoutFactory sets = new(gpu.Core, gpu.Gate);
        ulong id = sets.Create(SetLayoutFactoryTests.Layout(SetLayoutFactoryTests.Entries(1))).Value;
        Assert.True(sets.Table.TryGet(id, out SetLayoutFactory.Entry entry));
        return (sets, id, entry.Layout);
    }

    // vkFreeDescriptorSets on the device's raw table, outside the pools.
    private static unsafe VkResult FreeRaw(Device device, PooledSet set)
    {
        // Sound: the handle is a stack local that outlives the call.
        VkDescriptorSet handle = set.Set;
        return device.PInvoke.vkFreeDescriptorSets.Invoke(device.Handle, set.Pool, 1, &handle);
    }

    private string Reported((long Errors, long Warnings) counts) =>
        $"validation reported {fixture.Instance.ValidationErrors - counts.Errors} errors, {fixture.Instance.ValidationWarnings - counts.Warnings} warnings: {string.Join(" | ", fixture.Sink.Entries.TakeLast(3))}";

    // Runs a row on every suitable adapter, checking the instance's validation counts didn't change.
    private void OnEveryGpu(Action<GpuResourceFixture.Gpu> body)
    {
        foreach (GpuResourceFixture.Gpu gpu in fixture.Gpus)
        {
            (long Errors, long Warnings) counts = (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings);
            body(gpu);
            Assert.True(counts == (fixture.Instance.ValidationErrors, fixture.Instance.ValidationWarnings), $"{gpu.Name}: {Reported(counts)}");
        }
    }
}
