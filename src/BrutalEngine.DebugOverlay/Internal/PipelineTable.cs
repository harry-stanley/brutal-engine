using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics;

namespace BrutalEngine.DebugOverlay.Internal;

/// <summary>
/// The overlay's graphics pipelines, one per target format, each created the first time its format is requested
/// (docs/design/debug-overlay.md section 4, "Pipelines and the shader").
/// </summary>
/// <remarks>
/// Each pipeline reads ImGui's 20-byte <c>ImDrawVert</c>, draws triangle lists without culling or depth, and blends its
/// one colour target as ImGui's reference backends do. The device's owner thread only; the device checks it.
/// </remarks>
/// <param name="device">The overlay's device; not owned.</param>
/// <param name="objects">The modules and layout every pipeline is created from.</param>
internal sealed class PipelineTable(GraphicsDevice device, OverlayGpuObjects objects)
{
    /// <summary>The vertex buffer's stride: <c>sizeof(ImDrawVert)</c>.</summary>
    public const int VertexStride = 20;

    // Indexed by TextureFormat; the null handle where no pipeline exists.
    private readonly GraphicsPipelineHandle[] _pipelines = new GraphicsPipelineHandle[(int)TextureFormat.Depth32Float + 1];

    /// <summary>Returns the pipeline for a target format, creating it on the format's first request.</summary>
    /// <param name="format">The colour target's format.</param>
    /// <param name="created">Whether this call created the pipeline; <see langword="false"/> on reuse and on failure.</param>
    /// <returns>
    /// The pipeline, owned by the table. Or a failure, with nothing created or kept: <see cref="ErrorKind.Unsupported"/>
    /// when the device's <see cref="GraphicsDevice.GetFormatSupport"/> for <paramref name="format"/> lacks
    /// <see cref="FormatSupport.ColorTarget"/> or <see cref="FormatSupport.Blendable"/> (the message names what is
    /// missing); <see cref="ErrorKind.Unavailable"/> while the overlay's objects don't exist (lost with the device and not
    /// recreated yet); or the device's own error, unchanged. A failed request is tried again on the next one.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="format"/> is <see cref="TextureFormat.Undefined"/> or not a <see cref="TextureFormat"/> member;
    /// nothing is asked of the device.
    /// </exception>
    /// <remarks>
    /// A reuse reads the table and calls nothing. In order, the first request checks the objects, then the format support,
    /// then creates the pipeline. Allocates when it creates one, or fails.
    /// </remarks>
    public Result<GraphicsPipelineHandle> GetOrCreate(TextureFormat format, out bool created)
    {
        // A range check, not Enum.IsDefined, which allocates after a GC.
        if (format is <= TextureFormat.Undefined or > TextureFormat.Depth32Float)
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Overlay: not a defined TextureFormat other than Undefined.");
        }

        created = false;
        GraphicsPipelineHandle existing = _pipelines[(int)format];
        if (!existing.IsNull)
        {
            return existing;
        }

        if (objects.PipelineLayout.IsNull)
        {
            return new EngineError(ErrorKind.Unavailable, "Overlay: its GPU objects were lost with the device and aren't recreated yet.");
        }

        const FormatSupport needed = FormatSupport.ColorTarget | FormatSupport.Blendable;
        FormatSupport missing = needed & ~device.GetFormatSupport(format);
        if (missing != FormatSupport.None)
        {
            return new EngineError(ErrorKind.Unsupported, $"Overlay: the target format {format} lacks {missing}, which the overlay's blended pipeline needs.");
        }

        Result<GraphicsPipelineHandle> pipeline = device.CreateGraphicsPipeline(Describe(format));
        if (pipeline.TryGetValue(out GraphicsPipelineHandle handle))
        {
            _pipelines[(int)format] = handle;
            created = true;
        }

        return pipeline;
    }

    /// <summary>Forgets every pipeline without a device call: they went with the lost device.</summary>
    public void Drop() => Array.Clear(_pipelines);

    /// <summary>Destroys every pipeline the table holds; a second call does nothing.</summary>
    public void DestroyAll()
    {
        for (int i = 0; i < _pipelines.Length; i++)
        {
            if (!_pipelines[i].IsNull)
            {
                device.Destroy(_pipelines[i]);
                _pipelines[i] = default;
            }
        }
    }

    private GraphicsPipelineDescription Describe(TextureFormat format) => new()
    {
        Layout = objects.PipelineLayout,
        Vertex = new ShaderStage(objects.VertexModule, OverlayGpuObjects.EntryPoint),
        Fragment = new ShaderStage(objects.FragmentModule, OverlayGpuObjects.EntryPoint),
        VertexBuffers = new VertexBufferLayout[]
        {
            new(VertexStride, VertexStepMode.Vertex, new VertexAttribute[]
            {
                new(0, VertexFormat.Float32x2, 0),
                new(1, VertexFormat.Float32x2, 8),
                new(2, VertexFormat.Unorm8x4, 16),
            }),
        },
        Topology = PrimitiveTopology.TriangleList,
        Raster = new RasterState(CullMode.None),
        Depth = null,
        ColorTargets = new ColorTargetState[]
        {
            new(format, new BlendState(
                new BlendComponent(BlendFactor.SourceAlpha, BlendFactor.OneMinusSourceAlpha),
                new BlendComponent(BlendFactor.One, BlendFactor.OneMinusSourceAlpha))),
        },
        DebugName = "DebugOverlay pipeline",
    };
}
