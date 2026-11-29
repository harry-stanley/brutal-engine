using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Descriptors;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// Observes the descriptor pools' native calls on a scripted single device: logs each call with the pool it named,
/// copies each pool's description during the call, and scripts results, with made-up handles counting up from
/// <see cref="FirstHandle"/>. Allocations take their results from <see cref="AllocateResults"/> in order, then succeed.
/// </summary>
internal sealed unsafe class RecordingPools : PersistentPools.INative
{
    /// <summary>The first scripted handle.</summary>
    public const nint FirstHandle = 0x5000;

    private nint _nextHandle = FirstHandle;

    public Queue<VkResult> AllocateResults { get; } = new();

    public VkResult CreateResult { get; set; } = VkResult.Success;

    public VkResult ResetResult { get; set; } = VkResult.Success;

    public VkResult FreeResult { get; set; } = VkResult.Success;

    /// <summary>Gets every call in order, as its name and the pool handle it named (the pool created, for a creation).</summary>
    public List<(string Call, nint Pool)> Calls { get; } = [];

    /// <summary>Gets each creation's flags, set count, extension chain and descriptor counts, copied during the call.</summary>
    public List<(uint Flags, int MaxSets, nint Next, (VkDescriptorType Type, int Count)[] Sizes)> Created { get; } = [];

    /// <summary>Gets each allocation's set count, extension chain and layout.</summary>
    public List<(int Count, nint Next, VkDescriptorSetLayout Layout)> Allocations { get; } = [];

    /// <summary>Gets each free's set count and first set.</summary>
    public List<(int Count, VkDescriptorSet Set)> Freed { get; } = [];

    public int CallCount(string call) => Calls.FindAll(c => c.Call == call).Count;

    public VkResult CreatePool(VkDescriptorPoolCreateInfo* info, VkDescriptorPool* pool)
    {
        var sizes = new (VkDescriptorType, int)[info->PoolSizeCount];
        for (int i = 0; i < sizes.Length; i++)
        {
            sizes[i] = (info->PoolSizes[i].Type, info->PoolSizes[i].DescriptorCount);
        }

        // The flags are a VkFlags with no conversion: read at their explicit offset, 16
        // (Brutal.Vulkan/Generated/Structs/VkDescriptorPoolCreateInfo.gen.cs). Sound: inside the caller's structure.
        Created.Add((*(uint*)((byte*)info + 16), info->MaxSets, (nint)info->Next, sizes));
        nint handle = CreateResult == VkResult.Success ? _nextHandle++ : 0;
        Calls.Add(("create", handle));
        if (CreateResult == VkResult.Success)
        {
            *pool = new VkDescriptorPool(handle);
        }

        return CreateResult;
    }

    public void DestroyPool(VkDescriptorPool pool) => Calls.Add(("destroy", pool.VkHandle));

    public VkResult ResetPool(VkDescriptorPool pool)
    {
        Calls.Add(("reset", pool.VkHandle));
        return ResetResult;
    }

    public VkResult AllocateSets(VkDescriptorSetAllocateInfo* info, VkDescriptorSet* sets)
    {
        Calls.Add(("allocate", info->DescriptorPool.VkHandle));
        Allocations.Add((info->DescriptorSetCount, (nint)info->Next, *info->SetLayouts));
        VkResult result = AllocateResults.Count > 0 ? AllocateResults.Dequeue() : VkResult.Success;

        // A failed call leaves a non-null set behind, so code that trusts the out-parameter on failure shows.
        *sets = new VkDescriptorSet(result == VkResult.Success ? _nextHandle++ : 0x7777);
        return result;
    }

    public VkResult FreeSets(VkDescriptorPool pool, int count, VkDescriptorSet* sets)
    {
        Calls.Add(("free", pool.VkHandle));
        Freed.Add((count, *sets));
        return FreeResult;
    }
}
