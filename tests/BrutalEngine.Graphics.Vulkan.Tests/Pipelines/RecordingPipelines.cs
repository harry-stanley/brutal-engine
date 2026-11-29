using System;
using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Tests.Resources;

namespace BrutalEngine.Graphics.Vulkan.Tests.Pipelines;

/// <summary>
/// Observes the pipeline cache's and factories' native calls: counts each one, records the cache every creation was
/// given, and copies the whole create info while its pointers are valid, then either forwards it to <see cref="Inner"/>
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

    /// <summary>Gets or sets the scripted result of both pipeline creations.</summary>
    public VkResult Result { get; set; } = VkResult.Success;

    public int CacheCreateCalls { get; private set; }

    /// <summary>Gets the last cache creation's description, copied during the call.</summary>
    public VkPipelineCacheCreateInfo LastCacheInfo { get; private set; }

    public VkPipelineCache CreatedCache { get; private set; }

    public List<VkPipelineCache> DestroyedCaches { get; } = [];

    public int GraphicsCalls { get; private set; }

    public int ComputeCalls { get; private set; }

    /// <summary>Gets the cache each pipeline creation was given, in call order, graphics and compute together.</summary>
    public List<VkPipelineCache> CachesGiven { get; } = [];

    /// <summary>Gets the last graphics creation's create info and everything it pointed to, copied during the call.</summary>
    public GraphicsCall? LastGraphics { get; private set; }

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

    public VkResult CreateGraphicsPipelines(VkPipelineCache cache, VkGraphicsPipelineCreateInfo* info, VkPipeline* pipeline)
    {
        GraphicsCalls++;
        if (Copies)
        {
            CachesGiven.Add(cache);
            LastGraphics = GraphicsCall.Copy(info);
        }

        return Finish(Inner?.CreateGraphicsPipelines(cache, info, pipeline), pipeline);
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

    /// <summary>
    /// A graphics create info and copies of everything it points to. Pointer fields of the copied structures are dangling
    /// once the call returns: read only their scalars and whether they were null.
    /// </summary>
    internal sealed class GraphicsCall
    {
        public VkGraphicsPipelineCreateInfo Info { get; private init; }

        /// <summary>Gets the create info's flags, read at offset 16 (a VkFlags with no conversion).</summary>
        public uint Flags { get; private init; }

        public VkPipelineRenderingCreateInfo Rendering { get; private init; }

        public VkFormat[] ColorFormats { get; private init; } = [];

        public (VkShaderStageFlags Stage, VkShaderModule Module, string Name, uint Flags, nint Next, nint Specialization)[] Stages { get; private init; } = [];

        public VkPipelineVertexInputStateCreateInfo VertexInput { get; private init; }

        public VkVertexInputBindingDescription[] Bindings { get; private init; } = [];

        public VkVertexInputAttributeDescription[] Attributes { get; private init; } = [];

        public VkPipelineInputAssemblyStateCreateInfo Assembly { get; private init; }

        public VkPipelineViewportStateCreateInfo Viewport { get; private init; }

        public VkPipelineRasterizationStateCreateInfo Raster { get; private init; }

        public VkPipelineMultisampleStateCreateInfo Multisample { get; private init; }

        /// <summary>Gets the depth-stencil state, or <see langword="null"/> when its pointer was null.</summary>
        public VkPipelineDepthStencilStateCreateInfo? Depth { get; private init; }

        public VkPipelineColorBlendStateCreateInfo Blend { get; private init; }

        public VkPipelineColorBlendAttachmentState[] BlendAttachments { get; private init; } = [];

        public VkPipelineDynamicStateCreateInfo Dynamic { get; private init; }

        public VkDynamicState[] DynamicStates { get; private init; } = [];

        /// <summary>Gets the first 4 bytes (sType) of every structure the create info points to, by name.</summary>
        public Dictionary<string, int> Types { get; } = [];

        /// <summary>Gets the flags word at offset 16 of every state structure, by name (all must be zero).</summary>
        public Dictionary<string, uint> StateFlags { get; } = [];

        public static GraphicsCall Copy(VkGraphicsPipelineCreateInfo* info)
        {
            // Sound: every pointer is the caller's, valid during the call; counts bound every array read.
            var rendering = (VkPipelineRenderingCreateInfo*)info->Next;
            var call = new GraphicsCall
            {
                Info = *info,
                Flags = *(uint*)((byte*)info + 16),
                Rendering = rendering == null ? default : *rendering,
                ColorFormats = rendering == null ? [] : new ReadOnlySpan<VkFormat>(rendering->ColorAttachmentFormats, rendering->ColorAttachmentCount).ToArray(),
                Stages = CopyStages(info),
                VertexInput = *info->VertexInputState,
                Bindings = new ReadOnlySpan<VkVertexInputBindingDescription>(info->VertexInputState->VertexBindingDescriptions, info->VertexInputState->VertexBindingDescriptionCount).ToArray(),
                Attributes = new ReadOnlySpan<VkVertexInputAttributeDescription>(info->VertexInputState->VertexAttributeDescriptions, info->VertexInputState->VertexAttributeDescriptionCount).ToArray(),
                Assembly = *info->InputAssemblyState,
                Viewport = *info->ViewportState,
                Raster = *info->RasterizationState,
                Multisample = *info->MultisampleState,
                Depth = info->DepthStencilState == null ? null : *info->DepthStencilState,
                Blend = *info->ColorBlendState,
                BlendAttachments = new ReadOnlySpan<VkPipelineColorBlendAttachmentState>(info->ColorBlendState->Attachments, info->ColorBlendState->AttachmentCount).ToArray(),
                Dynamic = *info->DynamicState,
                DynamicStates = new ReadOnlySpan<VkDynamicState>(info->DynamicState->DynamicStates, info->DynamicState->DynamicStateCount).ToArray(),
            };
            call.Note("rendering", rendering);
            call.Note("vertexInput", info->VertexInputState);
            call.Note("assembly", info->InputAssemblyState);
            call.Note("viewport", info->ViewportState);
            call.Note("raster", info->RasterizationState);
            call.Note("multisample", info->MultisampleState);
            call.Note("depth", info->DepthStencilState);
            call.Note("blend", info->ColorBlendState);
            call.Note("dynamic", info->DynamicState);
            return call;
        }

        private static (VkShaderStageFlags, VkShaderModule, string, uint, nint, nint)[] CopyStages(VkGraphicsPipelineCreateInfo* info)
        {
            var stages = new (VkShaderStageFlags, VkShaderModule, string, uint, nint, nint)[info->StageCount];
            for (int i = 0; i < stages.Length; i++)
            {
                VkPipelineShaderStageCreateInfo* stage = info->Stages + i;
                stages[i] = (stage->Stage, stage->Module, RecordingBuffers.Read(stage->Name), *(uint*)((byte*)stage + 16), (nint)stage->Next, (nint)stage->SpecializationInfo);
            }

            return stages;
        }

        // The sType at offset 0 and, except for the rendering info (whose offset 16 is its view mask), the flags at 16.
        private void Note(string name, void* structure)
        {
            if (structure != null)
            {
                Types[name] = *(int*)structure;
                if (name != "rendering")
                {
                    StateFlags[name] = *(uint*)((byte*)structure + 16);
                }
            }
        }
    }
}
