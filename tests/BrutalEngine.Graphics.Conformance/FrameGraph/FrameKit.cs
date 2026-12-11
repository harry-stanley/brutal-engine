using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Conformance.Passes;
using BrutalEngine.Graphics.Conformance.Shaders;
using BrutalEngine.Graphics.Conformance.Uploads;

namespace BrutalEngine.Graphics.Conformance.FrameGraph;

/// <summary>
/// What the Frame graph and Bind groups tests render, sample and dispatch with: sample.slang's pipeline drawing a
/// full-target quad into a 64x64 <see cref="TextureFormat.Rgba8Unorm"/> target, its bind group layout (a sampled texture
/// at binding 0, a sampler at 1 and a <see cref="Tint"/> uniform block at 2, all fragment-visible), a nearest sampler and
/// an identity tint, plus compute.slang's pipeline and the textures, buffers and groups a test asks for.
/// <see cref="Dispose"/> destroys all of them.
/// </summary>
/// <remarks>
/// The quad's per-vertex colours are its texture coordinates, (0, 0) at the target's top-left corner, so target pixel
/// (x, y) samples texel (x, y) of a 64x64 texture: the pixel centre lands on the texel centre, which a nearest sampler
/// reads exactly.
/// </remarks>
internal sealed class FrameKit : IDisposable
{
    /// <summary>The width and height of the target and of the textures <see cref="Texture"/> creates.</summary>
    public const int Extent = PassKit.Extent;

    /// <summary>The compute output's size in words: group slots at 32 + x + 4y + 16z, up to z 2 (compute.slang).</summary>
    public const int ComputeWords = 96;

    /// <summary>The bytes per row of a copied image: one row of 64 RGBA8 pixels, padded to the copy pitch.</summary>
    public const int Pitch = TextureBufferCopy.RowPitchAlignment;

    /// <summary>The bytes one copied image takes in a readback buffer.</summary>
    public const int ImageBytes = Pitch * Extent;

    // compute.slang's push block: a Matrix4x4 and a Matrix3x2.
    private const int ComputePushBytes = 88;

    private readonly List<BufferHandle> _buffers = [];
    private readonly List<TextureHandle> _textures = [];
    private readonly List<BindGroupHandle> _groups = [];
    private readonly List<GraphicsPipelineHandle> _pipelines = [];
    private readonly ShaderModuleHandle _vertex;
    private readonly ShaderModuleHandle _sample;
    private readonly ShaderModuleHandle _compute;
    private readonly PipelineLayoutHandle _layout;
    private readonly PipelineLayoutHandle _computeLayout;
    private readonly GraphicsPipelineHandle _pipeline;
    private readonly ComputePipelineHandle _computePipeline;
    private readonly BufferHandle _quad;

