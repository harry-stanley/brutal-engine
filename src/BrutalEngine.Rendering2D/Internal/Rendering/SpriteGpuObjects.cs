using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Rendering2D.Internal.Planning;

namespace BrutalEngine.Rendering2D.Internal.Rendering;

/// <summary>
/// The GPU objects every sprite draw shares (docs/design/rendering2d.md, sections 4 and 10): two shader modules, the bind
/// group layout, the pipeline layout, two samplers, the white texture and four pipelines.
/// </summary>
/// <remarks>
/// Made and destroyed all together, on the device's owner thread; the device checks the thread on every call. The objects
/// don't come back after a device loss: dispose them before the device recovers, and make others afterwards.
/// </remarks>
internal sealed class SpriteGpuObjects : IDisposable
{
    /// <summary>The entry point in both modules: the cook tool writes each one to a module of its own, named <c>main</c>.</summary>
    public const string EntryPoint = "main";

    private readonly GraphicsDevice _device;
    private readonly byte[] _vertexCode = LoadModule("sprite2d.vertexMain.spv");
    private readonly byte[] _fragmentCode = LoadModule("sprite2d.fragmentMain.spv");

    // What destroys each object that exists, the newest on top.
    private readonly Stack<Action> _made = new();

    // In creation order: Rgba8UnormSrgb's sprite and opaque pipeline, then Bgra8UnormSrgb's.
    private readonly GraphicsPipelineHandle[] _pipelines = new GraphicsPipelineHandle[4];
    private ShaderModuleHandle _vertexModule;
    private ShaderModuleHandle _fragmentModule;
    private BindGroupLayoutHandle _bindGroupLayout;
    private PipelineLayoutHandle _pipelineLayout;
    private SamplerHandle _nearestSampler;
    private SamplerHandle _linearSampler;
    private TextureHandle _whiteTexture;

    private SpriteGpuObjects(GraphicsDevice device) => _device = device;

    /// <summary>The layout of a draw's bind group 0: the texture at binding 0 and its sampler at 1, for the fragment stage.</summary>
    public BindGroupLayoutHandle BindGroupLayout => _bindGroupLayout;

    /// <summary>The layout of the four pipelines: that bind group, and the <see cref="SpritePushData"/> constants.</summary>
    public PipelineLayoutHandle PipelineLayout => _pipelineLayout;

    /// <summary>The sampler that takes the nearest texel; clamps to the edge.</summary>
    public SamplerHandle NearestSampler => _nearestSampler;

    /// <summary>The sampler that blends the nearest texels; clamps to the edge.</summary>
    public SamplerHandle LinearSampler => _linearSampler;

    /// <summary>The view of a texture that is one opaque white texel, for quads of one colour.</summary>
    public TextureViewHandle WhiteTexture => _device.GetDefaultView(_whiteTexture);

    /// <summary>Makes the objects on a device.</summary>
    /// <param name="device">The device; not owned.</param>
    /// <returns>
    /// The objects; or the first failure, the device's error unchanged, after destroying everything made before it.
    /// </returns>
    /// <remarks>
    /// An exception from the device also destroys what was made. The white texel is written at the start of the next
    /// submitted frame, before that frame's draws. Allocates.
    /// </remarks>
    public static Result<SpriteGpuObjects> Create(GraphicsDevice device)
    {
        var objects = new SpriteGpuObjects(device);
        return objects.CreateObjects().TryGetError(out EngineError error) ? error : objects;
    }

    /// <summary>Returns the pipeline that draws sprite instances into targets of a format.</summary>
    /// <param name="format">The target's format: <c>Rgba8UnormSrgb</c> or <c>Bgra8UnormSrgb</c>.</param>
    /// <param name="opaque">Whether a draw replaces the target's colour; otherwise it blends premultiplied alpha.</param>
    /// <returns>The pipeline.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> is another format.</exception>
    public GraphicsPipelineHandle GetPipeline(TextureFormat format, bool opaque)
    {
        int first = format switch
        {
            TextureFormat.Rgba8UnormSrgb => 0,
            TextureFormat.Bgra8UnormSrgb => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Sprites are drawn into Rgba8UnormSrgb or Bgra8UnormSrgb."),
        };
        return _pipelines[opaque ? first + 1 : first];
    }

    /// <summary>Destroys the objects, newest first. A second call does nothing.</summary>
    public void Dispose()
    {
        while (_made.TryPop(out Action? destroy))
        {
            destroy();
        }
    }

    // All or nothing.
    private Result CreateObjects()
    {
        EngineError error = default;
        bool complete = false;
        try
        {
            complete = TryCreateObjects(ref error);
        }
        finally
        {
            if (!complete)
            {
                Dispose();
            }
        }

        return complete ? Result.Success : error;
    }

