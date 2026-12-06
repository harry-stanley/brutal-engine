using System;
using System.Linq;

namespace BrutalEngine.Graphics.Tests.Passes;

/// <summary>
/// The objects the pass tests record with, made on one device: attachments, resources, layouts, pipelines, bind groups
/// and labels. The main pass renders to <see cref="ColorView"/> and <see cref="DepthView"/>; <see cref="Pipeline"/>
/// targets exactly those and declares one vertex buffer, with <see cref="Layout"/>'s two groups (a sampled texture and a
/// sampler at index 0, a uniform buffer at index 1) and 16 push-constant bytes. Past that fixed shape: a pipeline with
/// two vertex buffers, a three-group layout, a layout whose one group holds two textures, and a group that samples the
/// color attachment.
/// </summary>
internal sealed class PassKit
{
    public const int PushBytes = 16;

    // The SPIR-V magic number as little-endian bytes, then the version word for SPIR-V 1.6.
    private static readonly byte[] _spirV = [0x03, 0x02, 0x23, 0x07, 0x00, 0x06, 0x01, 0x00];

    private readonly ColorAttachment[] _colors;

    public PassKit(GraphicsDevice device)
    {
        Device = device;
        Color = Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget | TextureUsage.Sampled, "color");
        ColorView = device.GetDefaultView(Color);
        SecondColorView = device.GetDefaultView(Texture(TextureFormat.Rgba8Unorm, TextureUsage.ColorTarget, "second color"));
        Depth = Texture(TextureFormat.Depth32Float, TextureUsage.DepthStencilTarget | TextureUsage.Sampled, "depth");
        DepthView = device.GetDefaultView(Depth);
        Sampled = Texture(TextureFormat.Rgba8Unorm, TextureUsage.Sampled, "sampled");
        SampledView = device.GetDefaultView(Sampled);
        Sampler = device.CreateSampler(new SamplerDescription { DebugName = "sampler" }).Value;
        Vertices = Buffer(BufferUsage.Vertex, "vertices");
        Indices = Buffer(BufferUsage.Index, "indices");
        Uniforms = Buffer(BufferUsage.Uniform, "uniforms");
        Copies = Buffer(BufferUsage.CopySource | BufferUsage.CopyDestination, "copies");
        TextureLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Fragment | ShaderStages.Compute, BindingType.SampledTexture),
                new(1, ShaderStages.Fragment | ShaderStages.Compute, BindingType.Sampler),
            },
        }).Value;
        UniformLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Vertex | ShaderStages.Compute, BindingType.UniformBuffer) },
        }).Value;
        Layout = PipelineLayout("layout");
        OtherLayout = PipelineLayout("other layout");
        Module = device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, _spirV) } }).Value;
        Pipeline = Graphics(Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "pipeline");
        Sibling = Graphics(Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "sibling");
        Stranger = Graphics(OtherLayout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "stranger");
        TwoVertexPipeline = Graphics(Layout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "two vertex buffers", vertexBuffers: 2);
        WideLayout = PipelineLayout("wide layout", TextureLayout, UniformLayout, UniformLayout);
        WidePipeline = Graphics(WideLayout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "wide");
        DualTextureLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture), new(1, ShaderStages.Fragment, BindingType.SampledTexture) },
        }).Value;
        DualLayout = PipelineLayout("dual layout", DualTextureLayout);
        DualPipeline = Graphics(DualLayout, [TextureFormat.Rgba8Unorm], TextureFormat.Depth32Float, "dual");
        Compute = device.CreateComputePipeline(new ComputePipelineDescription { Layout = Layout, Compute = new(Module, "main"), DebugName = "compute" }).Value;
        OtherCompute = device.CreateComputePipeline(new ComputePipelineDescription { Layout = OtherLayout, Compute = new(Module, "main"), DebugName = "other compute" }).Value;
        Textures = TextureGroup(SampledView, "textures");
        AttachmentGroup = TextureGroup(ColorView, "attachment group");
        UniformGroup = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = UniformLayout,
            Entries = new[] { BindGroupEntry.FromBuffer(0, new BufferBinding(Uniforms, 0, 256)) },
            DebugName = "uniform group",
        }).Value;
        Label = device.CreateDebugLabel("Main pass");
        Inner = device.CreateDebugLabel("Inner group");
        _colors = [new ColorAttachment(ColorView, LoadOp.Clear, StoreOp.Store, new ColorValue(0.25f, 0.5f, 0.75f, 1))];
        FrameEntries = [BindGroupEntry.FromTexture(0, SampledView), BindGroupEntry.FromSampler(1, Sampler)];
    }

    /// <summary>The entries of a <see cref="TextureLayout"/> group sampling <see cref="SampledView"/>, made once.</summary>
    public BindGroupEntry[] FrameEntries { get; }

    public GraphicsDevice Device { get; }

    public TextureHandle Color { get; }

    public TextureViewHandle ColorView { get; }

    /// <summary>A second color target of <see cref="ColorView"/>'s format and size.</summary>
    public TextureViewHandle SecondColorView { get; }

    public TextureHandle Depth { get; }

    public TextureViewHandle DepthView { get; }

    public TextureHandle Sampled { get; }

    public TextureViewHandle SampledView { get; }

    public SamplerHandle Sampler { get; }

    public BufferHandle Vertices { get; }

    public BufferHandle Indices { get; }

    public BufferHandle Uniforms { get; }

    public BufferHandle Copies { get; }

    public BindGroupLayoutHandle TextureLayout { get; }

    public BindGroupLayoutHandle UniformLayout { get; }

    public PipelineLayoutHandle Layout { get; }

    public PipelineLayoutHandle OtherLayout { get; }

    public ShaderModuleHandle Module { get; }

    public GraphicsPipelineHandle Pipeline { get; }

    public GraphicsPipelineHandle Sibling { get; }

    public GraphicsPipelineHandle Stranger { get; }

    public GraphicsPipelineHandle TwoVertexPipeline { get; }

    /// <summary>A pipeline layout of three groups: <see cref="TextureLayout"/>, then <see cref="UniformLayout"/> twice.</summary>
    public PipelineLayoutHandle WideLayout { get; }

    public GraphicsPipelineHandle WidePipeline { get; }

    /// <summary>A bind group layout of two sampled textures.</summary>
    public BindGroupLayoutHandle DualTextureLayout { get; }

    public PipelineLayoutHandle DualLayout { get; }

    public GraphicsPipelineHandle DualPipeline { get; }

    public ComputePipelineHandle Compute { get; }

    public ComputePipelineHandle OtherCompute { get; }

    public BindGroupHandle Textures { get; }

    public BindGroupHandle UniformGroup { get; }

    /// <summary>A persistent <see cref="TextureLayout"/> group sampling <see cref="ColorView"/>, the main pass's attachment.</summary>
    public BindGroupHandle AttachmentGroup { get; }

    public DebugLabel Label { get; }

    public DebugLabel Inner { get; }

    /// <summary>The main pass: the color attachment cleared, the depth attachment cleared to 0.5, labelled.</summary>
    public RenderPassDescription Pass() => new()
    {
        ColorAttachments = _colors,
        Depth = new DepthAttachment(DepthView, LoadOp.Clear, StoreOp.DontCare, 0.5f),
        Label = Label,
    };

    /// <summary>Begins the main pass and makes it drawable: the pipeline, both groups and the vertex buffer.</summary>
    public RenderPassEncoder BeginDrawable(CommandList commands)
    {
        RenderPassEncoder pass = commands.BeginRenderPass(Pass());
        pass.SetPipeline(Pipeline);
        pass.SetBindGroup(0, Textures);
        pass.SetBindGroup(1, UniformGroup);
        pass.SetVertexBuffer(0, Vertices);
        return pass;
    }

    /// <summary>Begins a compute pass and makes it dispatchable: the pipeline and both groups.</summary>
    public ComputePassEncoder BeginDispatchable(CommandList commands, DebugLabel label = default)
    {
        ComputePassEncoder pass = commands.BeginComputePass(label);
        pass.SetPipeline(Compute);
        pass.SetBindGroup(0, Textures);
        pass.SetBindGroup(1, UniformGroup);
        return pass;
    }

    /// <summary>A persistent group of <see cref="TextureLayout"/> sampling <paramref name="view"/>.</summary>
    public BindGroupHandle TextureGroup(TextureViewHandle view, string name, BindGroupLifetime lifetime = BindGroupLifetime.Persistent) =>
        Device.CreateBindGroup(new BindGroupDescription
        {
            Layout = TextureLayout,
            Entries = new[] { BindGroupEntry.FromTexture(0, view), BindGroupEntry.FromSampler(1, Sampler) },
            Lifetime = lifetime,
            DebugName = lifetime == BindGroupLifetime.Persistent ? name : null,
        }).Value;

    /// <summary>A graphics pipeline with the given layout, target formats and number of vertex buffers (one by default).</summary>
    public GraphicsPipelineHandle Graphics(PipelineLayoutHandle layout, TextureFormat[] colors, TextureFormat depth, string name, int samples = 1, int vertexBuffers = 1) =>
        Device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = layout,
            Vertex = new(Module, "vertexMain"),
            Fragment = new ShaderStage(Module, "fragmentMain"),
            VertexBuffers = Enumerable.Range(0, vertexBuffers).Select(i => new VertexBufferLayout(16, VertexStepMode.Vertex, new[] { new VertexAttribute(i, VertexFormat.Float32x4, 0) })).ToArray(),
            ColorTargets = Array.ConvertAll(colors, format => new ColorTargetState(format, null)),
            Depth = depth == TextureFormat.Undefined ? null : new DepthState(depth, true),
            SampleCount = samples,
            DebugName = name,
        }).Value;

    /// <summary>A 64x32 texture.</summary>
    public TextureHandle Texture(TextureFormat format, TextureUsage usage, string name, int samples = 1) =>
        Device.CreateTexture(new TextureDescription { Format = format, Width = 64, Height = 32, Usage = usage, SampleCount = samples, DebugName = name }).Value;

    private BufferHandle Buffer(BufferUsage usage, string name) =>
        Device.CreateBuffer(new BufferDescription { Size = 256, Usage = usage, DebugName = name }).Value;

    private PipelineLayoutHandle PipelineLayout(string name) => PipelineLayout(name, TextureLayout, UniformLayout);

    private PipelineLayoutHandle PipelineLayout(string name, params BindGroupLayoutHandle[] groups) => Device.CreatePipelineLayout(new PipelineLayoutDescription
    {
        BindGroupLayouts = groups,
        PushConstants = new PushConstantRange(ShaderStages.Vertex | ShaderStages.Fragment, PushBytes),
        DebugName = name,
    }).Value;
}
