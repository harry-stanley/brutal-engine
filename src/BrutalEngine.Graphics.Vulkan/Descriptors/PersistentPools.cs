using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Descriptors;

/// <summary>
/// A device's persistent bind groups' descriptor pools (docs/design/graphics-vulkan.md section 8): a chain of pools
/// created with <c>FREE_DESCRIPTOR_SET</c>, each sized by <see cref="Sizes"/>, from which every persistent group's set is
/// allocated and to which <see cref="Free"/> returns it.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Allocate"/> tries the newest pool only. <c>VK_ERROR_OUT_OF_POOL_MEMORY</c> or <c>VK_ERROR_FRAGMENTED_POOL</c>
/// adds a pool to the chain and retries once in it; the chain's first allocation adds the first pool the same way.
/// Either code on the retry is <see cref="ErrorKind.OutOfMemory"/>, returned by the pools themselves (<see cref="Failure"/>),
/// because the gate maps only the first code that way. So is either code from a newest pool that holds no live set (none
/// allocated since its creation, or every one freed): a set that doesn't fit an empty pool can never fit, so the chain
/// doesn't grow for it, and retrying such a set creates at most the one pool its first call made. Every other result goes through the device's gate: out of host or
/// device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/> (and marked on
/// the gate), anything else <see cref="ErrorKind.Native"/>, each with the code. An injected fault replaces a call, so
/// nothing is created or allocated behind it. A driver may also allocate past a pool's sizes (lavapipe does, and the RTX
/// does for descriptor counts though not for <c>maxSets</c>); that is valid since Vulkan 1.1, and the chain then simply
/// doesn't grow.
/// </para>
/// <para>
/// Calls <c>vkCreateDescriptorPool</c>, <c>vkAllocateDescriptorSets</c> and <c>vkFreeDescriptorSets</c>
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:117-121</c>) on the device's raw table. Empty pools are kept until
/// <see cref="Dispose"/>, which destroys every pool and with it every set still allocated.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. Persistent groups are made at load time, so these calls make no
/// allocation promise: the chain's array of pools grows by doubling, from 4.
/// </para>
/// </remarks>
internal sealed unsafe class PersistentPools : IDisposable
{
    /// <summary>The message of the error for a pool code on the retry.</summary>
    internal const string Exhausted = "vkAllocateDescriptorSets failed: the descriptor pools are exhausted";

    private readonly INative _native;
    private readonly VulkanCallGate _gate;
    private readonly Sizes _sizes;
    private VkDescriptorPool[] _pools = [];
    private int[] _live = [];
    private int _count;
    private bool _disposed;

    /// <summary>Creates the empty chain of a live device, with <see cref="Sizes.Default"/> pools.</summary>
    /// <param name="core">The device; it outlives the pools.</param>
    /// <param name="gate">The device's gate.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public PersistentPools(VulkanDeviceCore core, VulkanCallGate gate)
        : this(new NativePools((core ?? throw new ArgumentNullException(nameof(core))).Device), gate, Sizes.Default)
    {
    }

