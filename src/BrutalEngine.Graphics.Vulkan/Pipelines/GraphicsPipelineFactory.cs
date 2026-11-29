using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Pipelines;

/// <summary>
/// Creates and destroys a device's graphics pipelines with dynamic rendering (docs/design/graphics-vulkan.md section 9,
/// "Graphics pipelines use dynamic rendering") through its <see cref="PipelineCache"/>, and keeps them in the graphics
/// pipeline kind's <see cref="ObjectTable{TEntry}"/>, as <c>IBackendDevice.CreateGraphicsPipeline</c> and <c>Destroy</c>
/// need.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Create"/> takes the layout and the stages' modules as the ids the caller resolved the description's
/// handles to (<see cref="Objects"/>), and checks the vertex buffers against the device's portability restrictions
/// (<see cref="VertexMapping.CheckPortability"/>): a restricted layout is <see cref="ErrorKind.Unsupported"/> before any
/// native call. So are color targets whose blend states or write masks differ (<see cref="IndependentBlendRequired"/>):
/// that needs the <c>independentBlend</c> feature, which the device doesn't enable. It then builds the whole create
/// info on the stack and calls <c>vkCreateGraphicsPipelines</c> with the device's pipeline cache through the device's
/// gate: an injected fault replaces the call, so nothing is created behind it.
/// </para>
/// <para>
/// There is no render pass: the color target formats and the depth format (<c>UNDEFINED</c> without a depth state; never
/// a stencil format, and a view mask of 0) go into a <c>VkPipelineRenderingCreateInfo</c> on the create info's
/// <c>pNext</c>. Viewport and scissor are the only dynamic states, one of each. Vertex buffer <c>n</c> is binding
/// <c>n</c>, its attributes in order after the earlier buffers'; topology, cull mode, front face, depth and blend states
/// map through the pipeline mappings, triangles are filled with a line width of 1, primitive restart and depth clamp,
/// bias and discard are off, and the sample count is the description's with no sample shading or alpha-to-coverage. A
/// pipeline with no depth state has no depth-stencil state; one with no fragment stage has only its vertex stage. Entry
/// point names are copied into NUL-terminated UTF-8, never cut. Arrays are on the stack up to
/// <see cref="StackBuffers"/> buffers, <see cref="StackAttributes"/> attributes and <see cref="StackTargets"/> targets,
/// and names up to <see cref="PipelineCache.StackNameBytes"/> bytes with the NUL; larger ones are copied into arrays.
/// </para>
/// <para>
/// Out of host or device memory is <see cref="ErrorKind.OutOfMemory"/>, a lost device <see cref="ErrorKind.Unavailable"/>
/// (and marked on the gate), and every other failure, the driver rejecting the shaders or the state,
/// <see cref="ErrorKind.InvalidData"/> (<see cref="VkCheck.Error"/>'s override for this call), each with the code. A
/// failure leaves nothing to destroy. The debug name is applied as <see cref="PipelineCache.Keep"/> says.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Create"/> allocates nothing once the table has a free
/// slot, unless an array or a name is larger than its stack buffer; <see cref="Destroy"/> allocates nothing.
/// </para>
/// </remarks>
internal sealed class GraphicsPipelineFactory
{
    /// <summary>The most vertex buffers whose bindings are built on the stack: the specification's minimum <c>maxVertexInputBindings</c>.</summary>
    internal const int StackBuffers = 16;

    /// <summary>The most vertex attributes built on the stack: the specification's minimum <c>maxVertexInputAttributes</c>.</summary>
    internal const int StackAttributes = 16;

    /// <summary>The most color targets whose formats and blend states are built on the stack; more are copied into arrays.</summary>
    internal const int StackTargets = 8;

    /// <summary>The message of <see cref="Create"/>'s error for color targets that blend differently.</summary>
    internal const string IndependentBlendRequired =
        "The color targets' blend states or write masks differ, which needs the independentBlend feature; the device doesn't enable it.";

