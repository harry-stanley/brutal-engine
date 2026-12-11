using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Conformance.Lifetimes;

/// <summary>
/// Makes one object of any handle kind on a device, through the public API, from base objects it creates first (a buffer,
/// a texture, a sampler, a shader module, a bind group layout and a pipeline layout). Every object it made and nobody
/// destroyed through <see cref="Destroy"/> is destroyed by <see cref="Dispose"/>, newest first.
/// </summary>
internal sealed class HandleKit : IDisposable
{
    /// <summary>The usage of every buffer the kit makes: bindable as a uniform buffer and copyable both ways.</summary>
    public const BufferUsage BufferUsages = BufferUsage.Uniform | BufferUsage.CopySource | BufferUsage.CopyDestination;

    // One SPIR-V 1.6 module with three empty entry points, assembled with spirv-as --target-env vulkan1.3 and checked
    // with spirv-val from:
    //   OpCapability Shader
    //   OpMemoryModel Logical GLSL450
    //   OpEntryPoint GLCompute %cs "cs"
    //   OpEntryPoint Vertex %vs "vs" %pos
    //   OpEntryPoint Fragment %fs "fs" %color
    //   OpExecutionMode %cs LocalSize 1 1 1
    //   OpExecutionMode %fs OriginUpperLeft
    //   OpDecorate %pos BuiltIn Position
    //   OpDecorate %color Location 0
    //   %void = OpTypeVoid
    //   %fn = OpTypeFunction %void
    //   %float = OpTypeFloat 32
    //   %v4 = OpTypeVector %float 4
    //   %ptr = OpTypePointer Output %v4
    //   %pos = OpVariable %ptr Output
    //   %color = OpVariable %ptr Output
    //   %one = OpConstant %float 1
    //   %value = OpConstantComposite %v4 %one %one %one %one
    //   %cs = OpFunction %void None %fn, then OpLabel, OpReturn, OpFunctionEnd
    //   %vs = OpFunction %void None %fn, then OpLabel, OpStore %pos %value, OpReturn, OpFunctionEnd
    //   %fs = OpFunction %void None %fn, then OpLabel, OpStore %color %value, OpReturn, OpFunctionEnd
    private static readonly uint[] _spirV =
    [
        0x07230203, 0x00010600, 0x00070000, 0x00000010, 0x00000000, 0x00020011, 0x00000001, 0x0003000E,
        0x00000000, 0x00000001, 0x0004000F, 0x00000005, 0x00000001, 0x00007363, 0x0005000F, 0x00000000,
        0x00000002, 0x00007376, 0x00000003, 0x0005000F, 0x00000004, 0x00000004, 0x00007366, 0x00000005,
        0x00060010, 0x00000001, 0x00000011, 0x00000001, 0x00000001, 0x00000001, 0x00030010, 0x00000004,
        0x00000007, 0x00040047, 0x00000003, 0x0000000B, 0x00000000, 0x00040047, 0x00000005, 0x0000001E,
        0x00000000, 0x00020013, 0x00000006, 0x00030021, 0x00000007, 0x00000006, 0x00030016, 0x00000008,
        0x00000020, 0x00040017, 0x00000009, 0x00000008, 0x00000004, 0x00040020, 0x0000000A, 0x00000003,
        0x00000009, 0x0004003B, 0x0000000A, 0x00000003, 0x00000003, 0x0004003B, 0x0000000A, 0x00000005,
        0x00000003, 0x0004002B, 0x00000008, 0x0000000B, 0x3F800000, 0x0007002C, 0x00000009, 0x0000000C,
        0x0000000B, 0x0000000B, 0x0000000B, 0x0000000B, 0x00050036, 0x00000006, 0x00000001, 0x00000000,
        0x00000007, 0x000200F8, 0x0000000D, 0x000100FD, 0x00010038, 0x00050036, 0x00000006, 0x00000002,
        0x00000000, 0x00000007, 0x000200F8, 0x0000000E, 0x0003003E, 0x00000003, 0x0000000C, 0x000100FD,
        0x00010038, 0x00050036, 0x00000006, 0x00000004, 0x00000000, 0x00000007, 0x000200F8, 0x0000000F,
        0x0003003E, 0x00000005, 0x0000000C, 0x000100FD, 0x00010038,
    ];

    // Binding 0 a uniform buffer, 1 a sampled texture, 2 a sampler.
    private static readonly BindGroupLayoutEntry[] _entries =
    [
        new(0, ShaderStages.Compute, BindingType.UniformBuffer),
        new(1, ShaderStages.Compute, BindingType.SampledTexture),
        new(2, ShaderStages.Compute, BindingType.Sampler),
    ];

    private readonly List<object> _created = [];
    private readonly Dictionary<TextureViewHandle, TextureHandle> _viewTextures = [];

