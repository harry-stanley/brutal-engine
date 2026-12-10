using System;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Tests.Shaders;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;

/// <summary>
/// The cooked triangle shaders drawn through the public <see cref="GraphicsDevice"/> API: two shader modules, an empty
/// pipeline layout, a pipeline for one color target format, and a vertex buffer written with
/// <see cref="GraphicsDevice.WriteBuffer"/>. <see cref="Dispose"/> destroys all of them.
/// </summary>
/// <remarks>
/// Vertices 0 to 2 are a red triangle in the left half, apex up; 3 to 5 a green one in the right half (a float2 clip
/// position and a float4 color, 24 bytes each). Clip-space y is up: the backend flips every viewport.
/// </remarks>
internal sealed class TriangleDraw : IDisposable
{
    /// <summary>The six vertices: x, y, r, g, b, a.</summary>
    public static readonly float[] Vertices =
    [
        -0.9f, -0.9f, 1, 0, 0, 1, -0.1f, -0.9f, 1, 0, 0, 1, -0.5f, 0.9f, 1, 0, 0, 1,
        0.1f, -0.9f, 0, 1, 0, 1, 0.9f, -0.9f, 0, 1, 0, 1, 0.5f, 0.9f, 0, 1, 0, 1,
    ];

    private readonly GraphicsDevice _device;
    private readonly ShaderModuleHandle _vertex;
    private readonly ShaderModuleHandle _fragment;
    private readonly PipelineLayoutHandle _layout;
    private readonly GraphicsPipelineHandle _pipeline;
    private readonly BufferHandle _vertices;

    public TriangleDraw(GraphicsDevice device, TextureFormat format)
    {
        _device = device;
        _vertex = Created(device.CreateShaderModule(TestShaders.Module(TestShaders.Vertex, "triangle vertex")));
        _fragment = Created(device.CreateShaderModule(TestShaders.Module(TestShaders.Fragment, "triangle fragment")));
        _layout = Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = Array.Empty<BindGroupLayoutHandle>(), DebugName = "triangle layout" }));
        _pipeline = Created(device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = _layout,
            Vertex = new ShaderStage(_vertex, "main"),
            Fragment = new ShaderStage(_fragment, "main"),
            VertexBuffers = new VertexBufferLayout[] { new(24, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0), new(1, VertexFormat.Float32x4, 8) }) },
            Topology = PrimitiveTopology.TriangleList,
            ColorTargets = new ColorTargetState[] { new(format, null) },
            DebugName = "triangle",
        }));
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(Vertices.AsSpan());
        _vertices = Created(device.CreateBuffer(new BufferDescription { Size = bytes.Length, Usage = BufferUsage.Vertex | BufferUsage.CopyDestination, DebugName = "triangle vertices" }));
        Result written = device.WriteBuffer(_vertices, 0, bytes);
        Assert.True(written.IsSuccess, written.ToString());
    }

    /// <summary>Draws both triangles in an open render pass. Allocates nothing.</summary>
    public void Record(RenderPassEncoder pass)
    {
        pass.SetPipeline(_pipeline);
        pass.SetVertexBuffer(0, _vertices);
        pass.Draw(new DrawArguments(6));
    }

    public void Dispose()
    {
        _device.Destroy(_vertices);
        _device.Destroy(_pipeline);
        _device.Destroy(_layout);
        _device.Destroy(_fragment);
        _device.Destroy(_vertex);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