    private readonly PipelineCache _cache;
    private readonly ObjectTable<ShaderModuleFactory.Entry> _modules;
    private readonly ObjectTable<PipelineLayoutFactory.Entry> _layouts;
    private readonly PortabilityRestrictions _portability;

    /// <summary>Creates the factory of a device.</summary>
    /// <param name="cache">The device's pipeline cache, which every creation uses; it outlives the factory.</param>
    /// <param name="modules">The device's shader module table (<see cref="ShaderModuleFactory.Table"/>).</param>
    /// <param name="layouts">The device's pipeline layout table (<see cref="PipelineLayoutFactory.Table"/>).</param>
    /// <param name="portability">The device's portability restrictions (<see cref="VulkanDeviceCore.Portability"/>).</param>
    /// <param name="table">The table pipelines are kept in, or <see langword="null"/> for a new one; tests pass a small one.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cache"/>, <paramref name="modules"/> or <paramref name="layouts"/> is <see langword="null"/>.</exception>
    public GraphicsPipelineFactory(PipelineCache cache, ObjectTable<ShaderModuleFactory.Entry> modules, ObjectTable<PipelineLayoutFactory.Entry> layouts, in PortabilityRestrictions portability, ObjectTable<PipelineCache.Entry>? table = null)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _modules = modules ?? throw new ArgumentNullException(nameof(modules));
        _layouts = layouts ?? throw new ArgumentNullException(nameof(layouts));
        _portability = portability;
        Table = table ?? new ObjectTable<PipelineCache.Entry>();
    }

    /// <summary>Gets the live graphics pipelines, by id.</summary>
    public ObjectTable<PipelineCache.Entry> Table { get; }

    /// <summary>Creates a graphics pipeline and keeps it in <see cref="Table"/>.</summary>
    /// <param name="description">The description, already validated by the front end.</param>
    /// <param name="objects">The backend ids of its layout and its stages' modules.</param>
    /// <returns>The pipeline's id, or the error, as the remarks give it.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="description"/> or an entry point (<c>description.Vertex.EntryPoint</c>,
    /// <c>description.Fragment.EntryPoint</c>) is <see langword="null"/>; checked before any native call.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// An id of <paramref name="objects"/> isn't a live object of its kind on this device (the fragment module only when
    /// the description has a fragment stage); checked before any native call.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A value isn't a member of its enum, or the sample count isn't 1, 2, 4, 8 or 16; checked before any native call.
    /// </exception>
    /// <exception cref="ObjectDisposedException">The pipeline cache is disposed; checked before any native call.</exception>
    /// <exception cref="InvalidOperationException">The table can't issue another id; the new pipeline is destroyed again.</exception>
    public unsafe Result<ulong> Create(GraphicsPipelineDescription description, in Objects objects)
    {
        ArgumentNullException.ThrowIfNull(description);
        VkPipelineLayout layout = PipelineCache.LayoutOf(_layouts, objects.Layout, "objects.Layout");
        VkShaderModule vertex = PipelineCache.ModuleOf(_modules, objects.Vertex, "objects.Vertex");
        VkShaderModule fragment = description.Fragment is null ? default : PipelineCache.ModuleOf(_modules, objects.Fragment, "objects.Fragment");
        ReadOnlySpan<VertexBufferLayout> buffers = description.VertexBuffers.Span;
        if (VertexMapping.CheckPortability(buffers, _portability).TryGetError(out EngineError restricted))
        {
            return restricted;
        }

        VkSampleCountFlags samples = description.SampleCount is 1 or 2 or 4 or 8 or 16
            ? (VkSampleCountFlags)description.SampleCount
            : throw new ArgumentOutOfRangeException(nameof(description), description.SampleCount, "The SampleCount must be 1, 2, 4, 8 or 16; the front end validates it.");
        int attributeCount = 0;
        foreach (VertexBufferLayout buffer in buffers)
        {
            attributeCount += buffer.Attributes.Length;
        }

        Span<VkVertexInputBindingDescription> bindings = buffers.Length <= StackBuffers ? stackalloc VkVertexInputBindingDescription[StackBuffers] : new VkVertexInputBindingDescription[buffers.Length];
        Span<VkVertexInputAttributeDescription> attributes = attributeCount <= StackAttributes ? stackalloc VkVertexInputAttributeDescription[StackAttributes] : new VkVertexInputAttributeDescription[attributeCount];
        int a = 0;
        for (int b = 0; b < buffers.Length; b++)
        {
            bindings[b] = new() { Binding = b, Stride = new ByteSize32((uint)buffers[b].Stride), InputRate = VertexMapping.ToInputRate(buffers[b].StepMode) };
            foreach (VertexAttribute attribute in buffers[b].Attributes.Span)
            {
                attributes[a++] = new() { Location = attribute.Location, Binding = b, Format = VertexMapping.ToFormat(attribute.Format), Offset = new ByteSize32((uint)attribute.Offset) };
            }
        }

        ReadOnlySpan<ColorTargetState> targets = description.ColorTargets.Span;
        Span<VkFormat> formats = targets.Length <= StackTargets ? stackalloc VkFormat[StackTargets] : new VkFormat[targets.Length];
        Span<VkPipelineColorBlendAttachmentState> blends = targets.Length <= StackTargets ? stackalloc VkPipelineColorBlendAttachmentState[StackTargets] : new VkPipelineColorBlendAttachmentState[targets.Length];
        for (int t = 0; t < targets.Length; t++)
        {
            formats[t] = FormatTable.ToVk(targets[t].Format);
            blends[t] = BlendMapping.ToVk(targets[t]);
            if (targets[t].Blend != targets[0].Blend || targets[t].WriteMask != targets[0].WriteMask)
            {
                return new EngineError(ErrorKind.Unsupported, IndependentBlendRequired);
            }
        }

        VkPipelineDepthStencilStateCreateInfo depth = description.Depth is { } depthState ? DepthMapping.Describe(depthState) : new();
        VkFormat depthFormat = description.Depth is { } target ? FormatTable.ToVk(target.Format) : VkFormat.Undefined;
        VkPrimitiveTopology topology = RasterMapping.ToTopology(description.Topology);
        VkCullModeFlags cull = RasterMapping.ToCullMode(description.Raster.CullMode);
        VkFrontFace front = RasterMapping.ToFrontFace(description.Raster.FrontFace);
        string vertexEntry = description.Vertex.EntryPoint;
        string fragmentEntry = description.Fragment is { } stage ? stage.EntryPoint : string.Empty;
        ArgumentNullException.ThrowIfNull(vertexEntry, "description.Vertex.EntryPoint");
        ArgumentNullException.ThrowIfNull(fragmentEntry, "description.Fragment.EntryPoint");
        int vertexBytes = PipelineCache.EntryPointBytes(vertexEntry);
        int fragmentBytes = PipelineCache.EntryPointBytes(fragmentEntry);
        Span<byte> vertexName = vertexBytes <= PipelineCache.StackNameBytes ? stackalloc byte[PipelineCache.StackNameBytes] : new byte[vertexBytes];
        Span<byte> fragmentName = fragmentBytes <= PipelineCache.StackNameBytes ? stackalloc byte[PipelineCache.StackNameBytes] : new byte[fragmentBytes];
        PipelineCache.WriteEntryPoint(vertexEntry, vertexName);
        PipelineCache.WriteEntryPoint(fragmentEntry, fragmentName);
        VkPipelineCache cache = _cache.Handle;
        VkDynamicState* dynamic = stackalloc VkDynamicState[] { VkDynamicState.Viewport, VkDynamicState.Scissor };
        VkPipelineShaderStageCreateInfo* stages = stackalloc VkPipelineShaderStageCreateInfo[2];
        VkPipeline pipeline = default;

        // Sound: every array is a stack local or an array fixed here, and every structure the create info points to is a
        // local of this frame, all valid for the whole call; the driver copies what it keeps.
        fixed (VkVertexInputBindingDescription* bindingArray = bindings)
        fixed (VkVertexInputAttributeDescription* attributeArray = attributes)
        fixed (VkFormat* formatArray = formats)
        fixed (VkPipelineColorBlendAttachmentState* blendArray = blends)
        fixed (byte* vertexPointer = vertexName, fragmentPointer = fragmentName)
        {
            stages[0] = new() { Stage = VkShaderStageFlags.VertexBit, Module = vertex, Name = vertexPointer };
            stages[1] = new() { Stage = VkShaderStageFlags.FragmentBit, Module = fragment, Name = fragmentPointer };
            VkPipelineVertexInputStateCreateInfo input = new()
            {
                VertexBindingDescriptionCount = buffers.Length,
                VertexBindingDescriptions = bindingArray,
                VertexAttributeDescriptionCount = attributeCount,
                VertexAttributeDescriptions = attributeArray,
            };
            VkPipelineInputAssemblyStateCreateInfo assembly = new() { Topology = topology };
            VkPipelineViewportStateCreateInfo viewport = new() { ViewportCount = 1, ScissorCount = 1 };
            VkPipelineRasterizationStateCreateInfo raster = new() { PolygonMode = VkPolygonMode.Fill, CullMode = cull, FrontFace = front, LineWidth = 1 };
            VkPipelineMultisampleStateCreateInfo multisample = new() { RasterizationSamples = samples };
            VkPipelineColorBlendStateCreateInfo blend = new() { AttachmentCount = targets.Length, Attachments = blendArray };
            VkPipelineDynamicStateCreateInfo dynamicState = new() { DynamicStateCount = 2, DynamicStates = dynamic };
            VkPipelineRenderingCreateInfo rendering = new() { ColorAttachmentCount = targets.Length, ColorAttachmentFormats = formatArray, DepthAttachmentFormat = depthFormat };
            VkGraphicsPipelineCreateInfo info = new()
            {
                Next = &rendering,
                StageCount = description.Fragment is null ? 1 : 2,
                Stages = stages,
                VertexInputState = &input,
                InputAssemblyState = &assembly,
                ViewportState = &viewport,
                RasterizationState = &raster,
                MultisampleState = &multisample,
                DepthStencilState = description.Depth is null ? null : &depth,
                ColorBlendState = &blend,
                DynamicState = &dynamicState,
                Layout = layout,
            };
            VkResult result = _cache.Gate.TryTakeFault(VulkanCall.CreateGraphicsPipelines, out VkResult injected)
                ? injected
                : _cache.Native.CreateGraphicsPipelines(cache, &info, &pipeline);
            if (_cache.Gate.Check(result, VulkanCall.CreateGraphicsPipelines).TryGetError(out EngineError error))
            {
                return error;
            }
        }

        return _cache.Keep(Table, new PipelineCache.Entry(pipeline, layout, description.DebugName));
    }

    /// <summary>Destroys a graphics pipeline (<c>vkDestroyPipeline</c>) and removes it from <see cref="Table"/>.</summary>
    /// <param name="id">The pipeline's id.</param>
    /// <returns>Whether <paramref name="id"/> was live; a stale or zero id destroys nothing.</returns>
    public bool Destroy(ulong id) => _cache.Destroy(Table, id);

    /// <summary>The backend ids a graphics pipeline description's handles resolved to.</summary>
    /// <param name="Layout">The pipeline layout's id.</param>
    /// <param name="Vertex">The vertex stage's module id.</param>
    /// <param name="Fragment">The fragment stage's module id; not read when the description has no fragment stage.</param>
    internal readonly record struct Objects(ulong Layout, ulong Vertex, ulong Fragment);
}
