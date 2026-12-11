using System;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Conformance.FrameGraph;
using BrutalEngine.Graphics.Conformance.Passes;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.Allocation;

/// <summary>
/// The Allocation category (docs/design/graphics.md section 15; the promise is section 14's): 1,000 steady-state frames
/// of a representative scene allocate 0 managed bytes on the backend under test.
/// </summary>
[Trait("Category", "Gpu")]
public sealed class AllocationTests
{
    private const int WarmFrames = 10;
    private const int MeasuredFrames = 1000;
    private const int Draws = 100;

    private static readonly int[] _white = [255, 255, 255, 255];

    // Each frame: an upload (WriteBuffer of the first pass's tint), a transient render target, a first pass sampling a
    // white texture through a persistent group into it with 100 draws, a transient uniform allocation and a frame bind
    // group sampling the transient target through it, a second pass drawing that into the kit's target, a copy into one
    // of a ring of FramesInFlight + 1 readback buffers, and a TryReadBuffer of the ring's next buffer. That one was last
    // written FramesInFlight frames earlier, whose slot BeginFrame has waited for, so every read takes TryReadBuffer's
    // copy-out path, inside the window. The frames before the window warm every first-use cost (the transient pool among
    // them); each measured frame must also submit Ready and read the scene's pixel. The last frame's pixels prove the
    // scene ran.
    [Fact]
    public void RepresentativeScene_1000Frames_ZeroBytes() => ConformanceFixture.Run(fixture =>
    {
        GraphicsDevice device = fixture.Device;
        using var kit = new FrameKit(device);
        TextureHandle white = kit.Texture(TextureUsage.CopyDestination | TextureUsage.Sampled, "white");
        UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(white), Region = new TextureRegion(0, 0, FrameKit.Extent, FrameKit.Extent) }, FrameKit.Quadrants(_white, _white, _white, _white)));
        var first = new Tint(new Vector4(0.5f, 0.75f, 1, 1), Vector4.Zero);
        var second = new Tint(Vector4.One, new Vector4(0, 0, -0.5f, 0));
        BufferHandle firstTint = kit.Uniform(Tint.Identity, "uploaded tint");
        BindGroupHandle sampleWhite = kit.SampleGroup(white, new BufferBinding(firstTint), "white group");
        var readbacks = new BufferHandle[fixture.Options.FramesInFlight + 1];
        for (int i = 0; i < readbacks.Length; i++)
        {
            readbacks[i] = kit.Readback();
        }

        int[] expected = second.Apply(first.Apply(_white));
        var scene = new Scene(kit, sampleWhite, firstTint, readbacks, first.ToBytes(), second.ToBytes(), expected);

        int failures = 0;
        for (int i = 0; i < WarmFrames; i++)
        {
            failures += scene.Frame(checkPixel: false);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < MeasuredFrames; i++)
        {
            failures += scene.Frame(checkPixel: true);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, failures);
        Assert.Equal(MeasuredFrames, scene.PixelsRead);
        Assert.Equal(0, scene.WrongPixels);
        Assert.True(allocated == 0, $"{allocated} bytes over {MeasuredFrames} frames on {device.Adapter.Name}");
        PassKit.AssertPixel(kit.ReadImages(scene.LastWritten)[0], 32, 32, expected);
    });

    // The scene's frame; returns the number of steps that failed (0 or more), and allocates nothing in a steady state.
    private sealed class Scene(FrameKit kit, BindGroupHandle sampleWhite, BufferHandle firstTint, BufferHandle[] readbacks, byte[] firstBytes, byte[] secondBytes, int[] expected)
    {
        // Pixel (32, 32) of a copied image: rows are FrameKit.Pitch bytes apart.
        private const int PixelOffset = (32 * FrameKit.Pitch) + (32 * 4);

        private static readonly TextureDescription _transient = new() { Format = TextureFormat.Rgba8Unorm, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = TextureUsage.ColorTarget | TextureUsage.Sampled, DebugName = "scene transient" };

        private readonly byte[] _pixel = new byte[4];
        private int _frame;

        // Gets the number of frames whose TryReadBuffer returned true and whose pixel was checked.
        public int PixelsRead { get; private set; }

        // Gets the number of checked pixels more than 1 away from the expected colour in a channel.
        public int WrongPixels { get; private set; }

        // Gets the readback buffer the last frame copied into.
        public BufferHandle LastWritten => readbacks[(_frame - 1) % readbacks.Length];

        public int Frame(bool checkPixel)
        {
            BufferHandle readback = readbacks[_frame % readbacks.Length];
            BufferHandle completed = readbacks[(_frame + 1) % readbacks.Length];
            _frame++;
            GraphicsDevice device = kit.Device;
            int failures = device.BeginFrame(out CommandList commands) == FrameStatus.Ready ? 0 : 1;
            failures += device.WriteBuffer(firstTint, 0, firstBytes).IsSuccess ? 0 : 1;
            Result<TextureHandle> transient = commands.CreateTransientTexture(_transient);
            failures += transient.IsSuccess ? 0 : 1;
            TextureViewHandle transientView = device.GetDefaultView(transient.Value);

            RenderPassEncoder pass = kit.BeginSample(commands, transientView);
            pass.SetBindGroup(0, sampleWhite);
            for (int draw = 0; draw < Draws; draw++)
            {
                pass.Draw(new DrawArguments(6));
            }

            pass.End();

            failures += commands.AllocateTransient(Tint.Size, TransientUsage.Uniform, out TransientAllocation tint).IsSuccess ? 0 : 1;
            secondBytes.CopyTo(tint.Data);
            Result<BindGroupHandle> group = device.CreateBindGroup(new BindGroupDescription
            {
                Layout = kit.SampleLayout,
                Entries = [BindGroupEntry.FromTexture(0, transientView), BindGroupEntry.FromSampler(1, kit.Sampler), BindGroupEntry.FromTransient(2, tint, Tint.Size)],
                Lifetime = BindGroupLifetime.Frame,
            });
            failures += group.IsSuccess ? 0 : 1;
            kit.Sample(commands, group.Value);
            kit.CopyTarget(commands, readback);
            failures += device.SubmitFrame(commands) == FrameStatus.Ready ? 0 : 1;
            if (!device.TryReadBuffer(completed, PixelOffset, _pixel))
            {
                return failures + 1;
            }

            if (checkPixel)
            {
                PixelsRead++;
                for (int c = 0; c < 4; c++)
                {
                    if (Math.Abs(_pixel[c] - expected[c]) > 1)
                    {
                        WrongPixels++;
                        break;
                    }
                }
            }

            return failures;
        }
    }
}
