using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Timing;

/// <summary>
/// Each frame slot's timestamp query pool (docs/design/graphics-vulkan.md section 11, "Pools", "Writes" and "Reads,
/// never waiting"): one <c>VK_QUERY_TYPE_TIMESTAMP</c> pool per slot, <see cref="InitialCapacity"/> queries to start,
/// replaced by a larger one when a frame needs more, reset in the frame's prologue and read without waiting.
/// </summary>
/// <remarks>
/// <para>
/// <b>A frame's use.</b> <see cref="Prepare"/> runs before the slot's command buffer begins: it forgets the slot's last
/// frame and, when the new frame needs more queries than the pool holds, creates one with the capacity doubled until it
/// fits and destroys the old one at once (the slot's previous frame has completed and nothing recorded refers to it).
/// <see cref="RecordReset"/> then records <c>vkCmdResetQueryPool</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:92</c>)
/// over the queries the frame uses, and <see cref="Submitted"/> marks them written once the frame was submitted.
/// </para>
/// <para>
/// <b>Reads.</b> <see cref="TryRead"/> calls <c>vkGetQueryPoolResults</c> (<c>:67</c>) with <c>VK_QUERY_RESULT_64_BIT</c>
/// only, never <c>WAIT</c>, from query 0, 8 bytes apart, and masks each tick with <see cref="TimestampMask"/>. It doesn't
/// know whether the slot's frame has completed: the device asks first.
/// </para>
/// <para>
/// <b>Failures.</b> Every result goes through the device's gate, so a <c>VK_ERROR_DEVICE_LOST</c> marks the device lost.
/// After a timeout loss <see cref="Dispose"/> destroys nothing: a hung GPU may still write to the pools.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Prepare"/> allocates no managed memory, also when it
/// grows a pool; <see cref="RecordReset"/>, <see cref="Submitted"/> and <see cref="TryRead"/> allocate nothing.
/// </para>
/// </remarks>
internal sealed unsafe class QueryPools : IDisposable
{
    /// <summary>The queries a slot's pool holds when it is created.</summary>
    internal const int InitialCapacity = 256;

    private readonly INative _native;
    private readonly VulkanCallGate _gate;
    private readonly ulong _mask;
    private readonly VkQueryPool[] _pools;
    private readonly int[] _capacities;
    private readonly int[] _pending;
    private readonly int[] _written;
    private bool _disposed;

    private QueryPools(INative native, VulkanCallGate gate, int slots, ulong mask)
    {
        (_native, _gate, _mask) = (native, gate, mask);
        _pools = new VkQueryPool[slots];
        _capacities = new int[slots];
        _pending = new int[slots];
        _written = new int[slots];
    }

    /// <summary>Gets the number of slots.</summary>
    public int Count => _pools.Length;

    /// <summary>Gets the number of query pools created since construction, the first ones included; for the growth tests.</summary>
    internal int PoolsCreated { get; private set; }

    /// <summary>Creates a pool of <see cref="InitialCapacity"/> queries for each slot of a device with timestamps.</summary>
    /// <param name="core">The device; it outlives the pools. Its queue family's <c>timestampValidBits</c> give the mask.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="slots">The device's frames in flight, 1 to 3.</param>
    /// <returns>The pools, owned by the caller; or the first failed creation's error, after which the pools made are destroyed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="slots"/> is outside 1 to 3, or the family reports no valid timestamp bits (the device has no
    /// <c>TimestampQueries</c>).
    /// </exception>
    /// <remarks>Allocates.</remarks>
    public static Result<QueryPools> Create(VulkanDeviceCore core, VulkanCallGate gate, int slots)
    {
        ArgumentNullException.ThrowIfNull(core);
        return Create(new NativeQueries(core.Device), gate, slots, ValidBits(core.Device.PhysicalDevice, core.QueueFamily));
    }

    /// <summary>As <see cref="Create(VulkanDeviceCore, VulkanCallGate, int)"/> over a given native seam and bit count.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="slots">The frames in flight, 1 to 3.</param>
    /// <param name="validBits">The queue family's <c>timestampValidBits</c>, 1 to 64.</param>
    /// <returns>As the other overload.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slots"/> or <paramref name="validBits"/> is out of range.</exception>
    internal static Result<QueryPools> Create(INative native, VulkanCallGate gate, int slots, int validBits)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(gate);
        ArgumentOutOfRangeException.ThrowIfLessThan(slots, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slots, Swapchains.VulkanSwapchain.MaxFramesInFlight);
        QueryPools pools = new(native, gate, slots, TimestampMask.For(validBits));
        for (int slot = 0; slot < slots; slot++)
        {
            Result<VkQueryPool> created = pools.CreatePool(InitialCapacity);
            if (!created.TryGetValue(out VkQueryPool pool))
            {
                pools.Dispose();
                return created.Error;
            }

            (pools._pools[slot], pools._capacities[slot]) = (pool, InitialCapacity);
        }

