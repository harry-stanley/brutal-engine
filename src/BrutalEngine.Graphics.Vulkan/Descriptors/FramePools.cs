using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Descriptors;

/// <summary>
/// A device's frame bind groups' descriptor pools (docs/design/graphics-vulkan.md section 8): per frame slot a chain of
/// pools without <c>FREE_DESCRIPTOR_SET</c>, reset as a whole when the slot opens a frame, so no frame group is ever freed
/// singly.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Allocate"/> tries the slot's current pool. <c>VK_ERROR_OUT_OF_POOL_MEMORY</c> or
/// <c>VK_ERROR_FRAGMENTED_POOL</c> moves to the chain's next pool, creating it when the chain has none left, and retries
/// once there; either code on the retry is <see cref="ErrorKind.OutOfMemory"/> (<see cref="PersistentPools.Failure"/>).
/// The slot's first allocation creates its first pool the same way. Every other result goes through the device's gate, as
/// for <see cref="PersistentPools"/>. A pool created for a chain that already had one, so because the chain was exhausted,
/// is logged once at <c>Information</c>; the chain keeps it, so a later frame that needs as many sets moves to it without
/// creating or logging anything.
/// </para>
/// <para>
/// A set that doesn't fit an empty pool can never fit, so it doesn't grow the chain: a pool code from a current pool with
/// no set allocated since it was created or reset is <see cref="ErrorKind.OutOfMemory"/> with no move, and so is a pool
/// code on the retry, after which the chain's current pool is the one it was. The first such call makes at most one pool,
/// later ones none.
/// </para>
/// <para>
/// <see cref="Reset"/> resets every pool of the slot (<c>vkResetDescriptorPool</c>,
/// <c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:119</c>), which frees every set allocated from them, and makes the
/// first pool current again.
/// </para>
/// <para>
/// Memory: each chain's array of pools comes from the device request's allocator: 4 pools first, doubled when full, the
/// new array allocated before the old one is freed. So growth creates native objects only, and a slot whose chain is big
/// enough allocates no managed memory in <see cref="Allocate"/> or <see cref="Reset"/>, on success and on failure. Not
/// thread-safe: the device's owner thread uses it.
/// </para>
/// </remarks>
internal sealed unsafe class FramePools : IDisposable
{
    /// <summary>The pools a chain's first array holds.</summary>
    internal const int InitialCapacity = 4;

    private readonly PersistentPools.INative _native;
    private readonly VulkanCallGate _gate;
    private readonly INativeAllocator _allocator;
    private readonly LogCategory _log;
    private readonly PersistentPools.Sizes _sizes;
    private readonly Chain[] _chains;
    private bool _disposed;

    /// <summary>Creates the empty chains of a live device, with <see cref="PersistentPools.Sizes.Default"/> pools.</summary>
    /// <param name="core">The device; it outlives the pools.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="framesInFlight">The device's frames in flight: one chain per slot.</param>
    /// <param name="allocator">The device request's allocator, for the chains' arrays; it outlives the pools.</param>
    /// <param name="log">Where growth is logged (the device's <c>Graphics.Vulkan</c> category); <see langword="default"/> for nowhere.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/>, <paramref name="gate"/> or <paramref name="allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesInFlight"/> is below 1.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public FramePools(VulkanDeviceCore core, VulkanCallGate gate, int framesInFlight, INativeAllocator allocator, LogCategory log)
        : this(new PersistentPools.NativePools((core ?? throw new ArgumentNullException(nameof(core))).Device), gate, framesInFlight, allocator, log, PersistentPools.Sizes.Default)
    {
    }

