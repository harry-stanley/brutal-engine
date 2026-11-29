using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Resources;

/// <summary>
/// Observes the view and sampler factories' native calls: counts each creation and copies what it was given while its
/// pointers are valid, then either forwards it to the real calls (<see cref="Views"/>, <see cref="Samplers"/>) or scripts
/// it: <see cref="CreateResult"/>, and on success a made-up handle counting up from 0x2000.
/// </summary>
internal sealed unsafe class RecordingViews : ViewFactory.INative, SamplerFactory.INative
{
    private nint _nextHandle = 0x2000;

    /// <summary>Gets the real view calls to forward to, or <see langword="null"/> to script them.</summary>
    public ViewFactory.INative? Views { get; init; }

    /// <summary>Gets the real sampler calls to forward to, or <see langword="null"/> to script them.</summary>
    public SamplerFactory.INative? Samplers { get; init; }

    /// <summary>Gets the scripted result of both creations.</summary>
    public VkResult CreateResult { get; init; } = VkResult.Success;

    public int CreateCalls { get; private set; }

    public VkImageViewCreateInfo LastView { get; private set; }

    public VkSamplerCreateInfo LastSampler { get; private set; }

    /// <summary>Gets the raw handle the last creation wrote.</summary>
    public nint LastCreated { get; private set; }

    public List<nint> Destroyed { get; } = [];

    public List<(VkObjectType Type, ulong Handle, string Name)> ObjectNames { get; } = [];

    public VkResult CreateImageView(VkImageViewCreateInfo* info, VkImageView* view)
    {
        CreateCalls++;
        LastView = *info;
        VkResult result = Views?.CreateImageView(info, view) ?? CreateResult;
        if (Views is null && result == VkResult.Success)
        {
            *view = new VkImageView(_nextHandle++);
        }

        LastCreated = view->VkHandle;
        return result;
    }

    public void DestroyImageView(VkImageView view)
    {
        Destroyed.Add(view.VkHandle);
        Views?.DestroyImageView(view);
    }

    public VkResult CreateSampler(VkSamplerCreateInfo* info, VkSampler* sampler)
    {
        CreateCalls++;
        LastSampler = *info;
        VkResult result = Samplers?.CreateSampler(info, sampler) ?? CreateResult;
        if (Samplers is null && result == VkResult.Success)
        {
            *sampler = new VkSampler(_nextHandle++);
        }

        LastCreated = sampler->VkHandle;
        return result;
    }

    public void DestroySampler(VkSampler sampler)
    {
        Destroyed.Add(sampler.VkHandle);
        Samplers?.DestroySampler(sampler);
    }

    public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info)
    {
        ObjectNames.Add((info->ObjectType, (ulong)info->ObjectHandle, RecordingBuffers.Read(info->ObjectName)));
        return ((DebugNames.INamer?)Views ?? Samplers)?.SetName(info) ?? VkResult.Success;
    }
}
