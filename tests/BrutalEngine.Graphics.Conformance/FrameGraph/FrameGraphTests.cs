using System;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics.Conformance.Lifetimes;
using BrutalEngine.Graphics.Conformance.Passes;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.FrameGraph;

/// <summary>
/// The Frame graph category (docs/design/graphics.md section 15, section 10 for the rules): write-then-sample,
/// copy-then-sample, storage write then read and transient targets reused across frames, every barrier derived by the
/// planner and checked by synchronization validation (the fixture fails a row on any validation message). Swapchain
/// images presented is <c>FrameGraphPresentTests</c>, beside the swapchain rows that open a window.
/// </summary>
/// <remarks>
/// Each row writes a resource, reads it, then writes it again and reads it again in the same frame, and reads both
/// results from separate readback slots: the second write must wait for the first read (write after read) as well as
/// the read for the write before it (read after write), and the readback shows each read saw its own write.
/// </remarks>
[Trait("Category", "Gpu")]
public sealed partial class FrameGraphTests
{
    // Exact in 8-bit unorm: 0, 51, 102, 153, 204, 255.
    private static readonly ColorValue _red = new(1, 0.2f, 0, 1);
    private static readonly ColorValue _blue = new(0, 0.4f, 1, 1);
    private static readonly ColorValue _green = new(0.2f, 1, 0.6f, 1);

