using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Timing;

namespace BrutalEngine.Graphics.Vulkan.Tests.Timing;

/// <summary>
/// A query-pool seam that records every call and answers from a script: each created pool gets the next handle from
/// 0x5100, and <c>vkGetQueryPoolResults</c> copies <see cref="Results"/> into the caller's memory and returns
/// <see cref="ResultCode"/> (only on <c>SUCCESS</c> does it write).
/// </summary>
internal sealed unsafe class ScriptedQueries : QueryPools.INative
{
    private long _next = 0x5100;

    /// <summary>Gets each creation's query type and count, in order.</summary>
    public List<(VkQueryType Type, int Count, VkQueryPool Pool)> Created { get; } = [];

    public List<VkQueryPool> Destroyed { get; } = [];

    public List<(VkCommandBuffer Commands, VkQueryPool Pool, int First, int Count)> Resets { get; } = [];

    public List<Read> Reads { get; } = [];

    /// <summary>Gets or sets what a successful read writes, from query 0.</summary>
    public ulong[] Results { get; set; } = [];

    public VkResult ResultCode { get; set; } = VkResult.Success;

    public VkResult CreatePool(VkQueryPoolCreateInfo* info, VkQueryPool* pool)
    {
        *pool = new VkQueryPool(unchecked((nint)_next++));
        Created.Add((info->QueryType, info->QueryCount, *pool));
        return VkResult.Success;
    }

    public void DestroyPool(VkQueryPool pool) => Destroyed.Add(pool);

    public void ResetQueries(VkCommandBuffer commands, VkQueryPool pool, int first, int count) => Resets.Add((commands, pool, first, count));

    public VkResult GetResults(VkQueryPool pool, int first, int count, nuint dataSize, void* data, ulong stride, VkQueryResultFlags flags)
    {
        Reads.Add(new Read(pool, first, count, dataSize, stride, flags));
        if (ResultCode == VkResult.Success)
        {
            Results.AsSpan(0, count).CopyTo(new Span<ulong>(data, count));
        }

        return ResultCode;
    }

    public sealed record Read(VkQueryPool Pool, int First, int Count, nuint DataSize, ulong Stride, VkQueryResultFlags Flags);
}
