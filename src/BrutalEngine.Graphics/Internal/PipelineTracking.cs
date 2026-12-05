using System;
using BrutalEngine.Core;

namespace BrutalEngine.Graphics.Internal;

/// <summary>
/// What the encoding rules need to know about a pipeline layout or a pipeline (docs/design/graphics.md section 9),
/// recorded when it is created: the layout's bind group layouts and push-constant range, and a graphics pipeline's
/// target formats, sample count and vertex buffer count.
/// </summary>
/// <remarks>
/// <para>
/// A pipeline copies its layout's entry at creation, so destroying the layout afterwards changes nothing, as the backend
/// object doesn't change either. <see cref="Layout"/> keeps the layout's handle, which pipelines compare to decide whether
/// a pipeline change keeps the bound groups.
/// </para>
/// <para>Immutable once made, so pipelines share their layout's arrays. Made at creation time, which allocates.</para>
/// </remarks>
internal sealed class PipelineTracking
{
    private readonly BindGroupLayoutHandle[] _groups;
    private readonly TextureFormat[] _colorFormats;

    private PipelineTracking(Handle layout, BindGroupLayoutHandle[] groups, PushConstantRange pushConstants, TextureFormat[] colorFormats, TextureFormat depthFormat, int sampleCount, int vertexBufferCount)
    {
        Layout = layout;
        _groups = groups;
        PushConstants = pushConstants;
        _colorFormats = colorFormats;
        DepthFormat = depthFormat;
        SampleCount = sampleCount;
        VertexBufferCount = vertexBufferCount;
    }

    /// <summary>A pipeline's layout handle; the null handle for a layout's own entry.</summary>
    public Handle Layout { get; }

    /// <summary>The bind group layout of each group index, as the pipeline layout lists them.</summary>
    public ReadOnlySpan<BindGroupLayoutHandle> Groups => _groups;

    /// <summary>The pipeline layout's push-constant range.</summary>
    public PushConstantRange PushConstants { get; }

    /// <summary>A graphics pipeline's color target formats, in target order; empty otherwise.</summary>
    public ReadOnlySpan<TextureFormat> ColorFormats => _colorFormats;

    /// <summary>A graphics pipeline's depth format; <see cref="TextureFormat.Undefined"/> without a depth state.</summary>
    public TextureFormat DepthFormat { get; }

    /// <summary>A graphics pipeline's sample count; 0 otherwise.</summary>
    public int SampleCount { get; }

    /// <summary>The number of vertex buffers a graphics pipeline declares; 0 otherwise.</summary>
    public int VertexBufferCount { get; }

    /// <summary>Makes a pipeline layout's entry.</summary>
    /// <param name="description">The validated description.</param>
    /// <returns>The entry. Allocates.</returns>
    public static PipelineTracking ForLayout(in PipelineLayoutDescription description) =>
        new(default, description.BindGroupLayouts.ToArray(), description.PushConstants, [], TextureFormat.Undefined, 0, 0);

    /// <summary>Makes a graphics pipeline's entry.</summary>
    /// <param name="description">The validated description.</param>
    /// <param name="layout">The entry of its live layout.</param>
    /// <returns>The entry. Allocates.</returns>
    public static PipelineTracking ForGraphics(GraphicsPipelineDescription description, PipelineTracking layout)
    {
        ReadOnlySpan<ColorTargetState> targets = description.ColorTargets.Span;
        var formats = new TextureFormat[targets.Length];
        for (int i = 0; i < targets.Length; i++)
        {
            formats[i] = targets[i].Format;
        }

        TextureFormat depth = description.Depth is { } state ? state.Format : TextureFormat.Undefined;
        return new(description.Layout.Value, layout._groups, layout.PushConstants, formats, depth, description.SampleCount, description.VertexBuffers.Length);
    }

    /// <summary>Makes a compute pipeline's entry.</summary>
    /// <param name="description">The validated description.</param>
    /// <param name="layout">The entry of its live layout.</param>
    /// <returns>The entry. Allocates.</returns>
    public static PipelineTracking ForCompute(ComputePipelineDescription description, PipelineTracking layout) =>
        new(description.Layout.Value, layout._groups, layout.PushConstants, [], TextureFormat.Undefined, 0, 0);
}
