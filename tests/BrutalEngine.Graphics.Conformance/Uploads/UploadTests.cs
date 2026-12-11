using System;
using System.Collections.Generic;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Uploads;

/// <summary>
/// The Uploads and readback category (docs/design/graphics.md section 15, and section 6 for the rules): buffer and
/// texture writes inside and between frames, write-then-use ordering across frames in flight, upload ring overflow,
/// transient allocations, and <see cref="GraphicsDevice.TryReadBuffer"/> never waiting for the GPU.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class UploadTests
{
    private const int Pitch = TextureBufferCopy.RowPitchAlignment;

    // The smallest ring GraphicsDeviceOptions accepts, so a test can overflow it with small writes.
    private const long SmallRing = 65536;

    // A buffer zeroed by a first write, then 37 bytes written at the unaligned offset 13 (WriteBuffer takes any
    // alignment): the copy into a readback buffer shows the later write over the zeros, in call order. Inside a frame
    // the bytes go through the open slot's ring; between frames through a pending upload block.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteBuffer_LandsBytesInCallOrder(bool inFrame) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        BufferHandle buffer = UploadKit.CreateBuffer(device, 256, BufferUsage.CopySource | BufferUsage.CopyDestination, "written");
        BufferHandle readback = UploadKit.CreateReadback(device, 256);
        byte[] data = UploadKit.Pattern(37, 5);
        CommandList commands = default;
        if (inFrame)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        }

        UploadKit.Succeeded(device.WriteBuffer(buffer, 0, new byte[256]));
        UploadKit.Succeeded(device.WriteBuffer(buffer, 13, data));
        if (!inFrame)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        }

        commands.CopyBufferToBuffer(new BufferCopy { Source = buffer, Destination = readback, Size = 256 });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.Equal(256 + 37, device.Statistics.UploadBytesLastFrame);

        byte[] read = UploadKit.Read(device, readback, 256);
        byte[] expected = new byte[256];
        data.CopyTo(expected, 13);
        Assert.Equal(expected, read);
        device.Destroy(readback);
        device.Destroy(buffer);
    });

    // A write straight into a Readback buffer is a write of the frame that lands it: TryReadBuffer is false until that
    // frame completes, then reads the bytes.
    [Fact]
    public void WriteBuffer_IntoReadback_ReadableOnceLanded() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        BufferHandle readback = UploadKit.CreateReadback(device, 64);
        byte[] data = UploadKit.Pattern(64, 9);

        UploadKit.Succeeded(device.WriteBuffer(readback, 0, data));
        byte[] read = new byte[64];
        Assert.False(device.TryReadBuffer(readback, 0, read));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.False(device.TryReadBuffer(readback, 0, read));

        Assert.Equal(data, UploadKit.Read(device, readback, 64));
        device.Destroy(readback);
    });

    // An 8x6 Rgba8Unorm texture zeroed by a first write, then a 5x3 region at (2, 1) written from rows 32 bytes apart
    // (12 bytes of padding the front end must drop when it repacks), inside or between frames; copied out whole.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteTexture_RepacksRowsIntoRegion(bool inFrame) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        TextureHandle texture = device.CreateTexture(new TextureDescription
        {
            Format = TextureFormat.Rgba8Unorm,
            Width = 8,
            Height = 6,
            // Sampled too: a copy-only texture still gets a default view, which Vulkan refuses (#588).
            Usage = TextureUsage.CopySource | TextureUsage.CopyDestination | TextureUsage.Sampled,
            DebugName = "written",
        }).Value;
        BufferHandle readback = UploadKit.CreateReadback(device, Pitch * 6);
        byte[] data = UploadKit.Pattern((32 * 2) + 20, 3);
        CommandList commands = default;
        if (inFrame)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        }

        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(0, 0, 8, 6) }, new byte[8 * 6 * 4]));
        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(texture), Region = new TextureRegion(2, 1, 5, 3), BytesPerRow = 32 }, data));
        if (!inFrame)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        }

        commands.CopyTextureToBuffer(new TextureBufferCopy { Texture = new TextureLocation(texture), Region = new TextureRegion(0, 0, 8, 6), Buffer = readback, BytesPerRow = Pitch });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        byte[] read = UploadKit.Read(device, readback, Pitch * 6);
        for (int y = 0; y < 6; y++)
        {
            for (int x = 0; x < 8; x++)
            {
                bool inside = x is >= 2 and < 7 && y is >= 1 and < 4;
                ReadOnlySpan<byte> want = inside ? data.AsSpan(((y - 1) * 32) + ((x - 2) * 4), 4) : new byte[4];
                Assert.True(want.SequenceEqual(read.AsSpan((y * Pitch) + (x * 4), 4)), $"texel ({x}, {y})");
            }
        }

        device.Destroy(readback);
        device.Destroy(texture);
    });

    // Six frames back to back with no wait between them, each writing its own value into one buffer and copying it into
    // its own range of a readback buffer. A write runs at the start of the frame that lands it, before the frame's
    // commands, so the even frames write after recording the copy and still see their own value; and never races a frame
    // in flight, so every frame keeps its value. Over every allowed number of frames in flight.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void WriteThenUse_AcrossFrames_EachFrameSeesItsOwnWrite(int framesInFlight) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { FramesInFlight = framesInFlight }).Value;
        BufferHandle buffer = UploadKit.CreateBuffer(device, 64, BufferUsage.CopySource | BufferUsage.CopyDestination, "rewritten");
        BufferHandle readback = UploadKit.CreateReadback(device, 64 * 6);
        for (int frame = 0; frame < 6; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            byte[] value = UploadKit.Pattern(64, 40 * (frame + 1));
            if (frame % 2 == 1)
            {
                UploadKit.Succeeded(device.WriteBuffer(buffer, 0, value));
            }

            commands.CopyBufferToBuffer(new BufferCopy { Source = buffer, Destination = readback, DestinationOffset = 64 * frame, Size = 64 });
            if (frame % 2 == 0)
            {
                UploadKit.Succeeded(device.WriteBuffer(buffer, 0, value));
            }

            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        byte[] read = UploadKit.Read(device, readback, 64 * 6);
        for (int frame = 0; frame < 6; frame++)
        {
            Assert.Equal(UploadKit.Pattern(64, 40 * (frame + 1)), read.AsSpan(64 * frame, 64).ToArray());
        }

        device.Destroy(readback);
        device.Destroy(buffer);
    });

    // On the smallest ring (64 KiB): in one frame, a 40,000-byte write fits, a second doesn't and a third doesn't either;
    // both get dedicated blocks, counted in UploadOverflowBytes, with one warning for the frame. The next frame overflows
    // again and warns again. Between frames, a write larger than a pending block (the ring's size) overflows too.
    // Every byte lands.
    [Fact]
    public void RingOverflow_DedicatedBlocks_LandEveryByte() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { UploadRingBytesPerFrame = SmallRing }).Value;
        const int Size = 40000;
        const int Large = 70000;
        var buffers = new BufferHandle[3];
        for (int i = 0; i < buffers.Length; i++)
        {
            buffers[i] = UploadKit.CreateBuffer(device, Size, BufferUsage.CopySource | BufferUsage.CopyDestination, $"overflow {i}");
        }

        BufferHandle large = UploadKit.CreateBuffer(device, Large, BufferUsage.CopySource | BufferUsage.CopyDestination, "large");
        BufferHandle readback = UploadKit.CreateReadback(device, (Size * 4) + Large);

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        for (int i = 0; i < buffers.Length; i++)
        {
            UploadKit.Succeeded(device.WriteBuffer(buffers[i], 0, UploadKit.Pattern(Size, i + 1)));
            commands.CopyBufferToBuffer(new BufferCopy { Source = buffers[i], Destination = readback, DestinationOffset = Size * i, Size = Size });
        }

        Assert.Equal(2L * Size, device.Statistics.UploadOverflowBytes);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.Equal(3L * Size, device.Statistics.UploadBytesLastFrame);
        Assert.Equal(1, OverflowWarnings(fixture));

        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        UploadKit.Succeeded(device.WriteBuffer(buffers[0], 0, UploadKit.Pattern(Size, 7)));
        UploadKit.Succeeded(device.WriteBuffer(buffers[1], 0, UploadKit.Pattern(Size, 8)));
        commands.CopyBufferToBuffer(new BufferCopy { Source = buffers[1], Destination = readback, DestinationOffset = Size * 3, Size = Size });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.Equal(3L * Size, device.Statistics.UploadOverflowBytes);
        Assert.Equal(2, OverflowWarnings(fixture));

        UploadKit.Succeeded(device.WriteBuffer(large, 0, UploadKit.Pattern(Large, 9)));
        Assert.Equal((3L * Size) + Large, device.Statistics.UploadOverflowBytes);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
        commands.CopyBufferToBuffer(new BufferCopy { Source = large, Destination = readback, DestinationOffset = Size * 4, Size = Large });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));

        byte[] read = UploadKit.Read(device, readback, (Size * 4) + Large);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(UploadKit.Pattern(Size, i + 1), read.AsSpan(Size * i, Size).ToArray());
        }

        Assert.Equal(UploadKit.Pattern(Size, 8), read.AsSpan(Size * 3, Size).ToArray());
        Assert.Equal(UploadKit.Pattern(Large, 9), read.AsSpan(Size * 4, Large).ToArray());
        device.Destroy(readback);
        device.Destroy(large);
        foreach (BufferHandle buffer in buffers)
        {
            device.Destroy(buffer);
        }
    });

    // Three transient allocations in one frame: 17 vertex bytes, then 64 uniform bytes and 32 storage bytes, each offset
    // aligned for its usage after the odd-sized one before it, with distinct contents written through Data; then one past
    // the 64 KiB ring, which gets a dedicated block. Each is copied out of its alias buffer, which carries CopySource.
    [Fact]
    public void Transient_Allocations_AlignedAndCopyable() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { UploadRingBytesPerFrame = SmallRing }).Value;
        GraphicsLimits limits = device.Capabilities.Limits;
        const int Past = 70000;
        (long Bytes, TransientUsage Usage, long Alignment)[] cases =
        [
            (17, TransientUsage.Vertex, 4),
            (64, TransientUsage.Uniform, limits.MinUniformBufferOffsetAlignment),
            (32, TransientUsage.Storage, limits.MinStorageBufferOffsetAlignment),
            (Past, TransientUsage.Vertex, 4),
        ];
        BufferHandle readback = UploadKit.CreateReadback(device, 256 + Past);
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        var offsets = new List<long>();
        for (int i = 0; i < cases.Length; i++)
        {
            UploadKit.Succeeded(commands.AllocateTransient(cases[i].Bytes, cases[i].Usage, out TransientAllocation allocation));
            Assert.Equal(cases[i].Bytes, allocation.Data.Length);
            Assert.Equal(0, allocation.Offset % cases[i].Alignment);
            UploadKit.Pattern((int)cases[i].Bytes, 60 + i).CopyTo(allocation.Data);
            long copied = cases[i].Bytes & ~3L;
            commands.CopyBufferToBuffer(new BufferCopy { Source = allocation.Buffer, SourceOffset = allocation.Offset, Destination = readback, DestinationOffset = 64 * i, Size = copied });
            offsets.Add(allocation.Offset);
        }

        Assert.True(offsets[1] >= offsets[0] + 17 && offsets[2] >= offsets[1] + 64, string.Join(", ", offsets));
        Assert.Equal(Past, device.Statistics.UploadOverflowBytes);
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.Equal(0, device.Statistics.UploadBytesLastFrame);

        byte[] read = UploadKit.Read(device, readback, 256 + Past);
        for (int i = 0; i < cases.Length; i++)
        {
            int copied = (int)(cases[i].Bytes & ~3L);
            Assert.Equal(UploadKit.Pattern((int)cases[i].Bytes, 60 + i).AsSpan(0, copied).ToArray(), read.AsSpan(64 * i, copied).ToArray());
        }

        device.Destroy(readback);
    });

    // TryReadBuffer reads at once a buffer nothing has written; returns false straight after the frame that copies into
    // it is submitted (it never waits for the GPU, so only BeginFrame or WaitIdle can advance CompletedFrameNumber); and
    // turns true once BeginFrame has waited for that frame's slot, without WaitIdle. Over every allowed frames in flight.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TryReadBuffer_NeverWaits(int framesInFlight) => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.CreateDevice(fixture.Options with { FramesInFlight = framesInFlight }).Value;
        BufferHandle source = UploadKit.CreateBuffer(device, 64, BufferUsage.CopySource | BufferUsage.CopyDestination, "source");
        BufferHandle readback = UploadKit.CreateReadback(device, 64);
        byte[] read = new byte[64];
        Assert.True(device.TryReadBuffer(readback, 0, read));

        byte[] data = UploadKit.Pattern(64, 21);
        UploadKit.Succeeded(device.WriteBuffer(source, 0, data));
        Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
        long copyFrame = device.FrameNumber;
        commands.CopyBufferToBuffer(new BufferCopy { Source = source, Destination = readback, Size = 64 });
        Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        Assert.False(device.TryReadBuffer(readback, 0, read));
        Assert.True(device.CompletedFrameNumber < copyFrame);

        // BeginFrame of frame copyFrame + framesInFlight waits for the slot copyFrame used.
        for (int i = 0; i < framesInFlight; i++)
        {
            Assert.False(device.TryReadBuffer(readback, 0, read));
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out commands));
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        Assert.True(device.CompletedFrameNumber >= copyFrame);
        Assert.True(device.TryReadBuffer(readback, 0, read));
        Assert.Equal(data, read);
        Assert.True(device.WaitIdle().IsSuccess);
        device.Destroy(readback);
        device.Destroy(source);
    });

    private static int OverflowWarnings(ConformanceFixture fixture)
    {
        int count = 0;
        foreach ((LogLevel level, _, string message) in fixture.LogRecords())
        {
            if (level == LogLevel.Warning && message.Contains("didn't fit the 65536-byte upload ring", StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }
}
