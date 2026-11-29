using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Observes the set layout and pipeline layout factories' native calls: counts each one and copies what it was given
/// while its pointers are valid, then scripts it, with made-up handles counting up from <see cref="FirstHandle"/>.
/// </summary>
internal sealed unsafe class RecordingLayouts : SetLayoutFactory.INative, PipelineLayoutFactory.INative
{
    /// <summary>The first scripted handle.</summary>
    public const nint FirstHandle = 0x3000;

    private nint _nextHandle = FirstHandle;

    /// <summary>Gets the scripted result of both creations.</summary>
    public VkResult Result { get; init; } = VkResult.Success;

    public int CreateCalls { get; private set; }

    /// <summary>Gets the last set layout creation's flags, extension chain and binding count.</summary>
    public (uint Flags, nint Next, int Count) LastSetHeader { get; private set; }

    /// <summary>Gets the bindings the last set layout creation was given, copied during the call.</summary>
    public VkDescriptorSetLayoutBinding[] LastBindings { get; private set; } = [];

    /// <summary>Gets the last pipeline layout creation's flags, extension chain and set layout count.</summary>
    public (uint Flags, nint Next, int Count) LastPipelineHeader { get; private set; }

    /// <summary>Gets the set layouts the last pipeline layout creation was given, copied during the call.</summary>
    public VkDescriptorSetLayout[] LastSets { get; private set; } = [];

    /// <summary>Gets the push-constant ranges the last pipeline layout creation was given, and whether its pointer was null.</summary>
    public (VkPushConstantRange[] Ranges, bool Null) LastRanges { get; private set; } = ([], true);

    public List<VkDescriptorSetLayout> CreatedSets { get; } = [];

    public VkPipelineLayout LastPipelineLayout { get; private set; }

    public List<ulong> Destroyed { get; } = [];

    /// <summary>Gets the names given to Vulkan, with their object types and handles.</summary>
    public List<(VkObjectType Type, ulong Handle, string Name)> ObjectNames { get; } = [];

    public VkResult CreateSetLayout(VkDescriptorSetLayoutCreateInfo* info, VkDescriptorSetLayout* layout)
    {
        CreateCalls++;

        // The flags are a VkFlags with no conversion: read at their explicit offset, 16
        // (Brutal.Vulkan/Generated/Structs/VkDescriptorSetLayoutCreateInfo.gen.cs). Sound: inside the caller's structure.
        LastSetHeader = (*(uint*)((byte*)info + 16), (nint)info->Next, info->BindingCount);
        LastBindings = new ReadOnlySpan<VkDescriptorSetLayoutBinding>(info->Bindings, info->BindingCount).ToArray();
        if (Result == VkResult.Success)
        {
            *layout = new VkDescriptorSetLayout(_nextHandle++);
            CreatedSets.Add(*layout);
        }

        return Result;
    }

    public VkResult CreatePipelineLayout(VkPipelineLayoutCreateInfo* info, VkPipelineLayout* layout)
    {
        CreateCalls++;

        // As above, at offset 16 (Brutal.Vulkan/Generated/Structs/VkPipelineLayoutCreateInfo.gen.cs).
        LastPipelineHeader = (*(uint*)((byte*)info + 16), (nint)info->Next, info->SetLayoutCount);
        LastSets = new ReadOnlySpan<VkDescriptorSetLayout>(info->SetLayouts, info->SetLayoutCount).ToArray();
        LastRanges = (new ReadOnlySpan<VkPushConstantRange>(info->PushConstantRanges, info->PushConstantRangeCount).ToArray(), info->PushConstantRanges == null);
        if (Result == VkResult.Success)
        {
            *layout = new VkPipelineLayout(_nextHandle++);
            LastPipelineLayout = *layout;
        }

        return Result;
    }

    public void DestroySetLayout(VkDescriptorSetLayout layout) => Destroyed.Add((ulong)layout.VkHandle);

    public void DestroyPipelineLayout(VkPipelineLayout layout) => Destroyed.Add((ulong)layout.VkHandle);

    public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info)
    {
        ObjectNames.Add((info->ObjectType, (ulong)info->ObjectHandle, RecordingBuffers.Read(info->ObjectName)));
        return VkResult.Success;
    }
}
