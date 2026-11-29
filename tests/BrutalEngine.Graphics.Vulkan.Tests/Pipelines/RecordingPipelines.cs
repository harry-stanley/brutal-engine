using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Observes the pipeline cache's and factory's native calls: counts each one, records the cache every creation was
/// given, and copies the create info while its pointers are valid, then either forwards it to <see cref="Inner"/>
/// (the real calls) or scripts it, with made-up handles counting up from <see cref="FirstHandle"/>.
/// </summary>
internal sealed unsafe class RecordingPipelines : PipelineCache.INative
{
    /// <summary>The first scripted handle.</summary>
    public const nint FirstHandle = 0x4000;

    private nint _nextHandle = FirstHandle;

    /// <summary>Gets the real calls to forward to, or <see langword="null"/> to script them.</summary>
    public PipelineCache.INative? Inner { get; init; }

    /// <summary>Gets the scripted result of <c>vkCreatePipelineCache</c>.</summary>
    public VkResult CacheResult { get; init; } = VkResult.Success;

    /// <summary>
    /// Gets whether calls are copied and names recorded; without it the seam only counts and scripts, allocating nothing,
    /// for the allocation tests.
    /// </summary>
    public bool Copies { get; init; } = true;

    /// <summary>Gets or sets the scripted result of pipeline creation.</summary>
    public VkResult Result { get; set; } = VkResult.Success;

    public int CacheCreateCalls { get; private set; }

    /// <summary>Gets the last cache creation's description, copied during the call.</summary>
    public VkPipelineCacheCreateInfo LastCacheInfo { get; private set; }

    public VkPipelineCache CreatedCache { get; private set; }

    public List<VkPipelineCache> DestroyedCaches { get; } = [];

    public int ComputeCalls { get; private set; }

    /// <summary>Gets the cache each pipeline creation was given, in call order.</summary>
    public List<VkPipelineCache> CachesGiven { get; } = [];

    /// <summary>Gets the last compute creation's create info and entry point name, copied during the call.</summary>
    public (VkComputePipelineCreateInfo Info, string Name, uint Flags, uint StageFlags)? LastCompute { get; private set; }

    public VkPipeline LastCreated { get; private set; }

    public List<VkPipeline> Destroyed { get; } = [];

    /// <summary>Gets the names given to Vulkan, with their object types and handles.</summary>
    public List<(VkObjectType Type, ulong Handle, string Name)> ObjectNames { get; } = [];

    public VkResult CreatePipelineCache(VkPipelineCacheCreateInfo* info, VkPipelineCache* cache)
    {
        CacheCreateCalls++;
        LastCacheInfo = *info;
        VkResult result = Inner?.CreatePipelineCache(info, cache) ?? CacheResult;
        if (Inner is null && result == VkResult.Success)
        {
            *cache = new VkPipelineCache(_nextHandle++);
        }

        CreatedCache = *cache;
        return result;
    }

    public void DestroyPipelineCache(VkPipelineCache cache)
    {
        DestroyedCaches.Add(cache);
        Inner?.DestroyPipelineCache(cache);
    }

    public VkResult CreateComputePipelines(VkPipelineCache cache, VkComputePipelineCreateInfo* info, VkPipeline* pipeline)
    {
        ComputeCalls++;
        if (!Copies)
        {
            return Finish(Inner?.CreateComputePipelines(cache, info, pipeline), pipeline);
        }

        CachesGiven.Add(cache);

        // The flags are VkFlags with no conversion: read at their explicit offsets, 16 in the create info and 16 + 4 in
        // its stage, which starts at 24 (Brutal.Vulkan/Generated/Structs/VkComputePipelineCreateInfo.gen.cs and
        // VkPipelineShaderStageCreateInfo.gen.cs). Sound: inside the caller's structure.
        LastCompute = (*info, RecordingBuffers.Read(info->Stage.Name), *(uint*)((byte*)info + 16), *(uint*)((byte*)info + 24 + 16));
        return Finish(Inner?.CreateComputePipelines(cache, info, pipeline), pipeline);
    }

    public void DestroyPipeline(VkPipeline pipeline)
    {
        if (Copies)
        {
            Destroyed.Add(pipeline);
        }

        Inner?.DestroyPipeline(pipeline);
    }

    public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info)
    {
        if (Copies)
        {
            ObjectNames.Add((info->ObjectType, (ulong)info->ObjectHandle, RecordingBuffers.Read(info->ObjectName)));
        }

        return Inner?.SetName(info) ?? VkResult.Success;
    }

    private VkResult Finish(VkResult? forwarded, VkPipeline* pipeline)
    {
        VkResult result = forwarded ?? Result;
        if (forwarded is null && result == VkResult.Success)
        {
            *pipeline = new VkPipeline(_nextHandle++);
        }

        LastCreated = *pipeline;
        return result;
    }
}
