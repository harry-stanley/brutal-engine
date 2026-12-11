using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The overlay's GPU objects (two shader modules, the bind group layout, the pipeline layout, the sampler, the
/// <see cref="PipelineTable"/> and the <see cref="TextureTable"/>) and its device-loss owner (docs/design/debug-overlay.md
/// section 4).
/// </summary>
/// <remarks>
/// Registered with the device once its objects exist. <see cref="OnDeviceLost"/> drops every handle without a device
/// call; <see cref="OnDeviceRecreated"/> recreates the objects, all or nothing; pipelines come back on their next
/// request, textures when ImGui asks for them again. The device's owner thread only; the device checks it on every call.
/// </remarks>
internal sealed class OverlayGpuObjects : IGpuResourceOwner
{
    /// <summary>The push-constant block's size: <c>Scale</c> (2 floats), <c>Translate</c> (2 floats), <c>DecodeSrgb</c> (uint), 4 reserved bytes.</summary>
    public const int PushConstantSize = 24;

    /// <summary>The entry point in both modules: the cook tool writes each entry point to a module of its own, named <c>main</c>.</summary>
    public const string EntryPoint = "main";

    /// <summary>The name of the overlay's render pass, which names its debug group and its GPU timing.</summary>
    public const string PassLabelName = "DebugOverlay";

    private readonly GraphicsDevice _device;
    private readonly byte[] _vertexCode = LoadModule("overlay.vertexMain.spv");
    private readonly byte[] _fragmentCode = LoadModule("overlay.fragmentMain.spv");
    private GpuOwnerRegistration? _registration;
    private ShaderModuleHandle _vertexModule;
    private ShaderModuleHandle _fragmentModule;
    private BindGroupLayoutHandle _bindGroupLayout;
    private PipelineLayoutHandle _pipelineLayout;
    private SamplerHandle _sampler;

    private OverlayGpuObjects(GraphicsDevice device, IImGuiNative native, nint context, LogCategory log)
    {
        _device = device;
        PassLabel = device.CreateDebugLabel(PassLabelName);
        Pipelines = new PipelineTable(device, this);
        Textures = new TextureTable(device, this, native, context, log);
    }

    /// <summary>The vertex module. Each handle is the null handle while the objects don't exist (lost, not recreated).</summary>
    public ShaderModuleHandle VertexModule => _vertexModule;

    /// <summary>The fragment module.</summary>
    public ShaderModuleHandle FragmentModule => _fragmentModule;

    /// <summary>The layout of bind group 0: the sampled texture at binding 0, the sampler at 1, both fragment-visible.</summary>
    public BindGroupLayoutHandle BindGroupLayout => _bindGroupLayout;

    /// <summary>The pipeline layout: bind group 0 and one vertex-stage push-constant range of <see cref="PushConstantSize"/> bytes.</summary>
    public PipelineLayoutHandle PipelineLayout => _pipelineLayout;

    /// <summary>The shared sampler: linear, clamped to the edge.</summary>
    public SamplerHandle Sampler => _sampler;

    /// <summary>The device's label <see cref="PassLabelName"/>, which the overlay's pass carries; labels survive a device loss.</summary>
    public DebugLabel PassLabel { get; }

    /// <summary>The overlay's pipelines, one per target format.</summary>
    public PipelineTable Pipelines { get; }

    /// <summary>The overlay's textures, made at ImGui's request.</summary>
    public TextureTable Textures { get; }

    /// <summary>Creates the objects on <paramref name="device"/>, then registers them as a device-loss owner.</summary>
    /// <param name="device">The overlay's device; not owned.</param>
    /// <param name="native">The overlay's native calls, for the texture table's loss handling.</param>
    /// <param name="context">The overlay's ImGui context, live as long as the objects.</param>
    /// <param name="log">The overlay's log category, for the texture table's warnings.</param>
    /// <returns>
    /// The objects; or the first creation's failure, the device's error unchanged, after destroying, newest first, every
    /// object created before it.
    /// </returns>
    /// <remarks>An exception from the device also destroys what was created first. Allocates.</remarks>
    public static Result<OverlayGpuObjects> Create(GraphicsDevice device, IImGuiNative native, nint context, LogCategory log)
    {
        var objects = new OverlayGpuObjects(device, native, context, log);
        if (objects.CreateObjects().TryGetError(out EngineError error))
        {
            return error;
        }

        try
        {
            objects._registration = device.RegisterOwner(objects);
        }
        catch
        {
            objects.DestroyObjects();
            throw;
        }

        return objects;
    }