        return pools;
    }

    /// <summary>Gets the queries a slot's pool holds.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The capacity: <see cref="InitialCapacity"/>, doubled at each growth.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public int Capacity(int slot) => _capacities[slot];

    /// <summary>Gets a slot's pool, for the frame recorder's timestamp writes.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The pool; valid until the slot's next <see cref="Prepare"/> grows it.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public VkQueryPool Pool(int slot) => _pools[slot];

    /// <summary>Readies a slot's pool for a frame that uses queries 0 to <paramref name="queries"/> minus 1, before its command buffer begins.</summary>
    /// <param name="slot">The slot, whose previous frame has completed.</param>
    /// <param name="queries">The queries the frame uses: its highest query index plus 1, or 0 for none.</param>
    /// <returns>
    /// Success; or <c>vkCreateQueryPool</c>'s error when the pool had to grow, after which the slot keeps its old pool.
    /// Either way the slot's last frame is forgotten, so <see cref="TryRead"/> returns <see langword="false"/> for it.
    /// </returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="queries"/> is negative.</exception>
    public Result Prepare(int slot, int queries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(queries);
        (_pending[slot], _written[slot]) = (0, 0);
        int capacity = _capacities[slot];
        if (queries > capacity)
        {
            while (capacity < queries)
            {
                capacity = capacity > int.MaxValue / 2 ? int.MaxValue : capacity * 2;
            }

            Result<VkQueryPool> created = CreatePool(capacity);
            if (!created.TryGetValue(out VkQueryPool pool))
            {
                return created.Error;
            }

            _native.DestroyPool(_pools[slot]);
            (_pools[slot], _capacities[slot]) = (pool, capacity);
        }

        _pending[slot] = queries;
        return Result.Success;
    }

    /// <summary>Records the reset of the queries the slot's frame uses; nothing when it uses none.</summary>
    /// <param name="commands">The slot's command buffer, recording, before any timestamp write.</param>
    /// <param name="slot">The slot, prepared for this frame.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public void RecordReset(VkCommandBuffer commands, int slot)
    {
        if (_pending[slot] > 0)
        {
            _native.ResetQueries(commands, _pools[slot], 0, _pending[slot]);
        }
    }

    /// <summary>Marks the queries the slot's frame uses as written: its submit succeeded.</summary>
    /// <param name="slot">The slot.</param>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public void Submitted(int slot) => _written[slot] = _pending[slot];

    /// <summary>Reads the ticks of the slot's last submitted frame, without waiting.</summary>
    /// <param name="slot">The slot, whose frame the caller knows has completed.</param>
    /// <param name="ticks">
    /// Receives queries 0 to its length minus 1, masked, when this returns true. When it returns false without a driver
    /// call, it is left as it was; after a read that returned false its contents are unspecified (on <c>NOT_READY</c> the
    /// driver still writes the queries already available, unmasked, and after an error nothing is promised).
    /// </param>
    /// <returns>
    /// <see langword="true"/> at once for an empty <paramref name="ticks"/>; <see langword="false"/> without a driver call
    /// when it is longer than the queries the slot's last submitted frame wrote; otherwise whether
    /// <c>vkGetQueryPoolResults</c> returned <c>SUCCESS</c> (<c>NOT_READY</c> and every error, a loss included, are false).
    /// </returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="slot"/> is out of range.</exception>
    public bool TryRead(int slot, Span<ulong> ticks)
    {
        if (ticks.Length == 0)
        {
            return true;
        }

        if (ticks.Length > _written[slot])
        {
            return false;
        }

        VkResult result;

        // Sound: the span is pinned for the call, which writes ticks.Length 8-byte results 8 bytes apart into it.
        fixed (ulong* data = ticks)
        {
            result = _gate.TryTakeFault(VulkanCall.GetQueryPoolResults, out VkResult injected)
                ? injected
                : _native.GetResults(_pools[slot], 0, ticks.Length, (nuint)ticks.Length * sizeof(ulong), data, sizeof(ulong), VkQueryResultFlags._64Bit);
        }

        if (result == VkResult.NotReady || _gate.Check(result, VulkanCall.GetQueryPoolResults).IsFailure)
        {
            return false;
        }

        for (int i = 0; i < ticks.Length; i++)
        {
            ticks[i] &= _mask;
        }

        return true;
    }

    /// <summary>Destroys every slot's pool, once; after a timeout loss none, on purpose.</summary>
    /// <remarks>No frame may still be pending: the device waited, or the loss was reported. Allocates nothing.</remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_gate.LostTimedOut)
        {
            return;
        }

        for (int slot = _pools.Length - 1; slot >= 0; slot--)
        {
            if (!_pools[slot].IsNull())
            {
                _native.DestroyPool(_pools[slot]);
            }
        }
    }

    // The family's timestampValidBits, read once at creation through vkGetPhysicalDeviceQueueFamilyProperties
    // (Brutal.Vulkan/Generated/Handles/VkInstance.gen.cs:51); a void query, so it can't fail.
    private static int ValidBits(PhysicalDevice adapter, int family)
    {
        int count = 0;

        // Sound: count is a stack local; the second call writes at most count entries into the pinned array.
        adapter.PInvoke.vkGetPhysicalDeviceQueueFamilyProperties.Invoke(adapter.Handle, &count, null);
        var families = new VkQueueFamilyProperties[count];
        fixed (VkQueueFamilyProperties* written = families)
        {
            adapter.PInvoke.vkGetPhysicalDeviceQueueFamilyProperties.Invoke(adapter.Handle, &count, written);
        }

        return families[family].TimestampValidBits;
    }

    private Result<VkQueryPool> CreatePool(int capacity)
    {
        VkQueryPoolCreateInfo info = new() { QueryType = VkQueryType.Timestamp, QueryCount = capacity };
        VkQueryPool pool = default;

        // Sound: the description and the handle are stack locals that outlive the call.
        VkResult result = _gate.TryTakeFault(VulkanCall.CreateQueryPool, out VkResult injected) ? injected : _native.CreatePool(&info, &pool);
        Result created = _gate.Check(result, VulkanCall.CreateQueryPool);
        if (created.IsFailure)
        {
            return created.Error;
        }

        PoolsCreated++;
        return pool;
    }

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal interface INative
    {
        /// <summary>Calls <c>vkCreateQueryPool</c>.</summary>
        /// <param name="info">The pool's description; valid during the call only.</param>
        /// <param name="pool">Receives the pool.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreatePool(VkQueryPoolCreateInfo* info, VkQueryPool* pool);

        /// <summary>Calls <c>vkDestroyQueryPool</c>.</summary>
        /// <param name="pool">The pool.</param>
        public void DestroyPool(VkQueryPool pool);

        /// <summary>Calls <c>vkCmdResetQueryPool</c>.</summary>
        /// <param name="commands">The command buffer, recording.</param>
        /// <param name="pool">The pool.</param>
        /// <param name="first">The first query.</param>
        /// <param name="count">The number of queries; at least 1.</param>
        public void ResetQueries(VkCommandBuffer commands, VkQueryPool pool, int first, int count);

        /// <summary>Calls <c>vkGetQueryPoolResults</c>.</summary>
        /// <param name="pool">The pool.</param>
        /// <param name="first">The first query.</param>
        /// <param name="count">The number of queries.</param>
        /// <param name="dataSize">The bytes at <paramref name="data"/>.</param>
        /// <param name="data">Receives the results; valid during the call only.</param>
        /// <param name="stride">The bytes between two results.</param>
        /// <param name="flags">The result flags.</param>
        /// <returns>The command's result.</returns>
        public VkResult GetResults(VkQueryPool pool, int first, int count, nuint dataSize, void* data, ulong stride, VkQueryResultFlags flags);
    }

    /// <summary>The real calls, through the device's raw function table (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:65-67, 92</c>).</summary>
    /// <param name="device">The live device.</param>
    /// <remarks>
    /// Sound: every member passes the caller's pointers straight to the driver, which reads or writes only during the
    /// call: one description and one handle for a creation, and <c>dataSize</c> bytes for the results. No allocator.
    /// </remarks>
    internal sealed class NativeQueries(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreatePool(VkQueryPoolCreateInfo* info, VkQueryPool* pool) => device.PInvoke.vkCreateQueryPool.Invoke(device.Handle, info, null, pool);

        /// <inheritdoc/>
        public void DestroyPool(VkQueryPool pool) => device.PInvoke.vkDestroyQueryPool.Invoke(device.Handle, pool, null);

        /// <inheritdoc/>
        public void ResetQueries(VkCommandBuffer commands, VkQueryPool pool, int first, int count) => device.PInvoke.vkCmdResetQueryPool.Invoke(commands, pool, first, count);

        /// <inheritdoc/>
        public VkResult GetResults(VkQueryPool pool, int first, int count, nuint dataSize, void* data, ulong stride, VkQueryResultFlags flags) =>
            device.PInvoke.vkGetQueryPoolResults.Invoke(device.Handle, pool, first, count, dataSize, data, (ByteSize64)stride, flags);
    }
}
