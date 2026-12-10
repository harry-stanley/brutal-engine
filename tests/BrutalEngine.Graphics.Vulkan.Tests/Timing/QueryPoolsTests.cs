using System;
using System.Linq;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Tests.Recording;
using BrutalEngine.Graphics.Vulkan.Timing;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// The slots' timestamp query pools (docs/design/graphics-vulkan.md section 11, "Pools" and "Reads, never waiting"):
/// over a scripted seam, creation, growth by doubling, the reset range, the read's exact arguments and mask, and every
/// false return; on every real adapter with timestamps, a 300-query plan that grows each slot's pool once and then
/// runs frames that create nothing and allocate nothing.
/// </summary>
public sealed class QueryPoolsTests(TimingFixture fixture) : IClassFixture<TimingFixture>
{
    private const int PassesFor300Queries = 150;
    private static readonly VkCommandBuffer _commands = new(0x7300);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Create_EachSlot_OneTimestampPoolOfInitialCapacity(int slots)
    {
        ScriptedQueries native = new();

        using QueryPools pools = Created(native, new VulkanCallGate(), slots, 64);

        Assert.Equal(slots, pools.Count);
        Assert.Equal(Enumerable.Repeat((VkQueryType.Timestamp, QueryPools.InitialCapacity), slots), native.Created.Select(c => (c.Type, c.Count)));
        for (int slot = 0; slot < slots; slot++)
        {
            Assert.Equal((QueryPools.InitialCapacity, native.Created[slot].Pool), (pools.Capacity(slot), pools.Pool(slot)));
        }

        Assert.Equal(slots, pools.PoolsCreated);
        Assert.Equal(256, QueryPools.InitialCapacity);
    }