    /// <summary>
    /// Unregisters the owner, then destroys every texture with its bind group, every pipeline and every object that
    /// exists. A second call does nothing.
    /// </summary>
    /// <remarks>The device must not be disposed yet: its <see cref="ObjectDisposedException"/> propagates.</remarks>
    public void Dispose()
    {
        _registration?.Dispose();
        _registration = null;
        Textures.DestroyAll();
        Pipelines.DestroyAll();
        DestroyObjects();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Drops every texture, pipeline and object handle without a device call; first, inside the overlay's ImGui scope,
    /// marks every texture the table issued an id as destroyed (<see cref="TextureTable.Drop"/>).
    /// </remarks>
    public void OnDeviceLost(GraphicsDevice device)
    {
        Textures.Drop();
        Pipelines.Drop();
        (_vertexModule, _fragmentModule, _bindGroupLayout, _pipelineLayout, _sampler) = (default, default, default, default, default);
    }

    /// <inheritdoc/>
    /// <remarks>As <see cref="Create"/>: a failure destroys what this call created and is returned, so <see cref="GraphicsDevice.Recover"/> fails.</remarks>
    public Result OnDeviceRecreated(GraphicsDevice device) => CreateObjects();

    // All or nothing, in order; the first failure destroys what came before it and is returned unchanged.
    private Result CreateObjects()
    {
        EngineError error = default;
        bool created;
        try
        {
            created = Take(_device.CreateShaderModule(Module(_vertexCode, "DebugOverlay vertex shader")), out _vertexModule, ref error)
                && Take(_device.CreateShaderModule(Module(_fragmentCode, "DebugOverlay fragment shader")), out _fragmentModule, ref error)
                && Take(_device.CreateBindGroupLayout(new BindGroupLayoutDescription
                {
                    Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Fragment, BindingType.SampledTexture), new(1, ShaderStages.Fragment, BindingType.Sampler) },
                    DebugName = "DebugOverlay bind group layout",
                }), out _bindGroupLayout, ref error)
                && Take(_device.CreatePipelineLayout(new PipelineLayoutDescription
                {
                    BindGroupLayouts = new[] { _bindGroupLayout },
                    PushConstants = new PushConstantRange(ShaderStages.Vertex, PushConstantSize),
                    DebugName = "DebugOverlay pipeline layout",
                }), out _pipelineLayout, ref error)
                && Take(_device.CreateSampler(new SamplerDescription
                {
                    MinFilter = Filter.Linear,
                    MagFilter = Filter.Linear,
                    AddressU = AddressMode.ClampToEdge,
                    AddressV = AddressMode.ClampToEdge,
                    DebugName = "DebugOverlay sampler",
                }), out _sampler, ref error);
        }
        catch
        {
            DestroyObjects();
            throw;
        }

        if (!created)
        {
            DestroyObjects();
            return error;
        }

        return Result.Success;
    }

    // Newest first; each handle is cleared once destroyed, so a second call does nothing.
    private void DestroyObjects()
    {
        if (!_sampler.IsNull)
        {
            _device.Destroy(_sampler);
            _sampler = default;
        }

        if (!_pipelineLayout.IsNull)
        {
            _device.Destroy(_pipelineLayout);
            _pipelineLayout = default;
        }

        if (!_bindGroupLayout.IsNull)
        {
            _device.Destroy(_bindGroupLayout);
            _bindGroupLayout = default;
        }

        if (!_fragmentModule.IsNull)
        {
            _device.Destroy(_fragmentModule);
            _fragmentModule = default;
        }

        if (!_vertexModule.IsNull)
        {
            _device.Destroy(_vertexModule);
            _vertexModule = default;
        }
    }

    // A creation's result: its value, or false with its error.
    private static bool Take<T>(Result<T> result, out T value, ref EngineError error)
    {
        if (result.TryGetValue(out value!))
        {
            return true;
        }

        error = result.Error;
        return false;
    }

    // The embedded SPIR-V of the overlay shader's cooked entry point (BrutalEngine.DebugOverlay.csproj embeds Shaders/*.spv).
    private static byte[] LoadModule(string file)
    {
        string name = "BrutalEngine.DebugOverlay.Shaders." + file;
        using Stream stream = typeof(OverlayGpuObjects).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The DebugOverlay assembly doesn't embed {name}.");
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        return code;
    }

    private static ShaderModuleDescription Module(byte[] code, string debugName) =>
        new() { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) }, DebugName = debugName };
}