    /// <summary>Creates the base objects on <paramref name="device"/>.</summary>
    public HandleKit(GraphicsDevice device)
    {
        Device = device;
        Buffer = (BufferHandle)Create(BackendObjectKind.Buffer, "kit buffer");
        Texture = (TextureHandle)Create(BackendObjectKind.Texture, "kit texture");
        Sampler = (SamplerHandle)Create(BackendObjectKind.Sampler, "kit sampler");
        Module = (ShaderModuleHandle)Create(BackendObjectKind.ShaderModule, "kit module");
        GroupLayout = (BindGroupLayoutHandle)Create(BackendObjectKind.BindGroupLayout, "kit group layout");
        Layout = (PipelineLayoutHandle)Create(BackendObjectKind.PipelineLayout, "kit layout");
    }

    public GraphicsDevice Device { get; }

    public BufferHandle Buffer { get; }

    public TextureHandle Texture { get; }

    public SamplerHandle Sampler { get; }

    public ShaderModuleHandle Module { get; }

    public BindGroupLayoutHandle GroupLayout { get; }

    public PipelineLayoutHandle Layout { get; }

    /// <summary>Returns the null handle of a kind, boxed.</summary>
    public static object Null(BackendObjectKind kind) => kind switch
    {
        BackendObjectKind.Buffer => default(BufferHandle),
        BackendObjectKind.Texture => default(TextureHandle),
        BackendObjectKind.TextureView => default(TextureViewHandle),
        BackendObjectKind.Sampler => default(SamplerHandle),
        BackendObjectKind.ShaderModule => default(ShaderModuleHandle),
        BackendObjectKind.BindGroupLayout => default(BindGroupLayoutHandle),
        BackendObjectKind.PipelineLayout => default(PipelineLayoutHandle),
        BackendObjectKind.BindGroup => default(BindGroupHandle),
        BackendObjectKind.GraphicsPipeline => default(GraphicsPipelineHandle),
        BackendObjectKind.ComputePipeline => default(ComputePipelineHandle),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a handle kind."),
    };

    /// <summary>Returns the name of the parameter <c>GraphicsDevice.Destroy</c> takes a handle of the kind in.</summary>
    public static string DestroyParameter(BackendObjectKind kind) => kind switch
    {
        BackendObjectKind.Buffer => "buffer",
        BackendObjectKind.Texture => "texture",
        BackendObjectKind.TextureView => "view",
        BackendObjectKind.Sampler => "sampler",
        BackendObjectKind.ShaderModule => "shaderModule",
        BackendObjectKind.BindGroupLayout or BackendObjectKind.PipelineLayout => "layout",
        BackendObjectKind.BindGroup => "bindGroup",
        _ => "pipeline",
    };

    /// <summary>Returns a boxed handle's generational value.</summary>
    public static Handle Value(object handle) => handle switch
    {
        BufferHandle h => h.Value,
        TextureHandle h => h.Value,
        TextureViewHandle h => h.Value,
        SamplerHandle h => h.Value,
        ShaderModuleHandle h => h.Value,
        BindGroupLayoutHandle h => h.Value,
        PipelineLayoutHandle h => h.Value,
        BindGroupHandle h => h.Value,
        GraphicsPipelineHandle h => h.Value,
        ComputePipelineHandle h => h.Value,
        _ => throw new ArgumentException("Not a handle.", nameof(handle)),
    };

    /// <summary>Returns the backend id of a live boxed handle, from the front end's table.</summary>
    public static ulong BackendId(BackendObjectTable objects, object handle) => handle switch
    {
        BufferHandle h => objects.GetId(h),
        TextureHandle h => objects.GetId(h),
        TextureViewHandle h => objects.GetId(h),
        SamplerHandle h => objects.GetId(h),
        ShaderModuleHandle h => objects.GetId(h),
        BindGroupLayoutHandle h => objects.GetId(h),
        PipelineLayoutHandle h => objects.GetId(h),
        BindGroupHandle h => objects.GetId(h),
        GraphicsPipelineHandle h => objects.GetId(h),
        ComputePipelineHandle h => objects.GetId(h),
        _ => throw new ArgumentException("Not a handle.", nameof(handle)),
    };