    /// <summary>Creates empty chains over a given native seam and pool size, so tests can script the calls or force growth.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="framesInFlight">One chain per slot; at least 1.</param>
    /// <param name="allocator">Where the chains' arrays come from.</param>
    /// <param name="log">Where growth is logged.</param>
    /// <param name="sizes">Each pool's size; every count at least 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/>, <paramref name="gate"/> or <paramref name="allocator"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="framesInFlight"/> or a count in <paramref name="sizes"/> is below 1.</exception>
    internal FramePools(PersistentPools.INative native, VulkanCallGate gate, int framesInFlight, INativeAllocator allocator, LogCategory log, PersistentPools.Sizes sizes)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _allocator = allocator ?? throw new ArgumentNullException(nameof(allocator));
        ArgumentOutOfRangeException.ThrowIfLessThan(framesInFlight, 1);
        _log = log;
        _sizes = sizes.Validated();
        _chains = new Chain[framesInFlight];
    }

    /// <summary>Gets the number of slots, one chain each.</summary>
    public int Count => _chains.Length;

    /// <summary>Gets the number of pools in a slot's chain, for the growth tests.</summary>
    /// <param name="slot">The slot.</param>
    /// <returns>The pools created for it.</returns>
    /// <exception cref="ObjectDisposedException">The pools are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    internal int PoolCount(int slot) => Slot(slot).Count;

    /// <summary>Allocates one set of a layout for the slot's open frame, as the remarks give it.</summary>
    /// <param name="slot">The slot, opened by <see cref="Reset"/> for this frame.</param>
    /// <param name="layout">The set's layout, live for the call.</param>
    /// <returns>The set, valid until the slot's next <see cref="Reset"/>; or the error.</returns>
    /// <exception cref="ObjectDisposedException">The pools are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    /// <exception cref="OutOfMemoryException">The chain's array couldn't grow; thrown before the pool is created and before the chain moves, so the chain is as it was.</exception>
    public Result<VkDescriptorSet> Allocate(int slot, VkDescriptorSetLayout layout)
    {
        ref Chain chain = ref Slot(slot);
        VkResult result;
        VkDescriptorSet set;
        int next = chain.Current;
        if (next < chain.Count)
        {
            result = PersistentPools.AllocateSet(_native, _gate, Pools(chain)[next], layout, out set);
            if (result == VkResult.Success)
            {
                chain.CurrentUsed = true;
                return set;
            }

            // An unused pool that can't fit the set is as empty as the next one, so moving wouldn't fit it either.
            if (!PersistentPools.IsExhausted(result) || !chain.CurrentUsed)
            {
                return PersistentPools.Failure(_gate, result);
            }

            next++;
        }

        if (next == chain.Count && Grow(ref chain, slot).TryGetError(out EngineError error))
        {
            return error;
        }

        // The chain moves only once the next pool holds the set, so a set that never fits leaves the current pool in use.
        result = PersistentPools.AllocateSet(_native, _gate, Pools(chain)[next], layout, out set);
        if (result != VkResult.Success)
        {
            return PersistentPools.Failure(_gate, result);
        }

        chain.Current = next;
        chain.CurrentUsed = true;
        return set;
    }

    /// <summary>Opens a slot's chain for a new frame: resets each of its pools, oldest first, and makes the first current.</summary>
    /// <param name="slot">The slot, none of whose work is pending.</param>
    /// <returns>Success, or the first failed reset's error (the gate's), after which the current pool is unchanged.</returns>
    /// <exception cref="ObjectDisposedException">The pools are disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> is outside 0 to <see cref="Count"/> minus 1.</exception>
    public Result Reset(int slot)
    {
        ref Chain chain = ref Slot(slot);
        for (int i = 0; i < chain.Count; i++)
        {
            VkResult result = _gate.TryTakeFault(VulkanCall.ResetDescriptorPool, out VkResult injected) ? injected : _native.ResetPool(Pools(chain)[i]);
            Result reset = _gate.Check(result, VulkanCall.ResetDescriptorPool);
            if (reset.IsFailure)
            {
                return reset;
            }
        }

        chain.Current = 0;
        chain.CurrentUsed = false;
        return Result.Success;
    }

    /// <summary>Destroys every slot's pools, newest first, and frees the chains' arrays; once.</summary>
    /// <remarks>
    /// No frame may still be pending. After a timeout loss (<see cref="VulkanCallGate.LostTimedOut"/>) the pools are
    /// leaked on purpose, because a hung GPU may still read them (section 5); the arrays are freed either way, because
    /// only the host reads them.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        for (int slot = _chains.Length - 1; slot >= 0; slot--)
        {
            ref Chain chain = ref _chains[slot];
            for (int i = chain.Count - 1; i >= 0 && !_gate.LostTimedOut; i--)
            {
                _native.DestroyPool(Pools(chain)[i]);
            }

            _allocator.Free(chain.Pools);
            chain = default;
        }
    }

    // The chain's created pools, read through a bounds-checked span. Sound: the array holds Capacity pools, Count of them created.
    private static Span<VkDescriptorPool> Pools(in Chain chain) => new(chain.Pools, chain.Count);

    private static void ThrowSlotOutOfRange(int slot) =>
        throw new ArgumentOutOfRangeException(nameof(slot), slot, "Not one of the device's frame slots.");

    private ref Chain Slot(int slot)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)slot >= (uint)_chains.Length)
        {
            ThrowSlotOutOfRange(slot);
        }

        return ref _chains[slot];
    }

    // Adds a pool to the chain, growing its array first, so a throwing allocator leaves the chain as it was.
    private Result Grow(ref Chain chain, int slot)
    {
        if (chain.Count == chain.Capacity)
        {
            int capacity = Math.Max(InitialCapacity, chain.Capacity * 2);

            // Sound: the new array holds capacity pools and the old one Count, each written or read within its bounds.
            var pools = (VkDescriptorPool*)_allocator.Allocate((nuint)capacity * (nuint)sizeof(VkDescriptorPool), (nuint)sizeof(VkDescriptorPool));
            new ReadOnlySpan<VkDescriptorPool>(chain.Pools, chain.Count).CopyTo(new Span<VkDescriptorPool>(pools, capacity));
            _allocator.Free(chain.Pools);
            chain.Pools = pools;
            chain.Capacity = capacity;
        }

        Result<VkDescriptorPool> created = PersistentPools.CreatePool(_native, _gate, _sizes, default);
        if (created.TryGetError(out EngineError error))
        {
            return error;
        }

        new Span<VkDescriptorPool>(chain.Pools, chain.Capacity)[chain.Count++] = created.Value;
        if (chain.Count > 1)
        {
            _log.Information($"Frame bind groups of slot {slot} exhausted their descriptor pools: added pool {chain.Count}, kept for later frames");
        }

        return Result.Success;
    }

    // One slot's pools: Count created, in an array of Capacity; Current is the pool allocating now, CurrentUsed whether it
    // holds a set since the slot's last reset.
    private struct Chain
    {
        public VkDescriptorPool* Pools;
        public int Count;
        public int Capacity;
        public int Current;
        public bool CurrentUsed;
    }
}