    // The second creation fails: the first pool is destroyed, and the error is the creation's.
    [Fact]
    public void Create_SecondPoolFails_DestroysTheFirst()
    {
        ScriptedQueries native = new();
        VulkanCallGate gate = new() { Faults = new VulkanFaultInjector() };
        gate.Faults.FailNth(VulkanCall.CreateQueryPool, 2, VkResult.ErrorOutOfDeviceMemory);

        Result<QueryPools> created = QueryPools.Create(native, gate, 3, 64);

        Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfDeviceMemory), (created.Error.Kind, created.Error.NativeCode));
        Assert.Equal([native.Created[0].Pool], native.Destroyed);
        Assert.Single(native.Created);
    }

    [Theory]
    [InlineData(0, 64, "slots")]
    [InlineData(4, 64, "slots")]
    [InlineData(2, 0, "validBits")]
    [InlineData(2, 65, "validBits")]
    public void Create_OutOfRange_ThrowsBeforeCreating(int slots, int bits, string parameter)
    {
        ScriptedQueries native = new();

        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => QueryPools.Create(native, new VulkanCallGate(), slots, bits)).ParamName);
        Assert.Empty(native.Created);
    }

    // Exactly the capacity fits: nothing is created or destroyed, and the reset covers exactly the queries used.
    [Fact]
    public void Prepare_ExactlyTheCapacity_DoesNotGrow()
    {
        ScriptedQueries native = new();
        using QueryPools pools = Created(native, new VulkanCallGate(), 2, 64);
        VkQueryPool pool = pools.Pool(1);

        Assert.True(pools.Prepare(1, QueryPools.InitialCapacity).IsSuccess);
        pools.RecordReset(_commands, 1);

        Assert.Equal((2, QueryPools.InitialCapacity, pool), (native.Created.Count, pools.Capacity(1), pools.Pool(1)));
        Assert.Empty(native.Destroyed);
        Assert.Equal([(_commands, pool, 0, QueryPools.InitialCapacity)], native.Resets);
    }

    // One past the capacity: the slot's pool is replaced by one twice as large, the old one destroyed, the other slots
    // untouched.
    [Fact]
    public void Prepare_OnePastTheCapacity_ReplacesThePoolWithOneTwiceAsLarge()
    {
        ScriptedQueries native = new();
        using QueryPools pools = Created(native, new VulkanCallGate(), 3, 64);
        VkQueryPool old = pools.Pool(1);

        Assert.True(pools.Prepare(1, QueryPools.InitialCapacity + 1).IsSuccess);
        pools.RecordReset(_commands, 1);

        Assert.Equal((VkQueryType.Timestamp, 512), (native.Created[3].Type, native.Created[3].Count));
        Assert.Equal((512, native.Created[3].Pool), (pools.Capacity(1), pools.Pool(1)));
        Assert.Equal([old], native.Destroyed);
        Assert.Equal((256, native.Created[0].Pool, 256, native.Created[2].Pool), (pools.Capacity(0), pools.Pool(0), pools.Capacity(2), pools.Pool(2)));
        Assert.Equal([(_commands, native.Created[3].Pool, 0, 257)], native.Resets);
    }

    // Far past the capacity: doubled until it fits, with one creation; the next frame of that size creates nothing.
    [Fact]
    public void Prepare_FarPastTheCapacity_DoublesUntilItFitsWithOneCreation()
    {
        ScriptedQueries native = new();
        using QueryPools pools = Created(native, new VulkanCallGate(), 1, 64);

        Assert.True(pools.Prepare(0, 1025).IsSuccess);
        Assert.True(pools.Prepare(0, 2048).IsSuccess);

        Assert.Equal([256, 2048], native.Created.Select(c => c.Count));
        Assert.Equal((2048, 2), (pools.Capacity(0), pools.PoolsCreated));
    }

    // A failed growth keeps the old pool, destroys nothing, and forgets the slot's last frame.
    [Fact]
    public void Prepare_GrowthFails_KeepsTheOldPoolAndForgetsTheLastFrame()
    {
        ScriptedQueries native = new() { Results = [10, 20] };
        VulkanCallGate gate = new() { Faults = new VulkanFaultInjector() };
        using QueryPools pools = Created(native, gate, 1, 64);
        VkQueryPool pool = pools.Pool(0);
        Submit(pools, 0, 2);
        gate.Faults.FailNth(VulkanCall.CreateQueryPool, 1, VkResult.ErrorOutOfHostMemory);

        Result prepared = pools.Prepare(0, 300);

        Assert.Equal((ErrorKind.OutOfMemory, (int)VkResult.ErrorOutOfHostMemory), (prepared.Error.Kind, prepared.Error.NativeCode));
        Assert.Equal((256, pool, 1), (pools.Capacity(0), pools.Pool(0), pools.PoolsCreated));
        Assert.Empty(native.Destroyed);
        Assert.False(pools.TryRead(0, new ulong[2]));
        Assert.Empty(native.Reads);
    }

    // A pool that grew past many times its first size in one cycle keeps every query usable: the reset covers them all
    // and a read returns each.
    [Fact]
    public void Prepare_ThenRead_EveryQueryOfAGrownPool()
    {
        ulong[] results = [.. Enumerable.Range(0, 1000).Select(i => (ulong)i * 3)];
        ScriptedQueries native = new() { Results = results };
        using QueryPools pools = Created(native, new VulkanCallGate(), 2, 64);
        Submit(pools, 1, 1000);
        ulong[] ticks = new ulong[1000];

        Assert.True(pools.TryRead(1, ticks));

        Assert.Equal(results, ticks);
        Assert.Equal((native.Created[2].Pool, 0, 1000), (native.Resets[0].Pool, native.Resets[0].First, native.Resets[0].Count));
        Assert.Equal(new ScriptedQueries.Read(native.Created[2].Pool, 0, 1000, 8000, 8, VkQueryResultFlags._64Bit), native.Reads[0]);
    }

    [Fact]
    public void RecordReset_NoQueries_RecordsNothing()
    {
        ScriptedQueries native = new();
        using QueryPools pools = Created(native, new VulkanCallGate(), 1, 64);

        Assert.True(pools.Prepare(0, 0).IsSuccess);
        pools.RecordReset(_commands, 0);

        Assert.Empty(native.Resets);
    }

    // The read passes 64_BIT and nothing else (no WAIT), from query 0, 8 bytes apart, and masks each tick to the valid
    // bits; the high bits above 36 are garbage the read must drop.
    [Fact]
    public void TryRead_Written_ReadsWithoutWaitAndMasks()
    {
        ScriptedQueries native = new() { Results = [0xABC0_0000_0000_0005UL, 0xFFFF_FFF0_0000_0009UL, 0x0000_000F_FFFF_FFFFUL] };
        using QueryPools pools = Created(native, new VulkanCallGate(), 2, 36);
        Submit(pools, 1, 3);
        ulong[] ticks = new ulong[3];

        Assert.True(pools.TryRead(1, ticks));

        Assert.Equal([0x5UL, 0x9UL, 0xF_FFFF_FFFFUL], ticks);
        Assert.Equal([new ScriptedQueries.Read(native.Created[1].Pool, 0, 3, 24, 8, VkQueryResultFlags._64Bit)], native.Reads);
    }

    // Reading fewer queries than the frame wrote reads exactly that many.
    [Fact]
    public void TryRead_FewerThanWritten_ReadsThatMany()
    {
        ScriptedQueries native = new() { Results = [1, 2, 3, 4] };
        using QueryPools pools = Created(native, new VulkanCallGate(), 1, 64);
        Submit(pools, 0, 4);
        ulong[] ticks = new ulong[2];

        Assert.True(pools.TryRead(0, ticks));

        Assert.Equal([1UL, 2], ticks);
        Assert.Equal((2, (nuint)16), (native.Reads[0].Count, native.Reads[0].DataSize));
    }

    [Fact]
    public void TryRead_Empty_TrueWithoutDriverCall()
    {
        ScriptedQueries native = new();
        using QueryPools pools = Created(native, new VulkanCallGate(), 1, 64);

        Assert.True(pools.TryRead(0, []));

        Assert.Empty(native.Reads);
    }

    // More ticks than the last submitted frame wrote: false, untouched, no driver call. Covers a slot never submitted,
    // a prepared frame not yet submitted, and a frame that wrote fewer queries than asked for.
    [Fact]
    public void TryRead_MoreThanWritten_FalseWithoutDriverCall()
    {
        ScriptedQueries native = new() { Results = [1, 2, 3] };
        using QueryPools pools = Created(native, new VulkanCallGate(), 2, 64);
        ulong[] ticks = [7, 7, 7];

        Assert.False(pools.TryRead(0, ticks.AsSpan(0, 1)));
        Assert.True(pools.Prepare(0, 3).IsSuccess);
        Assert.False(pools.TryRead(0, ticks.AsSpan(0, 1)));
        pools.Submitted(0);
        Assert.False(pools.TryRead(0, new ulong[4]));
        Assert.False(pools.TryRead(1, ticks.AsSpan(0, 1)));

        Assert.Equal([7UL, 7, 7], ticks);
        Assert.Empty(native.Reads);
    }

    // Reopening the slot forgets its last frame, so its results are never read once the queries may be reused.
    [Fact]
    public void TryRead_SlotReopened_False()
    {
        ScriptedQueries native = new() { Results = [1, 2] };
        using QueryPools pools = Created(native, new VulkanCallGate(), 2, 64);
        Submit(pools, 0, 2);
        Submit(pools, 1, 2);

        Assert.True(pools.Prepare(0, 2).IsSuccess);

        Assert.False(pools.TryRead(0, new ulong[2]));
        Assert.True(pools.TryRead(1, new ulong[2]));
    }

    // NOT_READY with the first query already available, which the driver writes: false (the contents are unspecified),
    // one read, and no loss.
    [Fact]
    public void TryRead_NotReady_False()
    {
        ScriptedQueries native = new() { Results = [0xABC0_0000_0000_0001UL, 2], ResultCode = VkResult.NotReady, Available = 1 };
        VulkanCallGate gate = new();
        using QueryPools pools = Created(native, gate, 1, 36);
        Submit(pools, 0, 2);

        Assert.False(pools.TryRead(0, new ulong[2]));

        Assert.Single(native.Reads);
        Assert.False(gate.IsLost);
    }

    // A loss reported by the read itself is false and marks the device lost; another error is false too.
    [Theory]
    [InlineData(VkResult.ErrorDeviceLost, true)]
    [InlineData(VkResult.ErrorOutOfHostMemory, false)]
    public void TryRead_Error_FalseThroughTheGate(VkResult error, bool lost)
    {
        ScriptedQueries native = new() { Results = [1, 2] };
        VulkanCallGate gate = new() { Faults = new VulkanFaultInjector() };
        using QueryPools pools = Created(native, gate, 1, 64);
        Submit(pools, 0, 2);
        gate.Faults.FailNth(VulkanCall.GetQueryPoolResults, 1, error);

        Assert.False(pools.TryRead(0, new ulong[2]));

        Assert.Equal(lost, gate.IsLost);
    }

    // Every slot's current pool is destroyed once (a grown slot's new pool, not the old one again); a second call does
    // nothing.
    [Fact]
    public void Dispose_DestroysEveryCurrentPoolOnce()
    {
        ScriptedQueries native = new();
        QueryPools pools = Created(native, new VulkanCallGate(), 3, 64);
        Assert.True(pools.Prepare(1, 300).IsSuccess);
        VkQueryPool[] current = [pools.Pool(0), pools.Pool(1), pools.Pool(2)];
        native.Destroyed.Clear();

        pools.Dispose();
        pools.Dispose();

        Assert.Equal(current.Reverse(), native.Destroyed);
    }

    // After a timeout loss a hung GPU may still write the pools: nothing is destroyed.
    [Fact]
    public void Dispose_AfterTimeoutLoss_DestroysNothing()
    {
        ScriptedQueries native = new();
        VulkanCallGate gate = new();
        QueryPools pools = Created(native, gate, 2, 64);
        gate.MarkLost(timedOut: true);

        pools.Dispose();

        Assert.Empty(native.Destroyed);
    }

    // AC3: after warm-up frames of 20 queries, a plan using 300 queries grows each slot's pool once, to 512; the measured
    // window holds both growth frames and 58 later frames, which create nothing, and allocates no managed memory, the
    // reads included.
    [Fact]
    [Trait("Category", "Gpu")]
    public void Grow_Once_ThenNoAllocation()
    {
        fixture.OnEveryTimestampDevice(d =>
        {
            QueryPools pools = d.Device.Queries!;
            using PlanBuilder small = Passes(10);
            using PlanBuilder plan = Passes(PassesFor300Queries);
            ulong[] ticks = new ulong[2 * PassesFor300Queries];
            for (int frame = 0; frame < 6; frame++)
            {
                Assert.True(RunFrame(d, small, frame, ticks.AsSpan(0, 20)), $"{d.Name}: frame {frame}");
            }

            Assert.Equal((256, 256, 2), (pools.Capacity(0), pools.Capacity(1), pools.PoolsCreated));
            long before = GC.GetAllocatedBytesForCurrentThread();
            int read = 0;
            for (int frame = 6; frame < 66; frame++)
            {
                read += RunFrame(d, plan, frame, ticks) ? 1 : 0;
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(60, read);
            Assert.Equal((512, 512, 4), (pools.Capacity(0), pools.Capacity(1), pools.PoolsCreated));
            Assert.True(allocated == 0, $"{d.Name}: {allocated} bytes over 60 frames of 300 queries, the two growth frames included");
        });
    }

    // A plan of empty compute passes, pass i writing queries 2i and 2i+1.
    internal static PlanBuilder Passes(int count)
    {
        PlanBuilder plan = new(64 * 1024);
        for (int i = 0; i < count; i++)
        {
            plan.Add(CommandKind.BeginComputePass, new BeginComputePassCommand { TimestampQueryIndex = 2 * i })
                .Add(CommandKind.EndComputePass, new EndPassCommand { TimestampQueryIndex = (2 * i) + 1 });
        }

        return plan;
    }

    private static QueryPools Created(ScriptedQueries native, VulkanCallGate gate, int slots, int bits)
    {
        Result<QueryPools> created = QueryPools.Create(native, gate, slots, bits);
        Assert.True(created.IsSuccess, created.ToString());
        return created.Value;
    }

    private static void Submit(QueryPools pools, int slot, int queries)
    {
        Assert.True(pools.Prepare(slot, queries).IsSuccess);
        pools.RecordReset(_commands, slot);
        pools.Submitted(slot);
    }

    // One frame in its slot, then waits for it and reads its ticks; true when every step succeeded and the read did.
    private static bool RunFrame(TestDevice d, PlanBuilder plan, int frame, Span<ulong> ticks)
    {
        int slot = frame % TestDevice.FramesInFlight;
        bool ok = d.Device.WaitForFrame(slot).IsSuccess;
        ok &= d.Device.BeginFrame(slot).IsSuccess;
        ok &= d.Device.Execute(GraphicsInternals.NewFramePlan(slot, frame, plan.Commands, [])).IsSuccess;
        ok &= d.Device.WaitForFrame(slot).IsSuccess;
        ok &= d.Device.TryReadTimestamps(slot, ticks);
        return ok;
    }
}