    /// <summary>
    /// Creates an object of a kind from the base objects (a view of <see cref="Texture"/>, a bind group of the base
    /// resources, pipelines from <see cref="Module"/> and <see cref="Layout"/>); creation must succeed.
    /// </summary>
    /// <returns>The boxed handle.</returns>
    public object Create(BackendObjectKind kind, string name)
    {
        object handle = kind switch
        {
            BackendObjectKind.Buffer => Device.CreateBuffer(new BufferDescription { Size = 256, Usage = BufferUsages, DebugName = name }).Value,
            BackendObjectKind.Texture => Device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, Usage = TextureUsage.Sampled, DebugName = name }).Value,
            BackendObjectKind.TextureView => View(Texture, name),
            BackendObjectKind.Sampler => Device.CreateSampler(new SamplerDescription { DebugName = name }).Value,
            BackendObjectKind.ShaderModule => Device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, Bytes()) }, DebugName = name }).Value,
            BackendObjectKind.BindGroupLayout => Device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = _entries, DebugName = name }).Value,
            BackendObjectKind.PipelineLayout => Device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { GroupLayout }, DebugName = name }).Value,
            BackendObjectKind.BindGroup => Group(Buffer, Device.GetDefaultView(Texture), Sampler, name),
            BackendObjectKind.GraphicsPipeline => Device.CreateGraphicsPipeline(new GraphicsPipelineDescription
            {
                Layout = Layout,
                Vertex = new(Module, "vs"),
                Fragment = new ShaderStage(Module, "fs"),
                ColorTargets = new[] { new ColorTargetState(TextureFormat.Rgba8Unorm, null) },
                DebugName = name,
            }).Value,
            BackendObjectKind.ComputePipeline => Device.CreateComputePipeline(new ComputePipelineDescription { Layout = Layout, Compute = new(Module, "cs"), DebugName = name }).Value,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a handle kind."),
        };
        _created.Add(handle);
        return handle;
    }

    /// <summary>Creates a view of the first mip level and layer of a texture; destroying the texture through the kit forgets it.</summary>
    public TextureViewHandle CreateView(TextureHandle texture, string name)
    {
        TextureViewHandle view = View(texture, name);
        _created.Add(view);
        return view;
    }

    /// <summary>Creates a persistent bind group of <see cref="GroupLayout"/> over the given resources.</summary>
    public BindGroupHandle CreateGroup(BufferHandle buffer, TextureViewHandle view, SamplerHandle sampler, string name)
    {
        BindGroupHandle group = Group(buffer, view, sampler, name);
        _created.Add(group);
        return group;
    }

    /// <summary>Destroys a boxed handle of any kind through <c>GraphicsDevice.Destroy</c>, and forgets it once that returns.</summary>
    public void Destroy(object handle)
    {
        switch (handle)
        {
            case BufferHandle h:
                Device.Destroy(h);
                break;
            case TextureHandle h:
                Device.Destroy(h);
                ForgetViews(h);
                break;
            case TextureViewHandle h:
                Device.Destroy(h);
                break;
            case SamplerHandle h:
                Device.Destroy(h);
                break;
            case ShaderModuleHandle h:
                Device.Destroy(h);
                break;
            case BindGroupLayoutHandle h:
                Device.Destroy(h);
                break;
            case PipelineLayoutHandle h:
                Device.Destroy(h);
                break;
            case BindGroupHandle h:
                Device.Destroy(h);
                break;
            case GraphicsPipelineHandle h:
                Device.Destroy(h);
                break;
            case ComputePipelineHandle h:
                Device.Destroy(h);
                break;
            default:
                throw new ArgumentException("Not a handle.", nameof(handle));
        }

        _ = _created.Remove(handle);
    }

    /// <summary>Destroys every object still listed, newest first: views before their textures.</summary>
    public void Dispose()
    {
        for (int i = _created.Count - 1; i >= 0; i--)
        {
            Destroy(_created[i]);
        }
    }

    // Views go with their texture (docs/design/graphics.md section 1).
    private void ForgetViews(TextureHandle texture)
    {
        foreach ((TextureViewHandle view, TextureHandle of) in _viewTextures)
        {
            if (of == texture)
            {
                _ = _created.Remove(view);
                _ = _viewTextures.Remove(view);
            }
        }
    }

    private BindGroupHandle Group(BufferHandle buffer, TextureViewHandle view, SamplerHandle sampler, string name)
    {
        BindGroupEntry[] entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(buffer)), BindGroupEntry.FromTexture(1, view), BindGroupEntry.FromSampler(2, sampler)];
        return Device.CreateBindGroup(new BindGroupDescription { Layout = GroupLayout, Entries = entries, DebugName = name }).Value;
    }

    private TextureViewHandle View(TextureHandle texture, string name)
    {
        TextureViewHandle view = Device.CreateTextureView(new TextureViewDescription { Texture = texture, DebugName = name }).Value;
        _viewTextures.Add(view, texture);
        return view;
    }

    private static byte[] Bytes()
    {
        byte[] bytes = new byte[_spirV.Length * sizeof(uint)];
        System.Buffer.BlockCopy(_spirV, 0, bytes, 0, bytes.Length);
        return bytes;
    }
}
