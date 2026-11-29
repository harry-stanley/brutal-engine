using System;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Descriptors;

namespace BrutalEngine.Graphics.Vulkan.Tests.Descriptors;

/// <summary>
/// Forwards the descriptor pools' calls to a real device's table and counts each kind, allocating nothing, so GPU rows can
/// assert how many native calls ran (in an allocation window too). <see cref="Script"/> replaces the next allocations'
/// results without calling the driver, which forces exhaustion on drivers that never report it (lavapipe), and
/// <see cref="OnCreate"/> runs after each pool creation, so a row can arm a fault for the retry that follows it.
/// </summary>
internal sealed unsafe class ForwardingPools(Device device) : PersistentPools.INative
{
    private readonly PersistentPools.NativePools _inner = new(device);
    private VkResult[] _script = [];
    private int _scripted;

    public int Creates { get; private set; }

    public int Destroys { get; private set; }

    public int Resets { get; private set; }

    public int Allocates { get; private set; }

    public int Frees { get; private set; }

    public Action? OnCreate { get; set; }

    /// <summary>Sets the results the next allocations return instead of calling the driver; <c>SUCCESS</c> forwards.</summary>
    public void Script(params VkResult[] results)
    {
        _script = results;
        _scripted = 0;
    }

    public VkResult CreatePool(VkDescriptorPoolCreateInfo* info, VkDescriptorPool* pool)
    {
        Creates++;
        VkResult result = _inner.CreatePool(info, pool);
        OnCreate?.Invoke();
        return result;
    }

    public void DestroyPool(VkDescriptorPool pool)
    {
        Destroys++;
        _inner.DestroyPool(pool);
    }

    public VkResult ResetPool(VkDescriptorPool pool)
    {
        Resets++;
        return _inner.ResetPool(pool);
    }

    public VkResult AllocateSets(VkDescriptorSetAllocateInfo* info, VkDescriptorSet* sets)
    {
        Allocates++;
        VkResult scripted = _scripted < _script.Length ? _script[_scripted++] : VkResult.Success;
        return scripted == VkResult.Success ? _inner.AllocateSets(info, sets) : scripted;
    }

    public VkResult FreeSets(VkDescriptorPool pool, int count, VkDescriptorSet* sets)
    {
        Frees++;
        return _inner.FreeSets(pool, count, sets);
    }
}
