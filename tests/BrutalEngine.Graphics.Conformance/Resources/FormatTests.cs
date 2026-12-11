using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Resources;

/// <summary>
/// The format half of the Resources and formats category (docs/design/graphics.md section 15, and section 5 for the
/// rules): every <see cref="TextureFormat"/> round trips through the device byte for byte, and every usage a format's
/// <see cref="FormatSupport"/> lacks is refused with <see cref="ErrorKind.Unsupported"/>. Nothing is skipped on
/// capabilities: an unsupported format asserts the refusal instead.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class FormatTests(ITestOutputHelper output)
{
    // Wide enough that a 16-byte texel row fits the 256-byte copy pitch once.
    private const int Pitch = TextureBufferCopy.RowPitchAlignment;

    private static readonly TextureUsage[] _usages =
    [
        TextureUsage.Sampled, TextureUsage.Storage, TextureUsage.ColorTarget, TextureUsage.DepthStencilTarget,
        TextureUsage.CopySource, TextureUsage.CopyDestination, TextureUsage.CopySource | TextureUsage.CopyDestination,
    ];

    public static TheoryData<TextureFormat> Formats
    {
        get
        {
            var formats = new TheoryData<TextureFormat>();
            foreach (TextureFormat format in Enum.GetValues<TextureFormat>())
            {
                if (format != TextureFormat.Undefined)
                {
                    formats.Add(format);
                }
            }

            return formats;
        }
    }

    public static TheoryData<TextureFormat> ColorFormats
    {
        get
        {
            var formats = new TheoryData<TextureFormat>();
            foreach (TextureFormat format in Enum.GetValues<TextureFormat>())
            {
                if (format is not (TextureFormat.Undefined or TextureFormat.Depth16Unorm or TextureFormat.Depth32Float))
                {
                    formats.Add(format);
                }
            }

            return formats;
        }
    }

    // A color format (usage CopySource, CopyDestination and Sampled) is written with WriteTexture into mip 1, layer 2 at
    // (1, 1), then copied out of the same place (distinct mip and layer, so a swap of the two addresses mip 2, which
    // doesn't exist); a depth format, which is never written from a buffer, is cleared by a
    // render pass to 0.25 and copied out.
    [Theory]
    [MemberData(nameof(Formats))]
    public void RoundTrip_EveryFormat(TextureFormat format) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        bool depth = format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float;
        TextureUsage usage = TextureUsage.CopySource | (depth ? TextureUsage.DepthStencilTarget : TextureUsage.CopyDestination | TextureUsage.Sampled);
        FormatSupport needed = FormatSupport.CopySource | (depth ? FormatSupport.DepthStencilTarget : FormatSupport.CopyDestination | FormatSupport.Sampled);
        FormatSupport support = device.GetFormatSupport(format);
        output.WriteLine($"{format}: {support}");
        Result<TextureHandle> created = device.CreateTexture(new TextureDescription
        {
            Format = format,
            Width = 8,
            Height = 6,
            MipLevels = depth ? 1 : 2,
            ArrayLayers = depth ? 1 : 3,
            Usage = usage,
            DebugName = "round trip",
        });
        if ((support & needed) != needed)
        {
            AssertUnsupported(created, format, needed & ~support);
            return;
        }

        TextureHandle texture = created.Value;
        int texel = TexelSize(format);
        TextureRegion region = depth ? new TextureRegion(0, 0, 8, 6) : new TextureRegion(1, 1, 3, 2);
        TextureLocation location = depth ? new TextureLocation(texture, Aspect: TextureAspect.Depth) : new TextureLocation(texture, 1, 2);
        byte[] written = new byte[region.Width * region.Height * texel];
        for (int i = 0; i < written.Length; i++)
        {
            written[i] = (byte)((i * 37) + 11 + (int)format);
        }

        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * region.Height, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "readback" }).Value;
        if (!depth)
        {
            Assert.True(device.WriteTexture(new TextureWrite { Target = location, Region = region }, written).IsSuccess);
        }

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        if (depth)
        {
            commands.BeginRenderPass(new RenderPassDescription
            {
                ColorAttachments = [],
                Depth = new DepthAttachment(device.GetDefaultView(texture), LoadOp.Clear, StoreOp.Store, 0.25f),
            }).End();
        }

        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = location, Region = region, Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);

        byte[] read = new byte[Pitch * region.Height];
        Assert.True(device.TryReadBuffer(readback, 0, read));
        for (int row = 0; row < region.Height; row++)
        {
            ReadOnlySpan<byte> line = read.AsSpan(row * Pitch, region.Width * texel);
            if (!depth)
            {
                Assert.Equal(written.AsSpan(row * line.Length, line.Length), line);
            }
            else
            {
                AssertCleared(format, line);
            }
        }

        device.Destroy(readback);
        device.Destroy(texture);
    });

    // A copy-only round trip (docs/design/graphics.md section 5: a copy-only texture has no default view): written with
    // WriteTexture into mip 1, layer 2 of a CopySource | CopyDestination texture, copied into mip 1, layer 1 of a second
    // one, then out of it into a readback buffer. Neither texture gets a view, so the device must log no validation
    // message for either.
    [Theory]
    [MemberData(nameof(ColorFormats))]
    public void RoundTrip_CopyOnly_EveryColorFormat(TextureFormat format) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        const FormatSupport Needed = FormatSupport.CopySource | FormatSupport.CopyDestination;
        FormatSupport support = device.GetFormatSupport(format);
        output.WriteLine($"{format}: {support}");
        var description = new TextureDescription
        {
            Format = format,
            Width = 8,
            Height = 6,
            MipLevels = 2,
            ArrayLayers = 3,
            Usage = TextureUsage.CopySource | TextureUsage.CopyDestination,
            DebugName = "copy only",
        };
        Result<TextureHandle> created = device.CreateTexture(description);
        if ((support & Needed) != Needed)
        {
            AssertUnsupported(created, format, Needed & ~support);
            return;
        }

        TextureHandle source = created.Value;
        TextureHandle destination = device.CreateTexture(description with { DebugName = "copy only destination" }).Value;
        int texel = TexelSize(format);
        var region = new TextureRegion(1, 1, 3, 2);
        byte[] written = new byte[region.Width * region.Height * texel];
        for (int i = 0; i < written.Length; i++)
        {
            written[i] = (byte)((i * 53) + 7 + (int)format);
        }

        BufferHandle readback = device.CreateBuffer(new BufferDescription { Size = Pitch * region.Height, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "readback" }).Value;
        Assert.True(device.WriteTexture(new TextureWrite { Target = new TextureLocation(source, 1, 2), Region = region }, written).IsSuccess);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        commands.CopyTextureToTexture(new TextureCopy
        {
            Source = new TextureLocation(source, 1, 2),
            SourceRegion = region,
            Destination = new TextureLocation(destination, 1, 1),
            DestinationX = 0,
            DestinationY = 1,
        });
        var copied = new TextureRegion(0, 1, region.Width, region.Height);
        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(destination, 1, 1), Region = copied, Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.True(device.WaitIdle().IsSuccess);

        byte[] read = new byte[Pitch * region.Height];
        Assert.True(device.TryReadBuffer(readback, 0, read));
        for (int row = 0; row < region.Height; row++)
        {
            int length = region.Width * texel;
            Assert.Equal(written.AsSpan(row * length, length), read.AsSpan(row * Pitch, length));
        }

        device.Destroy(readback);
        device.Destroy(destination);
        device.Destroy(source);
    });

    // Each usage alone (the copy-only ones, which get no default view, too), then multisampling with the format's target usage: created when GetFormatSupport has everything
    // the usage needs (docs/design/graphics.md section 5), refused as Unsupported naming what is missing when it hasn't.
    [Theory]
    [MemberData(nameof(Formats))]
    public void Create_EveryUsage_FollowsFormatSupport(TextureFormat format) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        FormatSupport support = device.GetFormatSupport(format);
        bool depth = format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float;
        var cases = new List<(TextureUsage Usage, int Samples, FormatSupport Needed)>();
        foreach (TextureUsage usage in _usages)
        {
            cases.Add((usage, 1, Needs(usage)));
        }

        TextureUsage target = depth ? TextureUsage.DepthStencilTarget : TextureUsage.ColorTarget;
        cases.Add((target, 2, Needs(target) | FormatSupport.Multisample));
        foreach ((TextureUsage usage, int samples, FormatSupport needed) in cases)
        {
            Result<TextureHandle> created = device.CreateTexture(new TextureDescription { Format = format, Width = 4, Height = 4, SampleCount = samples, Usage = usage, DebugName = "usage" });
            bool colorCountMissing = samples > 1 && !depth && (device.Capabilities.Limits.ColorSampleCounts & SampleCounts.X2) == 0;
            output.WriteLine($"{format} {usage} x{samples}: {(created.IsSuccess ? "created" : created.Error.Message)}");
            if ((support & needed) != needed)
            {
                AssertUnsupported(created, format, needed & ~support);
            }
            else if (colorCountMissing)
            {
                // The count isn't in ColorSampleCounts, so the front end refuses it.
                Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
                Assert.Contains($"2 samples aren't supported for color format {format} on this device", created.Error.Message, StringComparison.Ordinal);
            }
            else if (samples > 1 && depth && created.IsFailure)
            {
                // Depth sample counts aren't reported, so the front end checks only the flag and the backend refuses a
                // count it lacks (lavapipe has no 2-sample depth). The refusal must be the backend's: every front-end
                // refusal starts with the "CreateTexture '<debug name>'" prefix. A backend that wrongly refuses 2-sample
                // depth still passes here; the Vulkan backend's own texture-factory tests pin its depth sample counts.
                Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
                Assert.DoesNotContain("CreateTexture 'usage'", created.Error.Message, StringComparison.Ordinal);
            }
            else
            {
                device.Destroy(created.Value);
            }
        }
    });

    // Texel sizes from docs/design/graphics.md section 5's formats and the Vulkan formats they map to.
    private static int TexelSize(TextureFormat format) => format switch
    {
        TextureFormat.R8Unorm => 1,
        TextureFormat.Rg8Unorm or TextureFormat.R16Float or TextureFormat.Depth16Unorm => 2,
        TextureFormat.Rgba16Float or TextureFormat.Rg32Float => 8,
        TextureFormat.Rgba32Float => 16,
        _ => 4,
    };

    private static FormatSupport Needs(TextureUsage usage) => usage switch
    {
        TextureUsage.Sampled => FormatSupport.Sampled,
        TextureUsage.Storage => FormatSupport.Storage,
        TextureUsage.ColorTarget => FormatSupport.ColorTarget,
        TextureUsage.DepthStencilTarget => FormatSupport.DepthStencilTarget,
        TextureUsage.CopySource => FormatSupport.CopySource,
        TextureUsage.CopyDestination => FormatSupport.CopyDestination,
        _ => FormatSupport.CopySource | FormatSupport.CopyDestination,
    };

    private static void AssertUnsupported(Result<TextureHandle> created, TextureFormat format, FormatSupport missing)
    {
        Assert.True(created.IsFailure, $"{format} was created without {missing} support.");
        Assert.Equal(ErrorKind.Unsupported, created.Error.Kind);
        Assert.Contains($"format {format} lacks {missing} support on this device", created.Error.Message, StringComparison.Ordinal);
    }

    // 0.25 as Depth32Float is exact; as Depth16Unorm it is 0.25 * 65535 = 16383.75, which the Vulkan specification lets
    // the device round to either neighbour ("Conversion from Floating-Point to Normalized Fixed-Point").
    private static void AssertCleared(TextureFormat format, ReadOnlySpan<byte> line)
    {
        if (format == TextureFormat.Depth32Float)
        {
            for (int i = 0; i < line.Length; i += 4)
            {
                Assert.Equal(0x3E800000u, BitConverter.ToUInt32(line.Slice(i, 4)));
            }

            return;
        }

        for (int i = 0; i < line.Length; i += 2)
        {
            Assert.InRange(BitConverter.ToUInt16(line.Slice(i, 2)), (ushort)16383, (ushort)16384);
        }
    }
}
