using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Conformance.Shaders;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Passes;

/// <summary>
/// What the Passes tests draw with: the pass shaders, an empty pipeline layout, a 64x64 <see cref="TextureFormat.Rgba8Unorm"/>
/// target and its readback buffer, plus the pipelines and vertex buffers a test asks for. <see cref="Dispose"/>
/// destroys all of them.
/// </summary>
/// <remarks>
/// The standard vertex is a Float32x3 position and a Float32x4 colour, 28 bytes (<see cref="Standard"/>). Clip-space y
/// is up and the target's row 0 is its top: the backend flips every viewport (docs/design/graphics.md section 9).
/// </remarks>
internal sealed class PassKit : IDisposable
{
    /// <summary>The target's width and height in pixels.</summary>
    public const int Extent = 64;

    private const int Pitch = TextureBufferCopy.RowPitchAlignment;

    private readonly List<GraphicsPipelineHandle> _pipelines = [];
    private readonly List<BufferHandle> _buffers = [];
    private readonly Dictionary<string, ShaderModuleHandle> _modules = [];
    private readonly PipelineLayoutHandle _layout;
    private readonly BufferHandle _readback;

    public PassKit(GraphicsDevice device)
    {
        Device = device;
        _layout = Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = Array.Empty<BindGroupLayoutHandle>(), DebugName = "pass layout" }));
        Target = Created(device.CreateTexture(new TextureDescription
        {
            Format = TextureFormat.Rgba8Unorm,
            Width = Extent,
            Height = Extent,
            Usage = TextureUsage.ColorTarget | TextureUsage.CopySource,
            DebugName = "pass target",
        }));
        _readback = UploadKit.CreateReadback(device, Pitch * Extent);
    }

    /// <summary>Gets the standard vertex layout: a Float32x3 position at location 0, a Float32x4 colour at location 1.</summary>
    public static VertexBufferLayout Standard { get; } =
        new(28, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x3, 0), new(1, VertexFormat.Float32x4, 12) });

    /// <summary>Gets the target's size.</summary>
    public static Size Size => new(Extent, Extent);

    /// <summary>Gets the device everything is made on.</summary>
    public GraphicsDevice Device { get; }

    /// <summary>Gets the 64x64 Rgba8Unorm render target.</summary>
    public TextureHandle Target { get; }

    /// <summary>Creates a pipeline drawing triangle lists into the target's format; <see cref="Dispose"/> destroys it.</summary>
    public GraphicsPipelineHandle Pipeline(ReadOnlyMemory<VertexBufferLayout> vertexBuffers, BlendState? blend = null, DepthState? depth = null, string vertex = ConformanceShaders.Vertex)
    {
        GraphicsPipelineHandle pipeline = Created(Device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = _layout,
            Vertex = new ShaderStage(Module(vertex), "main"),
            Fragment = new ShaderStage(Module(ConformanceShaders.Fragment), "main"),
            VertexBuffers = vertexBuffers,
            Topology = PrimitiveTopology.TriangleList,
            Depth = depth,
            ColorTargets = new ColorTargetState[] { new(TextureFormat.Rgba8Unorm, blend) },
            DebugName = "pass pipeline",
        }));
        _pipelines.Add(pipeline);
        return pipeline;
    }

    /// <summary>Creates a vertex buffer holding <paramref name="data"/>, written before the next frame.</summary>
    public BufferHandle Vertices<T>(ReadOnlySpan<T> data)
        where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(data);
        BufferHandle buffer = UploadKit.CreateBuffer(Device, bytes.Length, BufferUsage.Vertex | BufferUsage.CopyDestination, "pass vertices");
        _buffers.Add(buffer);
        UploadKit.Succeeded(Device.WriteBuffer(buffer, 0, bytes));
        return buffer;
    }

    /// <summary>Begins a render pass on the target alone.</summary>
    public RenderPassEncoder Begin(CommandList commands, LoadOp load, ColorValue clear, StoreOp store = StoreOp.Store) =>
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(Device.GetDefaultView(Target), load, store, clear)] });

    /// <summary>Records a copy of the whole target into the readback buffer.</summary>
    public void CopyTarget(CommandList commands) => commands.CopyTextureToBuffer(new TextureBufferCopy
    {
        Texture = new TextureLocation(Target),
        Region = new TextureRegion(0, 0, Extent, Extent),
        Buffer = _readback,
        BytesPerRow = Pitch,
    });

    /// <summary>Waits for the GPU and returns the last copied target as tightly packed RGBA rows, top row first.</summary>
    public byte[] ReadTarget()
    {
        byte[] read = UploadKit.Read(Device, _readback, Pitch * Extent);
        byte[] image = new byte[Extent * Extent * 4];
        for (int y = 0; y < Extent; y++)
        {
            read.AsSpan(y * Pitch, Extent * 4).CopyTo(image.AsSpan(y * Extent * 4));
        }

        return image;
    }

    /// <summary>Six standard vertices covering the clip-space rectangle (x0, y0)-(x1, y1) at depth z in one colour.</summary>
    public static float[] Quad(float x0, float y0, float x1, float y1, float z, ColorValue color)
    {
        float[] v = new float[6 * 7];
        ReadOnlySpan<(float X, float Y)> corners = [(x0, y0), (x1, y0), (x1, y1), (x0, y0), (x1, y1), (x0, y1)];
        for (int i = 0; i < 6; i++)
        {
            v[(i * 7) + 0] = corners[i].X;
            v[(i * 7) + 1] = corners[i].Y;
            v[(i * 7) + 2] = z;
            v[(i * 7) + 3] = color.R;
            v[(i * 7) + 4] = color.G;
            v[(i * 7) + 5] = color.B;
            v[(i * 7) + 6] = color.A;
        }

        return v;
    }

    /// <summary>Asserts every channel of pixel (x, y) is within <paramref name="tolerance"/> of <paramref name="expected"/>.</summary>
    public static void AssertPixel(byte[] image, int x, int y, ReadOnlySpan<int> expected, int tolerance = 1)
    {
        ReadOnlySpan<byte> pixel = image.AsSpan(((y * Extent) + x) * 4, 4);
        for (int c = 0; c < 4; c++)
        {
            Assert.True(
                Math.Abs(pixel[c] - expected[c]) <= tolerance,
                $"pixel ({x}, {y}) is ({pixel[0]}, {pixel[1]}, {pixel[2]}, {pixel[3]}), expected ({expected[0]}, {expected[1]}, {expected[2]}, {expected[3]}) within {tolerance}");
        }
    }

    /// <summary>Converts a colour to 8-bit unorm channels, as the target stores it.</summary>
    public static int[] Bytes(ColorValue color) =>
        [(int)Math.Round(color.R * 255), (int)Math.Round(color.G * 255), (int)Math.Round(color.B * 255), (int)Math.Round(color.A * 255)];

    public void Dispose()
    {
        foreach (GraphicsPipelineHandle pipeline in _pipelines)
        {
            Device.Destroy(pipeline);
        }

        foreach (BufferHandle buffer in _buffers)
        {
            Device.Destroy(buffer);
        }

        foreach (ShaderModuleHandle module in _modules.Values)
        {
            Device.Destroy(module);
        }

        Device.Destroy(_readback);
        Device.Destroy(Target);
        Device.Destroy(_layout);
    }

    /// <summary>Asserts a creation succeeded, naming its error otherwise.</summary>
    public static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }

    private ShaderModuleHandle Module(string name)
    {
        if (!_modules.TryGetValue(name, out ShaderModuleHandle module))
        {
            module = Created(Device.CreateShaderModule(ConformanceShaders.Module(name)));
            _modules.Add(name, module);
        }

        return module;
    }
}