    /// <summary>Creates an empty chain over a given native seam and pool size, so tests can script the calls or force growth.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="sizes">Each pool's size; every count at least 1.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> or <paramref name="gate"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A count in <paramref name="sizes"/> is below 1.</exception>
    internal PersistentPools(INative native, VulkanCallGate gate, Sizes sizes)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _sizes = sizes.Validated();
    }

    /// <summary>Gets the number of pools in the chain.</summary>
    public int PoolCount => _count;

    /// <summary>Allocates one set of a layout, as the remarks give it.</summary>
    /// <param name="layout">The set's layout, live for the call.</param>
    /// <returns>The set and the pool it came from, which <see cref="Free"/> needs; or the error.</returns>
    /// <exception cref="ObjectDisposedException">The pools are disposed.</exception>
    public Result<PooledSet> Allocate(VkDescriptorSetLayout layout)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        VkResult result;
        VkDescriptorSet set;
        if (_count > 0)
        {
            result = AllocateSet(_native, _gate, _pools[_count - 1], layout, out set);
            if (result == VkResult.Success)
            {
                _live[_count - 1]++;
                return new PooledSet(_pools[_count - 1], set);
            }

            // A pool with no live set that can't fit it is as empty as a new one, so another pool wouldn't fit it either.
            if (!IsExhausted(result) || _live[_count - 1] == 0)
            {
                return Failure(_gate, result);
            }
        }

        Result<VkDescriptorPool> created = CreatePool(_native, _gate, _sizes, VkDescriptorPoolCreateFlags.FreeDescriptorSetBit);
        if (created.TryGetError(out EngineError error))
        {
            return error;
        }

        if (_count == _pools.Length)
        {
            Array.Resize(ref _pools, Math.Max(4, _count * 2));
            Array.Resize(ref _live, _pools.Length);
        }

        _pools[_count++] = created.Value;
        result = AllocateSet(_native, _gate, created.Value, layout, out set);
        if (result != VkResult.Success)
        {
            return Failure(_gate, result);
        }

        _live[_count - 1]++;
        return new PooledSet(created.Value, set);
    }

    /// <summary>Returns a set to its pool (<c>vkFreeDescriptorSets</c>).</summary>
    /// <param name="set">A set <see cref="Allocate"/> returned, not freed yet; the GPU no longer uses it.</param>
    /// <returns>Success, or the gate's error for the call.</returns>
    /// <exception cref="ObjectDisposedException">The pools are disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="set"/>'s pool isn't in this chain; checked before any native call.</exception>
    public Result Free(PooledSet set)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int index = _count - 1;
        while (index >= 0 && _pools[index].VkHandle != set.Pool.VkHandle)
        {
            index--;
        }

        if (index < 0)
        {
            throw new ArgumentException("The set's pool isn't one of these descriptor pools.", nameof(set));
        }

        // Sound: the handle is a stack local that outlives the call.
        VkDescriptorSet handle = set.Set;
        VkResult result = _gate.TryTakeFault(VulkanCall.FreeDescriptorSets, out VkResult injected) ? injected : _native.FreeSets(set.Pool, 1, &handle);
        Result freed = _gate.Check(result, VulkanCall.FreeDescriptorSets);
        _live[index] -= freed.IsSuccess ? 1 : 0;
        return freed;
    }

    /// <summary>Destroys every pool, newest first, and with them every set still allocated; once.</summary>
    /// <remarks>
    /// The GPU no longer uses any set. After a timeout loss (<see cref="VulkanCallGate.LostTimedOut"/>) the pools are
    /// leaked on purpose, because a hung GPU may still read them (section 5).
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        for (int i = _count - 1; i >= 0 && !_gate.LostTimedOut; i--)
        {
            _native.DestroyPool(_pools[i]);
        }
    }

    /// <summary>Whether a result means the pool had no room: <c>OUT_OF_POOL_MEMORY</c> or <c>FRAGMENTED_POOL</c>.</summary>
    /// <param name="result">An allocation's result.</param>
    /// <returns>Whether another pool may succeed.</returns>
    internal static bool IsExhausted(VkResult result) => result is VkResult.ErrorOutOfPoolMemory or VkResult.ErrorFragmentedPool;

    /// <summary>The error for a failed allocation that isn't retried.</summary>
    /// <param name="gate">The device's gate.</param>
    /// <param name="result">The failed result.</param>
    /// <returns>
    /// <see cref="ErrorKind.OutOfMemory"/> with <see cref="Exhausted"/> and the code for a pool code, without the gate;
    /// the gate's error for any other code.
    /// </returns>
    internal static EngineError Failure(VulkanCallGate gate, VkResult result) => IsExhausted(result)
        ? new EngineError(ErrorKind.OutOfMemory, Exhausted, (int)result)
        : gate.Check(result, VulkanCall.AllocateDescriptorSets).Error;

    /// <summary>Allocates one set from a pool (<c>vkAllocateDescriptorSets</c>), unless the gate injects a fault.</summary>
    /// <param name="native">Makes the call.</param>
    /// <param name="gate">The device's gate, asked for a fault first.</param>
    /// <param name="pool">The pool.</param>
    /// <param name="layout">The set's layout.</param>
    /// <param name="set">Receives the set on success; null otherwise.</param>
    /// <returns>The call's or the injected result, unchecked.</returns>
    internal static VkResult AllocateSet(INative native, VulkanCallGate gate, VkDescriptorPool pool, VkDescriptorSetLayout layout, out VkDescriptorSet set)
    {
        set = default;
        if (gate.TryTakeFault(VulkanCall.AllocateDescriptorSets, out VkResult injected))
        {
            return injected;
        }

        // Sound: the layout, the description and the set are stack locals that outlive the call.
        VkDescriptorSet allocated = default;
        VkDescriptorSetAllocateInfo info = new() { DescriptorPool = pool, DescriptorSetCount = 1, SetLayouts = &layout };
        VkResult result = native.AllocateSets(&info, &allocated);
        set = result == VkResult.Success ? allocated : default;
        return result;
    }

    /// <summary>Creates one pool of <paramref name="sizes"/> (<c>vkCreateDescriptorPool</c>) through the gate.</summary>
    /// <param name="native">Makes the call.</param>
    /// <param name="gate">The device's gate.</param>
    /// <param name="sizes">The pool's size.</param>
    /// <param name="flags">The pool's flags: <c>FREE_DESCRIPTOR_SET</c> for persistent pools, none for frame pools.</param>
    /// <returns>The pool, or the gate's error.</returns>
    internal static Result<VkDescriptorPool> CreatePool(INative native, VulkanCallGate gate, in Sizes sizes, VkDescriptorPoolCreateFlags flags)
    {
        // Sound: the counts, the description and the pool are stack locals that outlive the call, which copies them.
        VkDescriptorPoolSize* counts = stackalloc VkDescriptorPoolSize[5];
        counts[0] = new VkDescriptorPoolSize { Type = VkDescriptorType.UniformBuffer, DescriptorCount = sizes.UniformBuffers };
        counts[1] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageBuffer, DescriptorCount = sizes.StorageBuffers };
        counts[2] = new VkDescriptorPoolSize { Type = VkDescriptorType.SampledImage, DescriptorCount = sizes.SampledImages };
        counts[3] = new VkDescriptorPoolSize { Type = VkDescriptorType.StorageImage, DescriptorCount = sizes.StorageImages };
        counts[4] = new VkDescriptorPoolSize { Type = VkDescriptorType.Sampler, DescriptorCount = sizes.Samplers };
        VkDescriptorPoolCreateInfo info = new() { Flags = flags, MaxSets = sizes.MaxSets, PoolSizeCount = 5, PoolSizes = counts };
        VkDescriptorPool pool = default;
        VkResult result = gate.TryTakeFault(VulkanCall.CreateDescriptorPool, out VkResult injected) ? injected : native.CreatePool(&info, &pool);
        Result created = gate.Check(result, VulkanCall.CreateDescriptorPool);
        return created.IsFailure ? created.Error : pool;
    }

    /// <summary>A set and the pool it was allocated from.</summary>
    /// <param name="Pool">The pool.</param>
    /// <param name="Set">The set.</param>
    internal readonly record struct PooledSet(VkDescriptorPool Pool, VkDescriptorSet Set);

    /// <summary>One pool's size: its sets and its descriptors of each type (images and samplers separate, never combined).</summary>
    /// <param name="MaxSets">The sets.</param>
    /// <param name="UniformBuffers">The uniform buffer descriptors.</param>
    /// <param name="StorageBuffers">The storage buffer descriptors (both storage binding types).</param>
    /// <param name="SampledImages">The sampled image descriptors.</param>
    /// <param name="StorageImages">The storage image descriptors.</param>
    /// <param name="Samplers">The sampler descriptors.</param>
    internal readonly record struct Sizes(int MaxSets, int UniformBuffers, int StorageBuffers, int SampledImages, int StorageImages, int Samplers)
    {
        /// <summary>Gets the backend's size (section 8): 256 sets, 256 uniform and 256 storage buffers, 512 sampled and 64 storage images, 256 samplers.</summary>
        public static Sizes Default => new(256, 256, 256, 512, 64, 256);

        /// <summary>Returns this size after checking every count is at least 1, as a pool needs.</summary>
        /// <returns>This size.</returns>
        /// <exception cref="ArgumentOutOfRangeException">A count is below 1.</exception>
        public Sizes Validated()
        {
            int smallest = Math.Min(Math.Min(Math.Min(MaxSets, UniformBuffers), Math.Min(StorageBuffers, SampledImages)), Math.Min(StorageImages, Samplers));
            ArgumentOutOfRangeException.ThrowIfLessThan(smallest, 1, "sizes");
            return this;
        }
    }

    /// <summary>Makes the native calls, so tests can observe them or script their results.</summary>
    internal interface INative
    {
        /// <summary>Calls <c>vkCreateDescriptorPool</c>.</summary>
        /// <param name="info">The pool's description; valid during the call only.</param>
        /// <param name="pool">Receives the pool.</param>
        /// <returns>The command's result.</returns>
        public VkResult CreatePool(VkDescriptorPoolCreateInfo* info, VkDescriptorPool* pool);

        /// <summary>Calls <c>vkDestroyDescriptorPool</c>.</summary>
        /// <param name="pool">The pool.</param>
        public void DestroyPool(VkDescriptorPool pool);

        /// <summary>Calls <c>vkResetDescriptorPool</c>.</summary>
        /// <param name="pool">The pool.</param>
        /// <returns>The command's result.</returns>
        public VkResult ResetPool(VkDescriptorPool pool);

        /// <summary>Calls <c>vkAllocateDescriptorSets</c>.</summary>
        /// <param name="info">The allocation's description; valid during the call only.</param>
        /// <param name="sets">Receives the sets.</param>
        /// <returns>The command's result.</returns>
        public VkResult AllocateSets(VkDescriptorSetAllocateInfo* info, VkDescriptorSet* sets);

        /// <summary>Calls <c>vkFreeDescriptorSets</c>.</summary>
        /// <param name="pool">The sets' pool.</param>
        /// <param name="count">The number of sets.</param>
        /// <param name="sets">The sets; valid during the call only.</param>
        /// <returns>The command's result.</returns>
        public VkResult FreeSets(VkDescriptorPool pool, int count, VkDescriptorSet* sets);
    }

    /// <summary>The real calls, through the device's raw function table.</summary>
    /// <param name="device">The live device.</param>
    /// <remarks>Sound: every member forwards the caller's pointers unchanged, and the caller keeps them valid for the call.</remarks>
    internal sealed class NativePools(Device device) : INative
    {
        /// <inheritdoc/>
        public VkResult CreatePool(VkDescriptorPoolCreateInfo* info, VkDescriptorPool* pool) =>
            device.PInvoke.vkCreateDescriptorPool.Invoke(device.Handle, info, null, pool);

        /// <inheritdoc/>
        public void DestroyPool(VkDescriptorPool pool) => device.PInvoke.vkDestroyDescriptorPool.Invoke(device.Handle, pool, null);

        /// <inheritdoc/>
        public VkResult ResetPool(VkDescriptorPool pool) => device.PInvoke.vkResetDescriptorPool.Invoke(device.Handle, pool, default);

        /// <inheritdoc/>
        public VkResult AllocateSets(VkDescriptorSetAllocateInfo* info, VkDescriptorSet* sets) =>
            device.PInvoke.vkAllocateDescriptorSets.Invoke(device.Handle, info, sets);

        /// <inheritdoc/>
        public VkResult FreeSets(VkDescriptorPool pool, int count, VkDescriptorSet* sets) =>
            device.PInvoke.vkFreeDescriptorSets.Invoke(device.Handle, pool, count, sets);
    }
}