    // In the design note's order, up to the first failure, whose error it gives.
    private bool TryCreateObjects(ref EngineError error)
    {
        bool created = Take(_device.CreateShaderModule(Module(_vertexCode, "Rendering2D sprite vertex shader")), out _vertexModule, _device.Destroy, ref error)
            && Take(_device.CreateShaderModule(Module(_fragmentCode, "Rendering2D sprite fragment shader")), out _fragmentModule, _device.Destroy, ref error)
            && Take(_device.CreateBindGroupLayout(new BindGroupLayoutDescription
            {
                Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture), new(1, ShaderStages.Fragment, BindingType.Sampler) },
                DebugName = "Rendering2D bind group layout",
            }), out _bindGroupLayout, _device.Destroy, ref error)
            && Take(_device.CreatePipelineLayout(new PipelineLayoutDescription
            {
                BindGroupLayouts = new[] { _bindGroupLayout },
                PushConstants = new PushConstantRange(ShaderStages.Vertex | ShaderStages.Fragment, SpritePushData.Size),
                DebugName = "Rendering2D pipeline layout",
            }), out _pipelineLayout, _device.Destroy, ref error)
            && Take(_device.CreateSampler(Sampler(Filter.Nearest, "Rendering2D nearest sampler")), out _nearestSampler, _device.Destroy, ref error)
            && Take(_device.CreateSampler(Sampler(Filter.Linear, "Rendering2D linear sampler")), out _linearSampler, _device.Destroy, ref error)
            && Take(_device.CreateTexture(new TextureDescription
            {
                Format = TextureFormat.Rgba8UnormSrgb,
                Width = 1,
                Height = 1,
                Usage = TextureUsage.Sampled | TextureUsage.CopyDestination,
                DebugName = "Rendering2D white texture",
            }), out _whiteTexture, _device.Destroy, ref error)
            && !_device.WriteTexture(
                new TextureWrite { Target = new TextureLocation(_whiteTexture), Region = new TextureRegion(0, 0, 1, 1) },
                [255, 255, 255, 255]).TryGetError(out error);
        for (int i = 0; i < _pipelines.Length && created; i++)
        {
            GraphicsPipelineDescription pipeline = Pipeline(i < 2 ? TextureFormat.Rgba8UnormSrgb : TextureFormat.Bgra8UnormSrgb, opaque: i % 2 == 1);
            created = Take(_device.CreateGraphicsPipeline(pipeline), out _pipelines[i], _device.Destroy, ref error);
        }

        return created;
    }

    // One pipeline over the instances the planner writes (SpriteInstance). Their last field, MaterialData at location 5,
    // isn't an attribute here: the shader doesn't read it, and the validation layer warns about one that nothing reads.
    private GraphicsPipelineDescription Pipeline(TextureFormat format, bool opaque) => new()
    {
        Layout = _pipelineLayout,
        Vertex = new ShaderStage(_vertexModule, EntryPoint),
        Fragment = new ShaderStage(_fragmentModule, EntryPoint),
        VertexBuffers = new VertexBufferLayout[]
        {
            new(SpriteInstance.Size, VertexStepMode.Instance, new VertexAttribute[]
            {
                new(0, VertexFormat.Float32x2, 0),
                new(1, VertexFormat.Float32x2, 8),
                new(2, VertexFormat.Float32x2, 16),
                new(3, VertexFormat.Float32x4, 24),
                new(4, VertexFormat.Unorm8x4, 40),
            }),
        },
        ColorTargets = new ColorTargetState[] { new(format, opaque ? null : BlendState.PremultipliedAlpha) },
        DebugName = $"Rendering2D {(opaque ? "opaque" : "sprite")} pipeline ({format})",
    };

    // A creation's result: its handle, noted for Dispose; or false with its error.
    private bool Take<T>(Result<T> result, out T handle, Action<T> destroy, ref EngineError error)
    {
        if (!result.TryGetValue(out T? made))
        {
            handle = default!;
            error = result.Error;
            return false;
        }

        handle = made;
        _made.Push(() => destroy(made));
        return true;
    }

    private static SamplerDescription Sampler(Filter filter, string debugName) => new()
    {
        MinFilter = filter,
        MagFilter = filter,
        AddressU = AddressMode.ClampToEdge,
        AddressV = AddressMode.ClampToEdge,
        DebugName = debugName,
    };

    private static ShaderModuleDescription Module(byte[] code, string debugName) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = debugName };

    // One entry point's cooked SPIR-V, which BrutalEngine.Rendering2D.csproj embeds from Shaders/.
    private static byte[] LoadModule(string file)
    {
        string name = "BrutalEngine.Rendering2D.Shaders." + file;
        using Stream stream = typeof(SpriteGpuObjects).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The Rendering2D assembly doesn't embed {name}.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        return code;
    }
}