    // A texture rendered (color-target write) then sampled in a later pass, twice in one frame, then again in a second
    // frame: color target -> sampled -> color target -> sampled, across the frame boundary too.
    [Fact]
    public void WriteThenSample_EachSampleSeesItsWrite() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new FrameKit(fixture.Device);
        TextureHandle texture = kit.Texture(TextureUsage.ColorTarget | TextureUsage.Sampled, "rendered");
        BindGroupHandle group = kit.SampleGroup(texture, new BufferBinding(kit.IdentityTint));
        BufferHandle readback = kit.Readback(3);

        Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out CommandList commands));
        kit.Clear(commands, texture, _red);
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback, 0);
        kit.Clear(commands, texture, _blue);
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback, 1);
        Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));
        Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out commands));
        kit.Clear(commands, texture, _green);
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback, 2);
        Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));

        byte[][] images = kit.ReadImages(readback, 3);
        AssertUniform(images[0], PassKit.Bytes(_red));
        AssertUniform(images[1], PassKit.Bytes(_blue));
        AssertUniform(images[2], PassKit.Bytes(_green));
    });

    // A texture filled by a recorded buffer-to-texture copy (transfer write) then sampled, twice in one frame from two
    // source buffers with different quadrant colours: each sample shows its own copy, the right way up.
    [Fact]
    public void CopyThenSample_EachSampleSeesItsCopy() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new FrameKit(fixture.Device);
        TextureHandle texture = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "copied");
        BindGroupHandle group = kit.SampleGroup(texture, new BufferBinding(kit.IdentityTint));
        int[][] colors = [[255, 0, 0, 255], [0, 255, 0, 255], [0, 0, 255, 255], [255, 255, 255, 255], [51, 102, 153, 255], [204, 153, 102, 255], [0, 0, 0, 255], [102, 0, 204, 255]];
        BufferHandle first = Source(kit, FrameKit.Quadrants(colors[0], colors[1], colors[2], colors[3]));
        BufferHandle second = Source(kit, FrameKit.Quadrants(colors[4], colors[5], colors[6], colors[7]));
        BufferHandle readback = kit.Readback(2);

        Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out CommandList commands));
        CopyIn(commands, first, texture);
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback, 0);
        CopyIn(commands, second, texture);
        kit.Sample(commands, group);
        kit.CopyTarget(commands, readback, 1);
        Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));

        byte[][] images = kit.ReadImages(readback, 2);
        FrameKit.AssertQuadrants(images[0], colors[0], colors[1], colors[2], colors[3]);
        FrameKit.AssertQuadrants(images[1], colors[4], colors[5], colors[6], colors[7]);
    });

    // A storage buffer written by a dispatch (storage read-write) then read by a copy (transfer read), twice in one
    // frame with grids of different sizes: the first copy shows only the first grid's groups, the second all of the
    // second's. The buffer is zeroed by a write at the frame's start (transfer write before the first dispatch).
    [Fact]
    public void StorageWriteThenRead_EachReadSeesItsDispatch() => ConformanceFixture.Run(fixture =>
    {
        using var kit = new FrameKit(fixture.Device);
        const int Bytes = FrameKit.ComputeWords * 4;
        BufferHandle storage = kit.Buffer(Bytes, BufferUsage.Storage | BufferUsage.CopySource | BufferUsage.CopyDestination, "storage");
        BindGroupHandle group = kit.StorageGroup(new BufferBinding(storage));
        BufferHandle readback = kit.Readback();
        UploadKit.Succeeded(fixture.Device.WriteBuffer(storage, 0, new byte[Bytes]));

        Assert.Equal(FrameStatus.Ready, fixture.Device.BeginFrame(out CommandList commands));
        kit.Dispatch(commands, group, 4, 1, 1);
        commands.CopyBufferToBuffer(new BufferCopy { Source = storage, Destination = readback, Size = Bytes });
        kit.Dispatch(commands, group, 4, 3, 2);
        commands.CopyBufferToBuffer(new BufferCopy { Source = storage, Destination = readback, DestinationOffset = Bytes, Size = Bytes });
        Assert.Equal(FrameStatus.Ready, fixture.Device.SubmitFrame(commands));

        uint[] words = MemoryMarshal.Cast<byte, uint>(UploadKit.Read(fixture.Device, readback, 2 * Bytes)).ToArray();
        Assert.Equal(FrameKit.ExpectedGroups(4, 1, 1), words[..FrameKit.ComputeWords]);
        Assert.Equal(FrameKit.ExpectedGroups(4, 3, 2), words[FrameKit.ComputeWords..]);
    });

    // A transient render target, asked for with one description in each of six frames (2 in flight): cleared to the
    // frame's colour, sampled through a frame group into the target, copied out. Once the pool is warm (after the frames
    // in flight) a frame creates no texture or view, only its frame group, so later frames clear and sample textures that
    // earlier frames sampled (write after read across frames), and each copy shows its own frame's colour.
    [Fact]
    public void TransientTargets_ReusedAcrossFrames() => ConformanceFixture.Run(fixture =>
    {
        const int Frames = 6;
        (GraphicsDevice device, CountingBackendDevice backend) = CountingBackend.Open(fixture);
        try
        {
            var kit = new FrameKit(device);
            BufferHandle readback = kit.Readback(Frames);
            ColorValue[] colors = [_red, _blue, _green, new(0.4f, 0, 0.8f, 1), new(0, 0.6f, 0.2f, 1), new(0.8f, 0.8f, 0, 1)];
            int[] creations = new int[Frames];
            for (int frame = 0; frame < Frames; frame++)
            {
                int calls = backend.CreateCalls;
                Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
                TextureHandle transient = PassKit.Created(commands.CreateTransientTexture(new TextureDescription
                {
                    Format = TextureFormat.Rgba8Unorm,
                    Width = FrameKit.Extent,
                    Height = FrameKit.Extent,
                    Usage = TextureUsage.ColorTarget | TextureUsage.Sampled,
                    DebugName = "transient",
                }));
                kit.Clear(commands, transient, colors[frame]);
                BindGroupHandle group = PassKit.Created(device.CreateBindGroup(new BindGroupDescription
                {
                    Layout = kit.SampleLayout,
                    Entries = [BindGroupEntry.FromTexture(0, device.GetDefaultView(transient)), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromBuffer(2, new BufferBinding(kit.IdentityTint))],
                    Lifetime = BindGroupLifetime.Frame,
                }));
                kit.Sample(commands, group);
                kit.CopyTarget(commands, readback, frame);
                Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
                creations[frame] = backend.CreateCalls - calls;
            }

            // A cold frame creates the texture, its default view and the frame group; a warm one only the group.
            Assert.Equal([3, 3, 1, 1, 1, 1], creations);
            byte[][] images = kit.ReadImages(readback, Frames);
            for (int frame = 0; frame < Frames; frame++)
            {
                AssertUniform(images[frame], PassKit.Bytes(colors[frame]));
            }

            kit.Dispose();
            CloseCounted(device);
        }
        finally
        {
            // A failed row still releases its device (the fixture didn't open it); Dispose after CloseCounted does nothing.
            device.Dispose();
        }
    });

    /// <summary>
    /// Applies the fixture's device rules to a device the fixture didn't open (one on a <see cref="CountingBackend"/>):
    /// validation counters and leaks now, then disposes it; its teardown messages reach the fixture's log.
    /// </summary>
    internal static void CloseCounted(GraphicsDevice device)
    {
        GraphicsStatistics statistics = device.Statistics;
        Assert.True(statistics.ValidationErrors == 0 && statistics.ValidationWarnings == 0, statistics.ToString());
        device.ThrowIfLeaks();
        device.Dispose();
    }

    // Asserts five pixels spread over the image (the corners' neighbours and the centre) all have the colour.
    private static void AssertUniform(byte[] image, int[] color)
    {
        PassKit.AssertPixel(image, 1, 1, color);
        PassKit.AssertPixel(image, 62, 1, color);
        PassKit.AssertPixel(image, 1, 62, color);
        PassKit.AssertPixel(image, 62, 62, color);
        PassKit.AssertPixel(image, 32, 32, color);
    }

    // A copy-source buffer holding 64x64 RGBA8 texels at the copy pitch, written before the next frame.
    private static BufferHandle Source(FrameKit kit, byte[] texels)
    {
        BufferHandle buffer = kit.Buffer(FrameKit.ImageBytes, BufferUsage.CopySource | BufferUsage.CopyDestination, "texels");
        byte[] rows = new byte[FrameKit.ImageBytes];
        for (int y = 0; y < FrameKit.Extent; y++)
        {
            texels.AsSpan(y * FrameKit.Extent * 4, FrameKit.Extent * 4).CopyTo(rows.AsSpan(y * FrameKit.Pitch));
        }

        UploadKit.Succeeded(kit.Device.WriteBuffer(buffer, 0, rows));
        return buffer;
    }

    private static void CopyIn(CommandList commands, BufferHandle source, TextureHandle texture) => commands.CopyBufferToTexture(new TextureBufferCopy
    {
        Texture = new TextureLocation(texture),
        Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent),
        Buffer = source,
        BytesPerRow = FrameKit.Pitch,
    });
}