    public FrameKit(GraphicsDevice device)
    {
        Device = device;
        _vertex = PassKit.Created(device.CreateShaderModule(ConformanceShaders.Module(ConformanceShaders.Vertex)));
        _sample = PassKit.Created(device.CreateShaderModule(ConformanceShaders.Module(ConformanceShaders.Sample)));
        _compute = PassKit.Created(device.CreateShaderModule(ConformanceShaders.Module(ConformanceShaders.Compute)));
        SampleLayout = CreateSampleLayout(device, "sample group");
        _layout = PassKit.Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { SampleLayout }, DebugName = "sample layout" }));
        _pipeline = SamplePipeline(TextureFormat.Rgba8Unorm);
        StorageLayout = PassKit.Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.StorageBuffer) }, DebugName = "storage group" }));
        _computeLayout = PassKit.Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { StorageLayout }, PushConstants = new PushConstantRange(ShaderStages.Compute, ComputePushBytes), DebugName = "storage layout" }));
        _computePipeline = PassKit.Created(device.CreateComputePipeline(new ComputePipelineDescription { Layout = _computeLayout, Compute = new ShaderStage(_compute, "main"), DebugName = "storage pipeline" }));
        Sampler = PassKit.Created(device.CreateSampler(new SamplerDescription { DebugName = "nearest" }));
        Target = Texture(TextureUsage.ColorTarget | TextureUsage.CopySource, "sample target");
        IdentityTint = Uniform(Tint.Identity, "identity tint");
        _quad = Buffer(7 * 4 * 6, BufferUsage.Vertex | BufferUsage.CopyDestination, "uv quad");
        UploadKit.Succeeded(device.WriteBuffer(_quad, 0, MemoryMarshal.AsBytes(UvQuad().AsSpan())));
    }

    /// <summary>Gets the device everything is made on.</summary>
    public GraphicsDevice Device { get; }

    /// <summary>Gets the sample pipeline's bind group layout: texture 0, sampler 1, uniform 2, fragment-visible.</summary>
    public BindGroupLayoutHandle SampleLayout { get; }

    /// <summary>Gets the compute pipeline's bind group layout: one storage buffer at binding 0.</summary>
    public BindGroupLayoutHandle StorageLayout { get; }

    /// <summary>Gets the nearest sampler (the <see cref="SamplerDescription"/> defaults).</summary>
    public SamplerHandle Sampler { get; }

    /// <summary>Gets the 64x64 render target the sample pipeline draws into.</summary>
    public TextureHandle Target { get; }

    /// <summary>Gets a uniform buffer holding <see cref="Tint.Identity"/>.</summary>
    public BufferHandle IdentityTint { get; }

    /// <summary>Creates a bind group layout with the sample pipeline's three entries; the caller destroys it.</summary>
    public static BindGroupLayoutHandle CreateSampleLayout(GraphicsDevice device, string name) =>
        PassKit.Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Fragment, BindingType.SampledTexture),
                new(1, ShaderStages.Fragment, BindingType.Sampler),
                new(2, ShaderStages.Fragment, BindingType.UniformBuffer),
            },
            DebugName = name,
        }));

    /// <summary>Creates sample.slang's pipeline for targets of <paramref name="format"/>; <see cref="Dispose"/> destroys it.</summary>
    public GraphicsPipelineHandle SamplePipeline(TextureFormat format)
    {
        GraphicsPipelineHandle pipeline = PassKit.Created(Device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = _layout,
            Vertex = new ShaderStage(_vertex, "main"),
            Fragment = new ShaderStage(_sample, "main"),
            VertexBuffers = new[] { PassKit.Standard },
            Topology = PrimitiveTopology.TriangleList,
            ColorTargets = new ColorTargetState[] { new(format, null) },
            DebugName = "sample pipeline",
        }));
        _pipelines.Add(pipeline);
        return pipeline;
    }

    /// <summary>Creates a 64x64 <see cref="TextureFormat.Rgba8Unorm"/> texture; <see cref="Dispose"/> destroys it.</summary>
    public TextureHandle Texture(TextureUsage usage, string name)
    {
        TextureHandle texture = PassKit.Created(Device.CreateTexture(new TextureDescription { Format = TextureFormat.Rgba8Unorm, Width = Extent, Height = Extent, Usage = usage, DebugName = name }));
        _textures.Add(texture);
        return texture;
    }

    /// <summary>Creates a buffer; <see cref="Dispose"/> destroys it.</summary>
    public BufferHandle Buffer(long size, BufferUsage usage, string name)
    {
        BufferHandle buffer = UploadKit.CreateBuffer(Device, size, usage, name);
        _buffers.Add(buffer);
        return buffer;
    }

    /// <summary>Creates a readback buffer for <paramref name="images"/> copied images; <see cref="Dispose"/> destroys it.</summary>
    public BufferHandle Readback(int images = 1)
    {
        BufferHandle buffer = UploadKit.CreateReadback(Device, (long)ImageBytes * images);
        _buffers.Add(buffer);
        return buffer;
    }

    /// <summary>Creates a uniform buffer holding <paramref name="tint"/>, written before the next frame.</summary>
    public BufferHandle Uniform(in Tint tint, string name)
    {
        BufferHandle buffer = Buffer(Tint.Size, BufferUsage.Uniform | BufferUsage.CopyDestination, name);
        UploadKit.Succeeded(Device.WriteBuffer(buffer, 0, tint.ToBytes()));
        return buffer;
    }

    /// <summary>Creates a persistent sample group over <paramref name="texture"/>'s default view, the nearest sampler and a tint.</summary>
    public BindGroupHandle SampleGroup(TextureHandle texture, BufferBinding tint, string name = "sample group")
    {
        BindGroupHandle group = PassKit.Created(Device.CreateBindGroup(new BindGroupDescription
        {
            Layout = SampleLayout,
            Entries = [BindGroupEntry.FromTexture(0, Device.GetDefaultView(texture)), BindGroupEntry.FromSampler(1, Sampler), BindGroupEntry.FromBuffer(2, tint)],
            DebugName = name,
        }));
        _groups.Add(group);
        return group;
    }

    /// <summary>Creates a persistent storage group over <paramref name="storage"/>; <see cref="Dispose"/> destroys it.</summary>
    public BindGroupHandle StorageGroup(BufferBinding storage)
    {
        BindGroupHandle group = PassKit.Created(Device.CreateBindGroup(new BindGroupDescription { Layout = StorageLayout, Entries = [BindGroupEntry.FromBuffer(0, storage)], DebugName = "storage group" }));
        _groups.Add(group);
        return group;
    }

    /// <summary>Records a render pass that clears <paramref name="texture"/> to <paramref name="color"/>: a color-target write.</summary>
    public void Clear(CommandList commands, TextureHandle texture, ColorValue color) =>
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(Device.GetDefaultView(texture), LoadOp.Clear, StoreOp.Store, color)] }).End();

    /// <summary>
    /// Begins a render pass on <paramref name="view"/> (by default the target's), cleared to transparent black, with
    /// <paramref name="pipeline"/> (by default the target's sample pipeline) and the quad set.
    /// </summary>
    public RenderPassEncoder BeginSample(CommandList commands, TextureViewHandle view = default, GraphicsPipelineHandle pipeline = default)
    {
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(view.IsNull ? Device.GetDefaultView(Target) : view, LoadOp.Clear, StoreOp.Store, default)] });
        pass.SetPipeline(pipeline.IsNull ? _pipeline : pipeline);
        pass.SetVertexBuffer(0, _quad);
        return pass;
    }

    /// <summary>Records a render pass that samples through <paramref name="group"/> into every pixel of the target, or of <paramref name="view"/>.</summary>
    public void Sample(CommandList commands, BindGroupHandle group, TextureViewHandle view = default, GraphicsPipelineHandle pipeline = default)
    {
        RenderPassEncoder pass = BeginSample(commands, view, pipeline);
        pass.SetBindGroup(0, group);
        pass.Draw(new DrawArguments(6));
        pass.End();
    }

    /// <summary>Records a compute pass, labelled <paramref name="label"/>, that runs compute.slang over the grid on <paramref name="group"/>'s storage buffer.</summary>
    public void Dispatch(CommandList commands, BindGroupHandle group, int groupsX, int groupsY, int groupsZ, DebugLabel label = default)
    {
        ComputePassEncoder pass = commands.BeginComputePass(label);
        pass.SetPipeline(_computePipeline);
        pass.SetBindGroup(0, group);
        pass.PushConstants(default(ComputePush));
        pass.Dispatch(groupsX, groupsY, groupsZ);
        pass.End();
    }

    /// <summary>Records a copy of the whole target into image slot <paramref name="image"/> of a readback buffer.</summary>
    public void CopyTarget(CommandList commands, BufferHandle readback, int image = 0) => commands.CopyTextureToBuffer(new TextureBufferCopy
    {
        Texture = new TextureLocation(Target),
        Region = new TextureRegion(0, 0, Extent, Extent),
        Buffer = readback,
        BufferOffset = (long)ImageBytes * image,
        BytesPerRow = Pitch,
    });

    /// <summary>Waits for the GPU and returns every copied image of a readback buffer as tightly packed RGBA rows.</summary>
    public byte[][] ReadImages(BufferHandle readback, int images = 1)
    {
        byte[] read = UploadKit.Read(Device, readback, ImageBytes * images);
        byte[][] result = new byte[images][];
        for (int i = 0; i < images; i++)
        {
            result[i] = new byte[Extent * Extent * 4];
            for (int y = 0; y < Extent; y++)
            {
                read.AsSpan((i * ImageBytes) + (y * Pitch), Extent * 4).CopyTo(result[i].AsSpan(y * Extent * 4));
            }
        }

        return result;
    }

    /// <summary>
    /// Returns 64x64 tightly packed RGBA8 texels, each quadrant one colour: top-left, top-right, bottom-left, bottom-right.
    /// </summary>
    public static byte[] Quadrants(ReadOnlySpan<int> topLeft, ReadOnlySpan<int> topRight, ReadOnlySpan<int> bottomLeft, ReadOnlySpan<int> bottomRight)
    {
        byte[] texels = new byte[Extent * Extent * 4];
        for (int y = 0; y < Extent; y++)
        {
            for (int x = 0; x < Extent; x++)
            {
                ReadOnlySpan<int> color = y < Extent / 2 ? (x < Extent / 2 ? topLeft : topRight) : (x < Extent / 2 ? bottomLeft : bottomRight);
                for (int c = 0; c < 4; c++)
                {
                    texels[(((y * Extent) + x) * 4) + c] = (byte)color[c];
                }
            }
        }

        return texels;
    }

    /// <summary>Asserts one pixel in each quadrant of a 64x64 image has the quadrant's colour, within 1 per channel.</summary>
    public static void AssertQuadrants(byte[] image, ReadOnlySpan<int> topLeft, ReadOnlySpan<int> topRight, ReadOnlySpan<int> bottomLeft, ReadOnlySpan<int> bottomRight)
    {
        PassKit.AssertPixel(image, 10, 10, topLeft);
        PassKit.AssertPixel(image, 50, 10, topRight);
        PassKit.AssertPixel(image, 10, 50, bottomLeft);
        PassKit.AssertPixel(image, 50, 50, bottomRight);
    }

    /// <summary>Returns the compute output's expected words after a dispatch over a groupsX x groupsY x groupsZ grid.</summary>
    public static uint[] ExpectedGroups(int groupsX, int groupsY, int groupsZ)
    {
        uint[] words = new uint[ComputeWords];
        for (int z = 0; z < groupsZ; z++)
        {
            for (int y = 0; y < groupsY; y++)
            {
                for (int x = 0; x < groupsX; x++)
                {
                    words[32 + x + (y * 4) + (z * 16)] = 0x80000000u | (uint)x | ((uint)y << 8) | ((uint)z << 16);
                }
            }
        }

        // Group (0, 0, 0) also writes the zero push constants into words 0 to 21, which leaves them zero.
        return words;
    }

    public void Dispose()
    {
        foreach (BindGroupHandle group in _groups)
        {
            Device.Destroy(group);
        }

        foreach (BufferHandle buffer in _buffers)
        {
            Device.Destroy(buffer);
        }

        foreach (TextureHandle texture in _textures)
        {
            Device.Destroy(texture);
        }

        Device.Destroy(Sampler);
        Device.Destroy(_computePipeline);
        foreach (GraphicsPipelineHandle pipeline in _pipelines)
        {
            Device.Destroy(pipeline);
        }

        Device.Destroy(_computeLayout);
        Device.Destroy(_layout);
        Device.Destroy(StorageLayout);
        Device.Destroy(SampleLayout);
        Device.Destroy(_compute);
        Device.Destroy(_sample);
        Device.Destroy(_vertex);
    }

    // Six standard vertices covering the target, each colour its texture coordinates: u = (x + 1) / 2, v = (1 - y) / 2.
    private static float[] UvQuad()
    {
        float[] v = new float[6 * 7];
        ReadOnlySpan<(float X, float Y)> corners = [(-1, -1), (1, -1), (1, 1), (-1, -1), (1, 1), (-1, 1)];
        for (int i = 0; i < 6; i++)
        {
            v[(i * 7) + 0] = corners[i].X;
            v[(i * 7) + 1] = corners[i].Y;
            v[(i * 7) + 3] = (corners[i].X + 1) / 2;
            v[(i * 7) + 4] = (1 - corners[i].Y) / 2;
            v[(i * 7) + 6] = 1;
        }

        return v;
    }

    // compute.slang's push block: a Matrix4x4 then a Matrix3x2, 88 bytes; the kit pushes zeros.
    [StructLayout(LayoutKind.Sequential)]
    private struct ComputePush
    {
        public Matrix4x4 Transform;
        public Matrix3x2 Affine;
    }
}
