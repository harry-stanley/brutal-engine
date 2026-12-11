using System;
using System.Numerics;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Conformance.Shaders;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Passes;

/// <summary>
/// The Passes and pipelines category (docs/design/graphics.md section 15, sections 7 and 9 for the rules): clears with
/// each load and store op, vertex formats, blending presets, depth, viewport and scissor, push constants with the matrix
/// round trip, and compute writes. The triangle golden image is in <c>GoldenTests</c>.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class PassTests
{
    // The compute output's size in words: the matrices (0 to 21), then a group slot at 32 + x + 4y + 16z up to z 2.
    private const int Words = 96;

    private static readonly ColorValue _red = new(1, 0, 0, 1);
    private static readonly ColorValue _green = new(0, 1, 0, 1);
    private static readonly ColorValue _blue = new(0, 0, 1, 1);

    public static TheoryData<LoadOp, StoreOp> ColorOps => new()
    {
        { LoadOp.Clear, StoreOp.Store }, { LoadOp.Load, StoreOp.Store }, { LoadOp.DontCare, StoreOp.Store },
        { LoadOp.Clear, StoreOp.DontCare }, { LoadOp.Load, StoreOp.DontCare }, { LoadOp.DontCare, StoreOp.DontCare },
    };

    // Frame: pass 1 clears the target red and stores it; pass 2 opens it with the op pair under test and a green clear
    // colour, and draws blue over the left half. With Store, the left half is blue; the right half is green after Clear
    // and red after Load (DontCare leaves it undefined). StoreOp.DontCare leaves the whole target undefined, so those
    // rows only show the pass runs validation-clean.
    [Theory]
    [MemberData(nameof(ColorOps))]
    public void Clear_EachColorLoadStoreOp(LoadOp load, StoreOp store) => ConformanceFixture.Run(fixture =>
    {
        using var kit = new PassKit(fixture.Device);
        GraphicsPipelineHandle pipeline = kit.Pipeline(new[] { PassKit.Standard });
        BufferHandle left = kit.Vertices<float>(PassKit.Quad(-1, -1, 0, 1, 0, _blue));
        Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out CommandList commands));
        kit.Begin(commands, LoadOp.Clear, _red).End();
        RenderPassEncoder pass = kit.Begin(commands, load, _green, store);
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, left);
        pass.Draw(new DrawArguments(6));
        pass.End();
        kit.CopyTarget(commands);
        Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));

        byte[] image = kit.ReadTarget();
        if (store == StoreOp.DontCare)
        {
            return;
        }

        PassKit.AssertPixel(image, 10, 30, PassKit.Bytes(_blue));
        if (load != LoadOp.DontCare)
        {
            PassKit.AssertPixel(image, 50, 30, PassKit.Bytes(load == LoadOp.Clear ? _green : _red));
        }
    });

    // A Depth32Float attachment cleared to 0.25 and stored, then opened again with the op under test (clear value 0.75)
    // and stored, then copied out: Load keeps 0.25, Clear gives 0.75; DontCare leaves it undefined.
    [Theory]
    [InlineData(LoadOp.Load)]
    [InlineData(LoadOp.Clear)]
    [InlineData(LoadOp.DontCare)]
    public void Clear_EachDepthLoadOp(LoadOp load) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        TextureHandle depth = PassKit.Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Depth32Float, Width = 8, Height = 8, Usage = TextureUsage.DepthStencilTarget | TextureUsage.CopySource, DebugName = "depth" }));
        BufferHandle readback = UploadKit.CreateReadback(device, TextureBufferCopy.RowPitchAlignment * 8);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(device.GetDefaultView(depth), LoadOp.Clear, StoreOp.Store, 0.25f) }).End();
        commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [], Depth = new DepthAttachment(device.GetDefaultView(depth), load, StoreOp.Store, 0.75f) }).End();
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(depth, Aspect: TextureAspect.Depth), Region = new TextureRegion(0, 0, 8, 8), Buffer = readback, BytesPerRow = TextureBufferCopy.RowPitchAlignment });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        byte[] read = UploadKit.Read(device, readback, TextureBufferCopy.RowPitchAlignment * 8);
        if (load != LoadOp.DontCare)
        {
            float expected = load == LoadOp.Load ? 0.25f : 0.75f;
            Assert.Equal(expected, BitConverter.ToSingle(read.AsSpan(0, 4)));
            Assert.Equal(expected, BitConverter.ToSingle(read.AsSpan((TextureBufferCopy.RowPitchAlignment * 7) + 28, 4)));
        }

        device.Destroy(readback);
        device.Destroy(depth);
    });

    // Colour (0.25, 0.5, 0.75, 1) in each float vertex format, from a second vertex buffer (positions come from slot 0):
    // a format with fewer components gets the API's defaults (0 for green and blue, 1 for alpha). Unorm8x4 carries the
    // bytes 64, 128, 191, 255.
    [Theory]
    [InlineData(VertexFormat.Float32, 64, 0, 0, 255)]
    [InlineData(VertexFormat.Float32x2, 64, 128, 0, 255)]
    [InlineData(VertexFormat.Float32x3, 64, 128, 191, 255)]
    [InlineData(VertexFormat.Float32x4, 64, 128, 191, 255)]
    [InlineData(VertexFormat.Float16x2, 64, 128, 0, 255)]
    [InlineData(VertexFormat.Float16x4, 64, 128, 191, 255)]
    [InlineData(VertexFormat.Unorm8x4, 64, 128, 191, 255)]
    public void VertexFormat_FloatInputs_DeliverColor(VertexFormat format, int r, int g, int b, int a) => ConformanceFixture.Run(fixture =>
    {
        using var kit = new PassKit(fixture.Device);
        (byte[] color, int stride) = EncodeColor(format);
        GraphicsPipelineHandle pipeline = kit.Pipeline(new VertexBufferLayout[]
        {
            new(8, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0) }),
            new(stride, VertexStepMode.Vertex, new VertexAttribute[] { new(1, format, 0) }),
        });
        BufferHandle positions = kit.Vertices<float>(FullScreen());
        byte[] colors = new byte[stride * 6];
        for (int i = 0; i < 6; i++)
        {
            color.CopyTo(colors, stride * i);
        }

        BufferHandle colorBuffer = kit.Vertices<byte>(colors);
        DrawOnce(fixture.Device, kit, pass =>
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, positions);
            pass.SetVertexBuffer(1, colorBuffer);
            pass.Draw(new DrawArguments(6));
        });

        PassKit.AssertPixel(kit.ReadTarget(), 32, 32, [r, g, b, a]);
    });

    // One attribute of each integer format (Uint8x4 51, Uint32 600, Uint32x2 y 200, Sint32 -800) through pass.slang's
    // vertInts, which maps them to (51/255, 600/1000, 200/1000, 800/1000): bytes (51, 153, 51, 204).
    [Fact]
    public void VertexFormat_IntegerInputs_DeliverValues() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new PassKit(fixture.Device);
        GraphicsPipelineHandle pipeline = kit.Pipeline(
            new VertexBufferLayout[]
            {
                new(8, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x2, 0) }),
                new(24, VertexStepMode.Vertex, new VertexAttribute[]
                {
                    new(1, VertexFormat.Uint8x4, 0), new(2, VertexFormat.Uint32, 4), new(3, VertexFormat.Uint32x2, 8), new(4, VertexFormat.Sint32, 16),
                }),
            },
            vertex: ConformanceShaders.IntegerVertex);
        BufferHandle positions = kit.Vertices<float>(FullScreen());
        int[] attributes = new int[6 * 6];
        for (int i = 0; i < 6; i++)
        {
            attributes[(i * 6) + 0] = 51 | (7 << 8) | (9 << 16) | (11 << 24);
            attributes[(i * 6) + 1] = 600;
            attributes[(i * 6) + 2] = 13;
            attributes[(i * 6) + 3] = 200;
            attributes[(i * 6) + 4] = -800;
        }

        BufferHandle values = kit.Vertices<int>(attributes);
        DrawOnce(fixture.Device, kit, pass =>
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, positions);
            pass.SetVertexBuffer(1, values);
            pass.Draw(new DrawArguments(6));
        });

        PassKit.AssertPixel(kit.ReadTarget(), 32, 32, [51, 153, 51, 204]);
    });

    // A full-target quad of colour (0.8, 0.2, 0.4, 0.6) drawn over a (0.2, 0.4, 0.6, 0.4) clear with each preset (and
    // none), compared with the preset's documented factors (BlendState): source * srcFactor + destination * dstFactor,
    // clamped to 1. Every input is an exact 8-bit value, so 2 steps of tolerance cover the blend unit's rounding.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Blend_Presets_FollowTheirFactors(int preset) => ConformanceFixture.Run(fixture =>
    {
        using var kit = new PassKit(fixture.Device);
        var source = new ColorValue(0.8f, 0.2f, 0.4f, 0.6f);
        var destination = new ColorValue(0.2f, 0.4f, 0.6f, 0.4f);
        (BlendState? blend, ColorValue expected) = preset switch
        {
            0 => ((BlendState?)null, source),
            1 => (BlendState.AlphaBlending, Blend(source, destination, source.A, 1 - source.A, 1, 1 - source.A)),
            2 => (BlendState.PremultipliedAlpha, Blend(source, destination, 1, 1 - source.A, 1, 1 - source.A)),
            _ => (BlendState.Additive, Blend(source, destination, source.A, 1, 1, 1)),
        };
        GraphicsPipelineHandle pipeline = kit.Pipeline(new[] { PassKit.Standard }, blend);
        BufferHandle quad = kit.Vertices<float>(PassKit.Quad(-1, -1, 1, 1, 0, source));
        DrawOnce(fixture.Device, kit, pass =>
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, quad);
            pass.Draw(new DrawArguments(6));
        }, destination);

        PassKit.AssertPixel(kit.ReadTarget(), 32, 32, PassKit.Bytes(expected), tolerance: 2);
    });

    // Depth cleared to 0.5. A left-half red quad at z 0.25 passes LessOrEqual and writes 0.25; a right-half green quad
    // at 0.75 fails. Then a full-target blue quad at 0.25 with Less and no depth writes: it fails on the left (0.25 is not
    // less than 0.25) and passes on the right, which keeps depth 0.5. Colour and depth are both read back.
    [Fact]
    public void Depth_TestAndWrite_FollowPipelineState() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new PassKit(device);
        TextureHandle depth = PassKit.Created(device.CreateTexture(new TextureDescription { Format = TextureFormat.Depth32Float, Width = PassKit.Extent, Height = PassKit.Extent, Usage = TextureUsage.DepthStencilTarget | TextureUsage.CopySource, DebugName = "depth" }));
        BufferHandle depthReadback = UploadKit.CreateReadback(device, TextureBufferCopy.RowPitchAlignment * PassKit.Extent);
        GraphicsPipelineHandle writing = kit.Pipeline(new[] { PassKit.Standard }, depth: new DepthState(TextureFormat.Depth32Float, Write: true, CompareFunction.LessOrEqual));
        GraphicsPipelineHandle testing = kit.Pipeline(new[] { PassKit.Standard }, depth: new DepthState(TextureFormat.Depth32Float, Write: false, CompareFunction.Less));
        BufferHandle near = kit.Vertices<float>(PassKit.Quad(-1, -1, 0, 1, 0.25f, _red));
        BufferHandle far = kit.Vertices<float>(PassKit.Quad(0, -1, 1, 1, 0.75f, _green));
        BufferHandle full = kit.Vertices<float>(PassKit.Quad(-1, -1, 1, 1, 0.25f, _blue));

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = [new ColorAttachment(device.GetDefaultView(kit.Target), LoadOp.Clear, StoreOp.Store, new ColorValue(0, 0, 0, 1))],
            Depth = new DepthAttachment(device.GetDefaultView(depth), LoadOp.Clear, StoreOp.Store, 0.5f),
        });
        pass.SetPipeline(writing);
        pass.SetVertexBuffer(0, near);
        pass.Draw(new DrawArguments(6));
        pass.SetVertexBuffer(0, far);
        pass.Draw(new DrawArguments(6));
        pass.SetPipeline(testing);
        pass.SetVertexBuffer(0, full);
        pass.Draw(new DrawArguments(6));
        pass.End();
        kit.CopyTarget(commands);
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(depth, Aspect: TextureAspect.Depth), Region = new TextureRegion(0, 0, PassKit.Extent, PassKit.Extent), Buffer = depthReadback, BytesPerRow = TextureBufferCopy.RowPitchAlignment });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        byte[] image = kit.ReadTarget();
        byte[] depths = UploadKit.Read(device, depthReadback, TextureBufferCopy.RowPitchAlignment * PassKit.Extent);
        PassKit.AssertPixel(image, 10, 32, PassKit.Bytes(_red));
        PassKit.AssertPixel(image, 50, 32, PassKit.Bytes(_blue));
        Assert.Equal(0.25f, BitConverter.ToSingle(depths.AsSpan((TextureBufferCopy.RowPitchAlignment * 32) + (10 * 4), 4)));
        Assert.Equal(0.5f, BitConverter.ToSingle(depths.AsSpan((TextureBufferCopy.RowPitchAlignment * 32) + (50 * 4), 4)));
        device.Destroy(depthReadback);
        device.Destroy(depth);
    });

    // Two full-viewport white quads on black: the first with viewport (8, 16, 32x24) and scissor (0, 0, 24x64), the
    // second with viewport (40, 0, 16x16) and a scissor of the whole target. A pixel is white exactly when it lies in a
    // draw's viewport and scissor; rows count from the top.
    [Fact]
    public void ViewportAndScissor_LimitDraws() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new PassKit(fixture.Device);
        var white = new ColorValue(1, 1, 1, 1);
        GraphicsPipelineHandle pipeline = kit.Pipeline(new[] { PassKit.Standard });
        BufferHandle quad = kit.Vertices<float>(PassKit.Quad(-1, -1, 1, 1, 0, white));
        DrawOnce(fixture.Device, kit, pass =>
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, quad);
            pass.SetViewport(new Viewport(8, 16, 32, 24));
            pass.SetScissor(new ScissorRect(0, 0, 24, 64));
            pass.Draw(new DrawArguments(6));
            pass.SetViewport(new Viewport(40, 0, 16, 16));
            pass.SetScissor(new ScissorRect(0, 0, PassKit.Extent, PassKit.Extent));
            pass.Draw(new DrawArguments(6));
        });

        byte[] image = kit.ReadTarget();
        for (int y = 0; y < PassKit.Extent; y++)
        {
            for (int x = 0; x < PassKit.Extent; x++)
            {
                bool first = x is >= 8 and < 24 && y is >= 16 and < 40;
                bool second = x is >= 40 and < 56 && y < 16;
                PassKit.AssertPixel(image, x, y, first || second ? [255, 255, 255, 255] : [0, 0, 0, 255], tolerance: 0);
            }
        }
    });

    // A non-symmetric Matrix4x4 and Matrix3x2 pushed as their 88 bytes in memory reach the compute shader transposed:
    // the default column-major cook makes the shader's m[r][c] the C# element at row c + 1, column r + 1 (graphics-vulkan.md
    // section 9, "Push constants"). Every element is compared bit for bit.
    [Fact]
    public void PushConstants_MatrixRoundTrip() => ConformanceFixture.Run(fixture =>
    {
        var push = new MatrixPush
        {
            Transform = new Matrix4x4(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16),
            Affine = new Matrix3x2(21, 22, 23, 24, 25, 26),
        };
        uint[] words = Dispatch(fixture.Device, push, 1, 1, 1);

        for (int r = 0; r < 4; r++)
        {
            for (int c = 0; c < 4; c++)
            {
                Assert.Equal(BitConverter.SingleToUInt32Bits(push.Transform[c, r]), words[(r * 4) + c]);
            }
        }

        for (int r = 0; r < 2; r++)
        {
            for (int c = 0; c < 3; c++)
            {
                Assert.Equal(BitConverter.SingleToUInt32Bits(push.Affine[c, r]), words[16 + (r * 3) + c]);
            }
        }
    });

    // A 4 x 3 x 2 dispatch (three distinct counts, so swapped counts show): every group writes its id into a storage
    // buffer zeroed by WriteBuffer; the slots of groups outside the grid (y 3, z 2) stay zero. The buffer holds z 2's
    // slots too, so a dispatch with the counts swapped writes inside it.
    [Fact]
    public void Compute_Dispatch_WritesEveryGroup() => ConformanceFixture.Run(fixture =>
    {
        uint[] words = Dispatch(fixture.Device, default, 4, 3, 2);

        for (int z = 0; z < 3; z++)
        {
            for (int y = 0; y < 4; y++)
            {
                for (int x = 0; x < 4; x++)
                {
                    uint expected = y < 3 && z < 2 ? 0x80000000u | (uint)x | ((uint)y << 8) | ((uint)z << 16) : 0;
                    Assert.Equal(expected, words[32 + x + (y * 4) + (z * 16)]);
                }
            }
        }
    });

    private static ColorValue Blend(ColorValue s, ColorValue d, float colorSource, float colorDestination, float alphaSource, float alphaDestination) => new(
        Math.Min(1, (s.R * colorSource) + (d.R * colorDestination)),
        Math.Min(1, (s.G * colorSource) + (d.G * colorDestination)),
        Math.Min(1, (s.B * colorSource) + (d.B * colorDestination)),
        Math.Min(1, (s.A * alphaSource) + (d.A * alphaDestination)));

    // Six Float32x2 positions covering the whole target.
    private static float[] FullScreen() => [-1, -1, 1, -1, 1, 1, -1, -1, 1, 1, -1, 1];

    // (0.25, 0.5, 0.75, 1) in the format, truncated to its components, and the format's size.
    private static (byte[] Bytes, int Stride) EncodeColor(VertexFormat format)
    {
        float[] color = [0.25f, 0.5f, 0.75f, 1];
        return format switch
        {
            VertexFormat.Float32 => (MemoryMarshal.AsBytes(color.AsSpan(0, 1)).ToArray(), 4),
            VertexFormat.Float32x2 => (MemoryMarshal.AsBytes(color.AsSpan(0, 2)).ToArray(), 8),
            VertexFormat.Float32x3 => (MemoryMarshal.AsBytes(color.AsSpan(0, 3)).ToArray(), 12),
            VertexFormat.Float32x4 => (MemoryMarshal.AsBytes(color.AsSpan()).ToArray(), 16),
            VertexFormat.Float16x2 => (MemoryMarshal.AsBytes(new[] { (Half)0.25f, (Half)0.5f }.AsSpan()).ToArray(), 4),
            VertexFormat.Float16x4 => (MemoryMarshal.AsBytes(new[] { (Half)0.25f, (Half)0.5f, (Half)0.75f, (Half)1 }.AsSpan()).ToArray(), 8),
            _ => ([64, 128, 191, 255], 4),
        };
    }

    // One frame: a render pass on the kit's target cleared to `clear` (default opaque black), the draws, a copy out.
    private static void DrawOnce(GraphicsDevice device, PassKit kit, Action<RenderPassEncoder> draw, ColorValue? clear = null)
    {
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = kit.Begin(commands, LoadOp.Clear, clear ?? new ColorValue(0, 0, 0, 1));
        draw(pass);
        pass.End();
        kit.CopyTarget(commands);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
    }

    // Runs compute.slang over a groupsX x groupsY x groupsZ grid with the push constants, on a zeroed storage buffer of
    // Words words (group slots up to z 2), and returns the buffer's words.
    private static uint[] Dispatch(GraphicsDevice device, MatrixPush push, int groupsX, int groupsY, int groupsZ)
    {
        ShaderModuleHandle module = PassKit.Created(device.CreateShaderModule(ConformanceShaders.Module(ConformanceShaders.Compute)));
        BindGroupLayoutHandle groupLayout = PassKit.Created(device.CreateBindGroupLayout(new BindGroupLayoutDescription { Entries = new BindGroupLayoutEntry[] { new(0, ShaderStages.Compute, BindingType.StorageBuffer) }, DebugName = "compute group" }));
        PipelineLayoutHandle layout = PassKit.Created(device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout }, PushConstants = new PushConstantRange(ShaderStages.Compute, 88), DebugName = "compute layout" }));
        ComputePipelineHandle pipeline = PassKit.Created(device.CreateComputePipeline(new ComputePipelineDescription { Layout = layout, Compute = new ShaderStage(module, "main"), DebugName = "compute" }));
        BufferHandle storage = UploadKit.CreateBuffer(device, Words * 4, BufferUsage.Storage | BufferUsage.CopySource | BufferUsage.CopyDestination, "compute output");
        BufferHandle readback = UploadKit.CreateReadback(device, Words * 4);
        BindGroupHandle group = PassKit.Created(device.CreateBindGroup(new BindGroupDescription { Layout = groupLayout, Entries = [BindGroupEntry.FromBuffer(0, new BufferBinding(storage))], DebugName = "compute group" }));
        UploadKit.Succeeded(device.WriteBuffer(storage, 0, new byte[Words * 4]));

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        ComputePassEncoder pass = commands.BeginComputePass();
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, group);
        pass.PushConstants(push);
        pass.Dispatch(groupsX, groupsY, groupsZ);
        pass.End();
        commands.CopyBufferToBuffer(new BufferCopy { Source = storage, Destination = readback, Size = Words * 4 });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        uint[] words = MemoryMarshal.Cast<byte, uint>(UploadKit.Read(device, readback, Words * 4)).ToArray();
        device.Destroy(group);
        device.Destroy(readback);
        device.Destroy(storage);
        device.Destroy(pipeline);
        device.Destroy(layout);
        device.Destroy(groupLayout);
        device.Destroy(module);
        return words;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MatrixPush
    {
        public Matrix4x4 Transform;
        public Matrix3x2 Affine;
    }
}
