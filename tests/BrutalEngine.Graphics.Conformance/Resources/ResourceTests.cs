using System;
using System.Collections.Generic;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Conformance.Lifetimes;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Resources;

/// <summary>
/// The resource half of the Resources and formats category (docs/design/graphics.md section 15, and section 5 for the
/// rules): every buffer usage and memory combination, and the description checks, which throw before the backend sees
/// the description.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class ResourceTests
{
    // A 4x4 texture with 2 mip levels and 2 layers, which every row gets; the view rows describe views of it.
    private static readonly TextureDescription _target = new() { Format = TextureFormat.Rgba8Unorm, Width = 4, Height = 4, MipLevels = 2, ArrayLayers = 2, Usage = TextureUsage.Sampled, DebugName = "target" };

    private static readonly Dictionary<string, (Func<GraphicsDevice, TextureHandle, object> Create, Type Exception, string Message)> _rows = new()
    {
        ["buffer size 0"] = (Buffer(static b => b with { Size = 0 }), typeof(ArgumentOutOfRangeException), "BufferDescription.Size must be greater than 0, but is 0 (debug name 'invalid')."),
        ["buffer size negative"] = (Buffer(static b => b with { Size = -1 }), typeof(ArgumentOutOfRangeException), "BufferDescription.Size must be greater than 0, but is -1"),
        ["buffer usage none"] = (Buffer(static b => b with { Usage = BufferUsage.None }), typeof(ArgumentException), "BufferDescription.Usage must have at least one flag"),
        ["buffer usage unknown flag"] = (Buffer(static b => b with { Usage = BufferUsage.Vertex | (BufferUsage)128 }), typeof(ArgumentOutOfRangeException), "BufferDescription.Usage has flags that aren't BufferUsage members, but is 129"),
        ["buffer memory unknown"] = (Buffer(static b => b with { Memory = (MemoryIntent)3 }), typeof(ArgumentOutOfRangeException), "BufferDescription.Memory isn't a MemoryIntent member, but is 3"),
        ["buffer memory negative"] = (Buffer(static b => b with { Memory = (MemoryIntent)(-1) }), typeof(ArgumentOutOfRangeException), "BufferDescription.Memory isn't a MemoryIntent member, but is -1"),
        ["texture format undefined"] = (Texture(static t => t with { Format = TextureFormat.Undefined }), typeof(ArgumentException), "TextureDescription.Format must not be Undefined"),
        ["texture format unknown"] = (Texture(static t => t with { Format = (TextureFormat)17 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Format isn't a TextureFormat member, but is 17"),
        ["texture width 0"] = (Texture(static t => t with { Width = 0 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Width must be at least 1, but is 0"),
        ["texture height 0"] = (Texture(static t => t with { Height = 0 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Height must be at least 1, but is 0"),
        ["texture layers 0"] = (Texture(static t => t with { ArrayLayers = 0 }), typeof(ArgumentOutOfRangeException), "TextureDescription.ArrayLayers must be at least 1, but is 0"),
        ["texture mips 0"] = (Texture(static t => t with { MipLevels = 0 }), typeof(ArgumentOutOfRangeException), "TextureDescription.MipLevels must be at least 1, but is 0"),
        ["texture mips past the chain"] = (Texture(static t => t with { Width = 5, MipLevels = 4 }), typeof(ArgumentOutOfRangeException), "TextureDescription.MipLevels must be at most floor(log2(max(Width, Height))) + 1 (3), but is 4"),
        ["texture samples 3"] = (Texture(static t => t with { SampleCount = 3 }), typeof(ArgumentOutOfRangeException), "TextureDescription.SampleCount must be 1, 2, 4, 8 or 16, but is 3"),
        ["texture samples 32"] = (Texture(static t => t with { SampleCount = 32 }), typeof(ArgumentOutOfRangeException), "TextureDescription.SampleCount must be 1, 2, 4, 8 or 16, but is 32"),
        ["texture samples with mips"] = (Texture(static t => t with { SampleCount = 2, MipLevels = 2 }), typeof(ArgumentException), "TextureDescription.SampleCount must be 1 when MipLevels is above 1"),
        ["texture samples with layers"] = (Texture(static t => t with { SampleCount = 2, ArrayLayers = 2 }), typeof(ArgumentException), "TextureDescription.SampleCount must be 1 when ArrayLayers is above 1"),
        ["texture usage none"] = (Texture(static t => t with { Usage = TextureUsage.None }), typeof(ArgumentException), "TextureDescription.Usage must have at least one flag"),
        ["texture usage unknown flag"] = (Texture(static t => t with { Usage = TextureUsage.Sampled | (TextureUsage)64 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Usage has flags that aren't TextureUsage members, but is 65"),
        ["texture width past the limit"] = (OverLimit(static (t, l) => t with { Width = l.MaxTextureDimension2D + 1 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Width must be at most the device's MaxTextureDimension2D"),
        ["texture height past the limit"] = (OverLimit(static (t, l) => t with { Height = l.MaxTextureDimension2D + 1 }), typeof(ArgumentOutOfRangeException), "TextureDescription.Height must be at most the device's MaxTextureDimension2D"),
        ["texture layers past the limit"] = (OverLimit(static (t, l) => t with { ArrayLayers = l.MaxTextureArrayLayers + 1 }), typeof(ArgumentOutOfRangeException), "TextureDescription.ArrayLayers must be at most the device's MaxTextureArrayLayers"),
        ["view dimension unknown"] = (View(static v => v with { Dimension = (TextureViewDimension)2 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.Dimension isn't a TextureViewDimension member, but is 2"),
        ["view base mip past the texture"] = (View(static v => v with { BaseMipLevel = 2 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.BaseMipLevel must be from 0 to the texture's mip levels minus 1 (1), but is 2"),
        ["view mip count past the texture"] = (View(static v => v with { BaseMipLevel = 1, MipLevelCount = 2 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.MipLevelCount must be from 1 to the texture's mip levels after BaseMipLevel (1), but is 2"),
        ["view mip count 0"] = (View(static v => v with { MipLevelCount = 0 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.MipLevelCount must be from 1 to the texture's mip levels after BaseMipLevel (2), but is 0"),
        ["view base layer negative"] = (View(static v => v with { BaseArrayLayer = -1 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.BaseArrayLayer must be from 0 to the texture's layers minus 1 (1), but is -1"),
        ["view layer count past the texture"] = (View(static v => v with { Dimension = TextureViewDimension.Texture2DArray, ArrayLayerCount = 3 }), typeof(ArgumentOutOfRangeException), "TextureViewDescription.ArrayLayerCount must be from 1 to the texture's layers after BaseArrayLayer (2), but is 3"),
        ["view 2D with layers"] = (View(static v => v with { ArrayLayerCount = 2 }), typeof(ArgumentException), "TextureViewDescription.ArrayLayerCount must be 1 for a Texture2D view"),
        ["sampler anisotropy 0"] = (Sampler(static s => s with { MaxAnisotropy = 0 }), typeof(ArgumentOutOfRangeException), "SamplerDescription.MaxAnisotropy must be greater than 0, but is 0"),
        ["sampler anisotropy NaN"] = (Sampler(static s => s with { MaxAnisotropy = float.NaN }), typeof(ArgumentOutOfRangeException), "SamplerDescription.MaxAnisotropy must be greater than 0, but is NaN"),
        ["sampler min filter unknown"] = (Sampler(static s => s with { MinFilter = (Filter)2 }), typeof(ArgumentOutOfRangeException), "SamplerDescription.MinFilter isn't a Filter member, but is 2"),
        ["sampler address mode unknown"] = (Sampler(static s => s with { AddressV = (AddressMode)4 }), typeof(ArgumentOutOfRangeException), "SamplerDescription.AddressV isn't an AddressMode member, but is 4"),
        ["sampler border color unknown"] = (Sampler(static s => s with { BorderColor = (BorderColor)3 }), typeof(ArgumentOutOfRangeException), "SamplerDescription.BorderColor isn't a BorderColor member, but is 3"),
        ["sampler compare unknown"] = (Sampler(static s => s with { Compare = (CompareFunction)8 }), typeof(ArgumentOutOfRangeException), "SamplerDescription.Compare isn't a CompareFunction member, but is 8"),
    };

    public static TheoryData<string> RowNames => new(_rows.Keys);

    public static TheoryData<MemoryIntent> Memories => new(MemoryIntent.GpuOnly, MemoryIntent.Upload, MemoryIntent.Readback);

    // Every combination of the seven usage flags with the memory; a Readback buffer takes CopyDestination alone and
    // refuses every other combination before the backend sees it. The memory the backend is asked for follows the intent.
    [Theory]
    [MemberData(nameof(Memories))]
    public void Buffers_EveryUsageAndMemory(MemoryIntent memory) => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            BackendMemory expected = memory switch
            {
                MemoryIntent.GpuOnly => BackendMemory.DeviceLocal,
                MemoryIntent.Upload => BackendMemory.DeviceLocalHostVisiblePreferred,
                _ => BackendMemory.HostReadback,
            };
            int created = 0;
            for (int flags = 1; flags <= 127; flags++)
            {
                var usage = (BufferUsage)flags;
                var description = new BufferDescription { Size = 4096, Usage = usage, Memory = memory, DebugName = $"{memory} {usage}" };
                int calls = backend.CreateCalls;
                if (memory == MemoryIntent.Readback && usage != BufferUsage.CopyDestination)
                {
                    ArgumentException refused = Assert.Throws<ArgumentException>(() => device.CreateBuffer(description));
                    Assert.Contains("BufferDescription.Usage must be exactly CopyDestination for a Readback buffer", refused.Message, StringComparison.Ordinal);
                    Assert.Equal(calls, backend.CreateCalls);
                    continue;
                }

                BufferHandle buffer = device.CreateBuffer(description).Value;
                Assert.Equal(expected, backend.LastBufferMemory);
                Assert.True(backend.IsLive(BackendObjectKind.Buffer, backend.Objects.GetId(buffer)), $"{description} has no backend buffer.");
                device.Destroy(buffer);
                created++;
            }

            Assert.Equal(memory == MemoryIntent.Readback ? 1 : 127, created);
            Assert.Equal(0, backend.LiveCount);
        }
    });

    [Theory]
    [MemberData(nameof(RowNames))]
    public void Validation_Throws(string row) => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            (Func<GraphicsDevice, TextureHandle, object> create, Type exception, string message) = _rows[row];
            TextureHandle texture = device.CreateTexture(_target).Value;
            int calls = backend.CreateCalls;
            int live = device.Statistics.LiveObjects;

            Exception thrown = Assert.Throws(exception, () => create(device, texture));

            Assert.Contains(message, thrown.Message, StringComparison.Ordinal);
            Assert.Equal("description", ((ArgumentException)thrown).ParamName);
            Assert.Equal(calls, backend.CreateCalls);
            Assert.Equal(live, device.Statistics.LiveObjects);
            device.Destroy(texture);
        }
    });

    // Above 1 needs the SamplerAnisotropy feature; with it, the device's limit bounds the value.
    [Fact]
    public void Validation_AnisotropyAboveTheLimit_Throws() => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            GraphicsCapabilities capabilities = device.Capabilities;
            bool enabled = (capabilities.Features & GraphicsFeatures.SamplerAnisotropy) != 0;
            var description = new SamplerDescription { MaxAnisotropy = enabled ? capabilities.Limits.MaxSamplerAnisotropy * 2 : 2, DebugName = "invalid" };

            Exception thrown = Assert.ThrowsAny<Exception>(() => device.CreateSampler(description));

            Assert.Equal(enabled ? typeof(ArgumentOutOfRangeException) : typeof(InvalidOperationException), thrown.GetType());
            string expected = enabled ? "SamplerDescription.MaxAnisotropy must be at most the device's MaxSamplerAnisotropy" : "but the device doesn't have the SamplerAnisotropy feature enabled";
            Assert.Contains(expected, thrown.Message, StringComparison.Ordinal);
            Assert.Equal(0, backend.CreateCalls);
        }
    });

    // A copy-only texture is one backend object with no view (docs/design/graphics.md section 5): GetDefaultView and
    // CreateTextureView refuse it before the backend sees anything, and destroying it leaves nothing live.
    [Theory]
    [InlineData(TextureUsage.CopySource)]
    [InlineData(TextureUsage.CopyDestination)]
    [InlineData(TextureUsage.CopySource | TextureUsage.CopyDestination)]
    public void CopyOnlyTexture_HasNoViews(TextureUsage usage) => ConformanceFixture.Run(fixture =>
    {
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        using (device)
        {
            TextureHandle texture = device.CreateTexture(_target with { Usage = usage, DebugName = "copy only" }).Value;
            Assert.Equal(1, backend.CreateCalls);
            Assert.Equal(1, backend.LiveCount);
            Assert.True(backend.IsLive(BackendObjectKind.Texture, backend.Objects.GetId(texture)));

            InvalidOperationException defaultView = Assert.Throws<InvalidOperationException>(() => device.GetDefaultView(texture));
            InvalidOperationException view = Assert.Throws<InvalidOperationException>(() => device.CreateTextureView(new TextureViewDescription { Texture = texture }));

            Assert.Contains("so it has no views: a texture has views only with Sampled, Storage, ColorTarget or DepthStencilTarget usage.", defaultView.Message, StringComparison.Ordinal);
            Assert.Contains("so it has no views", view.Message, StringComparison.Ordinal);
            Assert.Equal(1, backend.CreateCalls);
            device.Destroy(texture);
            Assert.Equal(0, backend.LiveCount);
        }
    });

    private static Func<GraphicsDevice, TextureHandle, object> Buffer(Func<BufferDescription, BufferDescription> change) =>
        (device, _) => device.CreateBuffer(change(new BufferDescription { Size = 256, Usage = BufferUsage.CopyDestination, DebugName = "invalid" }));

    private static Func<GraphicsDevice, TextureHandle, object> Texture(Func<TextureDescription, TextureDescription> change) =>
        (device, _) => device.CreateTexture(change(_target with { DebugName = "invalid", MipLevels = 1, ArrayLayers = 1 }));

    private static Func<GraphicsDevice, TextureHandle, object> OverLimit(Func<TextureDescription, GraphicsLimits, TextureDescription> change) =>
        (device, _) => device.CreateTexture(change(_target with { DebugName = "invalid", MipLevels = 1, ArrayLayers = 1 }, device.Capabilities.Limits));

    private static Func<GraphicsDevice, TextureHandle, object> View(Func<TextureViewDescription, TextureViewDescription> change) =>
        (device, texture) => device.CreateTextureView(change(new TextureViewDescription { Texture = texture, DebugName = "invalid" }));

    private static Func<GraphicsDevice, TextureHandle, object> Sampler(Func<SamplerDescription, SamplerDescription> change) =>
        (device, _) => device.CreateSampler(change(new SamplerDescription { DebugName = "invalid" }));
}
