using System.Collections.Generic;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// A render pass whose color attachment is a transient texture's view, recorded by the Vulkan backend through the public
/// <see cref="GraphicsDevice"/> API, frame after frame while the transient pool gives the pooled texture new handles each
/// frame: the recorder resolves an attachment's texture by the backend id its view keeps, never through the handle the
/// view was created with, which the pool frees.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class TransientColorTargetTests
{
    private const int Frames = 6;
    private const int Extent = 16;
    private const int BytesPerRow = TextureBufferCopy.RowPitchAlignment;

    // Six frames (two in flight, so the pool's two textures are each handed out three times): each clears a transient
    // texture to its own colour (exact in 8-bit unorm) and copies it into its own slot of a readback buffer. Every frame
    // submits, every frame's texture handle is new, each slot holds its frame's colour, and validation stays clean.
    [Fact]
    public void TransientColorTarget_RendersAcrossFrames()
    {
        using var session = GpuSession.Offscreen();
        GraphicsDevice device = session.Device;
        BufferHandle readback = Created(device.CreateBuffer(new BufferDescription { Size = BytesPerRow * Extent * Frames, Usage = BufferUsage.CopyDestination, Memory = MemoryIntent.Readback, DebugName = "transient readback" }));
        var handles = new HashSet<TextureHandle>();
        for (int frame = 0; frame < Frames; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            TextureHandle texture = Created(commands.CreateTransientTexture(new TextureDescription
            {
                Format = TextureFormat.Rgba8Unorm,
                Width = Extent,
                Height = Extent,
                Usage = TextureUsage.ColorTarget | TextureUsage.CopySource,
                DebugName = "transient target",
            }));
            Assert.True(handles.Add(texture), $"frame {frame} got the handle of an earlier frame");
            commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(device.GetDefaultView(texture), LoadOp.Clear, StoreOp.Store, Color(frame))] }).End();
            commands.CopyTextureToBuffer(new TextureBufferCopy
            {
                Texture = new TextureLocation(texture),
                Region = new TextureRegion(0, 0, Extent, Extent),
                Buffer = readback,
                BufferOffset = (long)BytesPerRow * Extent * frame,
                BytesPerRow = BytesPerRow,
            });
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        Assert.True(device.WaitIdle().IsSuccess);
        byte[] pixels = new byte[BytesPerRow * Extent * Frames];
        Assert.True(device.TryReadBuffer(readback, 0, pixels));
        for (int frame = 0; frame < Frames; frame++)
        {
            byte[] expected = Bytes(frame);
            int corner = BytesPerRow * Extent * frame;
            int last = corner + (BytesPerRow * (Extent - 1)) + ((Extent - 1) * 4);
            Assert.Equal(expected, pixels[corner..(corner + 4)]);
            Assert.Equal(expected, pixels[last..(last + 4)]);
        }

        device.Destroy(readback);
        session.AssertNoValidationMessages();
        session.AssertClean();
    }

    // A colour per frame, each channel a whole 8-bit unorm value: red 51 per frame up, green 51 per frame down, blue
    // 255 or 102.
    private static byte[] Bytes(int frame) => [(byte)(51 * frame), (byte)(255 - (51 * frame)), (byte)(frame % 2 == 0 ? 255 : 102), 255];

    private static ColorValue Color(int frame)
    {
        byte[] bytes = Bytes(frame);
        return new ColorValue(bytes[0] / 255f, bytes[1] / 255f, bytes[2] / 255f, 1);
    }

    private static T Created<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, result.ToString());
        return result.Value;
    }
}
