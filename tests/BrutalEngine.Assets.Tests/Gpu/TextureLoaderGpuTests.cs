using System;
using System.IO;
using System.Runtime.InteropServices;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Database;
using BrutalEngine.Assets.Tests.Loaders;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Vulkan;
using Xunit;

namespace BrutalEngine.Assets.Tests.Gpu;

/// <summary>The engine's loader for textures on a real device, with validation on and no window.</summary>
[Trait("Category", "Gpu")]
public sealed class TextureLoaderGpuTests(ITestOutputHelper output)
{
    private const int Width = 3;
    private const int Height = 2;

    [Theory]
    [InlineData(TextureFormat.Rgba8UnormSrgb)]
    [InlineData(TextureFormat.R8Unorm)]
    public void Texture_ReadsBack(TextureFormat format)
    {
        // Every texel byte differs from the others, over nearly the whole range.
        byte[] payload = TexturePayloads.Create(Width, Height, format);
        for (int i = 16; i < payload.Length; i++)
        {
            payload[i] = (byte)(((i - 16) * 10) + 5);
        }

        RecordingSink log = new();
        using (Logger logger = new(new LoggerOptions { Sinks = [log], MinimumLevel = LogLevel.Warning }))
        {
            VulkanBackend backend = VulkanBackend.Create(new VulkanBackendOptions { AppDirectory = AppContext.BaseDirectory, Logger = logger }).Value;
            using GraphicsDevice device = GraphicsDevice.Create(
                backend, new GraphicsDeviceOptions { Logger = logger, Validation = true, ApplicationName = nameof(TextureLoaderGpuTests) }).Value;
            output.WriteLine($"Adapter: {device.Adapter.Name}");
            byte[] pack = PackWriter.Write([new PackEntry(DeviceRig.Id(1).ToString(), "TXTR", payload) { Path = DeviceRig.HeroName }]);
            using (AssetPack opened = AssetPack.Open(new MemoryStream(pack), nameof(TextureLoaderGpuTests)).Value)
            using (AssetDatabase database = InlineDatabase.Create(new AssetDatabaseOptions { Logger = logger, Graphics = device }))
            {
                database.RegisterLoader(new TextureLoader(device));
                database.MountPack(opened).ThrowIfFailed();
                TextureAsset asset = database.Get(database.LoadNow<TextureAsset>(DeviceRig.Id(1)).Value);
                Assert.Equal(payload[16..], ReadBack(device, asset));
            }

            GraphicsStatistics statistics = device.Statistics;
            Assert.Equal((0L, 0L), (statistics.ValidationErrors, statistics.ValidationWarnings));
            device.ThrowIfLeaks();
        }

        Assert.Empty(log.Entries);
    }

    // The loader's texture can only be sampled, so this draws it into a target of the same size and format, one pixel for each
    // texel, and copies that out. The shaders are the graphics conformance suite's.
    private static byte[] ReadBack(GraphicsDevice device, TextureAsset asset)
    {
        const int Pitch = TextureBufferCopy.RowPitchAlignment;
        TextureHandle target = device.CreateTexture(new TextureDescription { Format = asset.Format, Width = Width, Height = Height, Usage = TextureUsage.ColorTarget | TextureUsage.CopySource }).Value;
        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * Height, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback }).Value;

        // One triangle over the whole target. Each vertex is a position and a colour, whose x and y are the texture coordinates.
        BufferHandle vertices = NewBuffer(device, BufferUsage.Vertex, [-1, -1, 0, 0, 1, 0, 0, 3, -1, 0, 2, 1, 0, 0, -1, 3, 0, 0, -1, 0, 0]);
        BufferHandle tint = NewBuffer(device, BufferUsage.Uniform, [1, 1, 1, 1, 0, 0, 0, 0]);
        SamplerHandle sampler = device.CreateSampler(new SamplerDescription()).Value;
        BindGroupLayoutHandle groupLayout = device.CreateBindGroupLayout(new BindGroupLayoutDescription
        {
            Entries = new BindGroupLayoutEntry[]
            {
                new(0, ShaderStages.Fragment, BindingType.SampledTexture),
                new(1, ShaderStages.Fragment, BindingType.Sampler),
                new(2, ShaderStages.Fragment, BindingType.UniformBuffer),
            },
        }).Value;
        BindGroupHandle group = device.CreateBindGroup(new BindGroupDescription
        {
            Layout = groupLayout,
            Entries = [BindGroupEntry.FromTexture(0, asset.View), BindGroupEntry.FromSampler(1, sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(tint))],
        }).Value;
        PipelineLayoutHandle layout = device.CreatePipelineLayout(new PipelineLayoutDescription { BindGroupLayouts = new[] { groupLayout } }).Value;
        ShaderModuleHandle vertex = NewModule(device, "pass.vertMain.spv");
        ShaderModuleHandle fragment = NewModule(device, "sample.fragSample.spv");
        GraphicsPipelineHandle pipeline = device.CreateGraphicsPipeline(new GraphicsPipelineDescription
        {
            Layout = layout,
            Vertex = new ShaderStage(vertex, "main"),
            Fragment = new ShaderStage(fragment, "main"),
            VertexBuffers = new[] { new VertexBufferLayout(28, VertexStepMode.Vertex, new VertexAttribute[] { new(0, VertexFormat.Float32x3, 0), new(1, VertexFormat.Float32x4, 12) }) },
            Topology = PrimitiveTopology.TriangleList,
            ColorTargets = new ColorTargetState[] { new(asset.Format, null) },
        }).Value;

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(target), LoadOp.Clear, StoreOp.Store, default)] });
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, vertices);
        pass.SetBindGroup(0, group);
        pass.Draw(new DrawArguments(3));
        pass.End();
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(target), Region = new TextureRegion(0, 0, Width, Height), Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);
        byte[] rows = new byte[Pitch * Height];
        Assert.True(device.TryReadBuffer(readback, 0, rows));

        device.Destroy(pipeline);
        device.Destroy(fragment);
        device.Destroy(vertex);
        device.Destroy(layout);
        device.Destroy(group);
        device.Destroy(groupLayout);
        device.Destroy(sampler);
        device.Destroy(tint);
        device.Destroy(vertices);
        device.Destroy(readback);
        device.Destroy(target);
        int rowBytes = Width * (asset.Format == TextureFormat.R8Unorm ? 1 : 4);
        return [.. rows[..rowBytes], .. rows[Pitch..(Pitch + rowBytes)]];
    }

    private static BufferHandle NewBuffer(GraphicsDevice device, BufferUsage usage, ReadOnlySpan<float> values)
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(values);
        BufferHandle buffer = device.CreateBuffer(new BufferDescription { Size = bytes.Length, Usage = usage | BufferUsage.CopyDestination }).Value;
        device.WriteBuffer(buffer, 0, bytes).ThrowIfFailed();
        return buffer;
    }

    private static ShaderModuleHandle NewModule(GraphicsDevice device, string name)
    {
        using Stream? stream = typeof(TextureLoaderGpuTests).Assembly.GetManifestResourceStream(name);
        Assert.NotNull(stream);
        byte[] code = new byte[stream.Length];
        stream.ReadExactly(code);
        return device.CreateShaderModule(new ShaderModuleDescription { Code = new ShaderCode[] { new(ShaderCodeFormat.SpirV, code) } }).Value;
    }
}
