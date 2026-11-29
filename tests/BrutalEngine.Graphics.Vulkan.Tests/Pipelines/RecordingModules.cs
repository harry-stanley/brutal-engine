using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Observes the shader module factory's native calls: counts each one and copies what it was given while its pointers
/// are valid (the code bytes and whether they started on a 4-byte boundary), then either forwards it to
/// <see cref="Inner"/> (the real calls) or scripts it, with made-up handles counting up from <see cref="FirstHandle"/>.
/// </summary>
internal sealed unsafe class RecordingModules : ShaderModuleFactory.INative
{
    /// <summary>The first scripted handle.</summary>
    public const nint FirstHandle = 0x2000;

    private nint _nextHandle = FirstHandle;

    /// <summary>Gets the real calls to forward to, or <see langword="null"/> to script them.</summary>
    public ShaderModuleFactory.INative? Inner { get; init; }

    /// <summary>Gets the scripted result of <c>vkCreateShaderModule</c>.</summary>
    public VkResult Result { get; init; } = VkResult.Success;

    public int CreateCalls { get; private set; }

    /// <summary>Gets the code the last creation was given, copied during the call.</summary>
    public byte[] LastCode { get; private set; } = [];

    /// <summary>Gets whether the last creation's code pointer was on a 4-byte boundary.</summary>
    public bool LastCodeAligned { get; private set; }

    /// <summary>Gets the last creation's code pointer.</summary>
    public nint LastCodePointer { get; private set; }

    /// <summary>Gets the last creation's flags and extension chain, which must be zero and null.</summary>
    public (uint Flags, nint Next) LastHeader { get; private set; }

    public VkShaderModule LastCreated { get; private set; }

    public List<VkShaderModule> Destroyed { get; } = [];

    /// <summary>Gets the names given to Vulkan, with their object types and handles.</summary>
    public List<(VkObjectType Type, ulong Handle, string Name)> ObjectNames { get; } = [];

    public VkResult CreateShaderModule(VkShaderModuleCreateInfo* info, VkShaderModule* module)
    {
        CreateCalls++;
        LastCode = new ReadOnlySpan<byte>(info->Code, checked((int)info->CodeSize.Value)).ToArray();
        LastCodeAligned = ((nint)info->Code & 3) == 0;
        LastCodePointer = (nint)info->Code;
        // The flags are a VkFlags with no conversion: read at their explicit offset, 16
        // (Brutal.Vulkan/Generated/Structs/VkShaderModuleCreateInfo.gen.cs). Sound: inside the caller's structure.
        LastHeader = (*(uint*)((byte*)info + 16), (nint)info->Next);
        VkResult result;
        if (Inner is not null)
        {
            result = Inner.CreateShaderModule(info, module);
        }
        else
        {
            result = Result;
            if (result == VkResult.Success)
            {
                *module = new VkShaderModule(_nextHandle++);
            }
        }

        LastCreated = *module;
        return result;
    }

    public void DestroyShaderModule(VkShaderModule module)
    {
        Destroyed.Add(module);
        Inner?.DestroyShaderModule(module);
    }

    public VkResult SetName(VkDebugUtilsObjectNameInfoEXT* info)
    {
        ObjectNames.Add((info->ObjectType, (ulong)info->ObjectHandle, RecordingBuffers.Read(info->ObjectName)));
        return Inner?.SetName(info) ?? VkResult.Success;
    }
}
