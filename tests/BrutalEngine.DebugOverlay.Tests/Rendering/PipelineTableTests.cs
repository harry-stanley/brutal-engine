using System;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Rendering;

/// <summary>The overlay's per-format pipelines (docs/design/debug-overlay.md section 4, "Pipelines and the shader").</summary>
public sealed class PipelineTableTests
{
    [Theory]
    [InlineData(TextureFormat.Bgra8UnormSrgb)]
    [InlineData(TextureFormat.Rgba16Float)]
    public void FirstRequest_CreatesPipelineWithDeclaredState(TextureFormat format)
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        OverlayGpuObjects gpu = overlay.Gpu!;

        Result<GraphicsPipelineHandle> result = gpu.Pipelines.GetOrCreate(format, out bool created);

        Assert.True(result.IsSuccess, result.ToString());
        Assert.Equal((false, true, 6), (result.Value.IsNull, created, rig.LiveObjects));
        GraphicsPipelineDescription pipeline = Assert.Single(rig.Backend.GraphicsPipelines);
        Assert.Equal((gpu.PipelineLayout, new ShaderStage(gpu.VertexModule, "main")), (pipeline.Layout, pipeline.Vertex));
        Assert.Equal(new ShaderStage(gpu.FragmentModule, "main"), pipeline.Fragment);

        // ImDrawVert: pos and uv as two floats at 0 and 8, col as four normalised bytes at 16, 20 bytes per vertex.
        VertexBufferLayout buffer = Assert.Single(pipeline.VertexBuffers.ToArray());
        Assert.Equal((20, VertexStepMode.Vertex), (buffer.Stride, buffer.StepMode));
        Assert.Equal(
            [new VertexAttribute(0, VertexFormat.Float32x2, 0), new VertexAttribute(1, VertexFormat.Float32x2, 8), new VertexAttribute(2, VertexFormat.Unorm8x4, 16)],
            buffer.Attributes.ToArray());
        Assert.Equal((PrimitiveTopology.TriangleList, CullMode.None, null, 1), (pipeline.Topology, pipeline.Raster.CullMode, pipeline.Depth, pipeline.SampleCount));
        Assert.Equal("DebugOverlay pipeline", pipeline.DebugName);

        // One target of the requested format, blended as ImGui's reference backends.
        var blend = new BlendState(
            new BlendComponent(BlendFactor.SourceAlpha, BlendFactor.OneMinusSourceAlpha, BlendOperation.Add),
            new BlendComponent(BlendFactor.One, BlendFactor.OneMinusSourceAlpha, BlendOperation.Add));
        Assert.Equal([new ColorTargetState(format, blend, ColorWriteMask.All)], pipeline.ColorTargets.ToArray());
    }

    [Fact]
    public void SecondRequest_ReusesPipeline()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;
        GraphicsPipelineHandle srgb = pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out _).Value;
        int calls = rig.Backend.LastFake.Calls.Count;

        GraphicsPipelineHandle again = pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out bool created).Value;

        // The same pipeline, read from the table: no backend call, not even the format support.
        Assert.Equal(srgb, again);
        Assert.False(created);
        Assert.Single(rig.Backend.GraphicsPipelines);
        Assert.Equal(calls, rig.Backend.LastFake.Calls.Count);

        // Each format keeps its own pipeline: a second format makes one more, and each is reused afterwards.
        GraphicsPipelineHandle unorm = pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool createdUnorm).Value;
        Assert.True(createdUnorm);
        Assert.NotEqual(srgb, unorm);
        Assert.Equal(srgb, pipelines.GetOrCreate(TextureFormat.Bgra8UnormSrgb, out bool createdSrgb).Value);
        Assert.Equal(unorm, pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool createdUnormAgain).Value);
        Assert.False(createdSrgb || createdUnormAgain);
        Assert.Equal(2, rig.Backend.GraphicsPipelines.Count);
        Assert.Equal(7, rig.LiveObjects);
    }

    [Theory]
    [InlineData(FormatSupport.ColorTarget)]
    [InlineData(FormatSupport.Blendable)]
    public void UnsupportedFormat_ReturnsUnsupported(FormatSupport missing)
    {
        using var rig = new GpuRig();
        rig.Script.FormatSupport = f => f == TextureFormat.Rgba16Float ? FakeBackendScript.DefaultFormatSupport(f) & ~missing : FakeBackendScript.DefaultFormatSupport(f);
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;

        Result<GraphicsPipelineHandle> result = pipelines.GetOrCreate(TextureFormat.Rgba16Float, out bool created);

        // The overlay refuses it itself (the message is its own), creating nothing.
        Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
        Assert.Equal($"Overlay: the target format Rgba16Float lacks {missing}, which the overlay's blended pipeline needs.", result.Error.Message);
        Assert.Equal((false, 0, 5), (created, rig.Backend.GraphicsPipelines.Count, rig.LiveObjects));

        // Nothing is kept: the next request is refused the same way, and a supported format still works.
        Assert.Equal(result.Error, pipelines.GetOrCreate(TextureFormat.Rgba16Float, out _).Error);
        Assert.True(pipelines.GetOrCreate(TextureFormat.Rgba8Unorm, out bool supported).IsSuccess);
        Assert.True(supported);
    }

    [Fact]
    public void DeviceCreationFails_ReturnsErrorAndRetries()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;
        var scripted = new EngineError(ErrorKind.OutOfMemory, "scripted pipeline failure", 3);
        rig.Backend.FailAfter(FakeBackendOperation.CreateGraphicsPipeline, 0, scripted);

        Result<GraphicsPipelineHandle> result = pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool created);

        Assert.Equal(scripted, result.Error);
        Assert.Equal((false, 5), (created, rig.LiveObjects));

        // The failure isn't kept: the next request creates the pipeline.
        Assert.True(pipelines.GetOrCreate(TextureFormat.Bgra8Unorm, out bool retried).IsSuccess);
        Assert.Equal((true, 6), (retried, rig.LiveObjects));
    }

    [Theory]
    [InlineData(TextureFormat.Undefined)]
    [InlineData((TextureFormat)(-1))]
    [InlineData(TextureFormat.Depth32Float + 1)]
    public void UndefinedFormat_Throws(TextureFormat format)
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();

        ArgumentOutOfRangeException e = Assert.Throws<ArgumentOutOfRangeException>(() => overlay.Gpu!.Pipelines.GetOrCreate(format, out _));

        Assert.Equal("format", e.ParamName);
        Assert.Contains("Overlay: not a defined TextureFormat other than Undefined.", e.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Backend.GraphicsPipelines);
    }

    [Fact]
    public void FirstAndLastDefinedFormats_AreAccepted()
    {
        using var rig = new GpuRig();
        using Overlay overlay = rig.Create();
        PipelineTable pipelines = overlay.Gpu!.Pipelines;

        // R8Unorm, the first, renders and blends on the fake; Depth32Float, the last, isn't a colour target there.
        Assert.True(pipelines.GetOrCreate(TextureFormat.R8Unorm, out bool first).IsSuccess);
        Assert.Equal(ErrorKind.Unsupported, pipelines.GetOrCreate(TextureFormat.Depth32Float, out bool last).Error.Kind);
        Assert.True(first);
        Assert.False(last);
    }
}
