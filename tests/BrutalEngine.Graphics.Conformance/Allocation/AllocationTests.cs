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
    // group sampling the transient target through it, a second pass drawing that into the kit's target, a copy into a
    // readback buffer, and a TryReadBuffer of it. The frames before the window warm every first-use cost (the transient
    // pool among them); each measured frame must also submit Ready. The last frame's pixels prove the scene ran.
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
        BufferHandle readback = kit.Readback();
        var scene = new Scene(kit, sampleWhite, firstTint, readback, first.ToBytes(), second.ToBytes());

        int failures = 0;
        for (int i = 0; i < WarmFrames; i++)
        {
            failures += scene.Frame();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < MeasuredFrames; i++)
        {
            failures += scene.Frame();
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, failures);
        Assert.True(allocated == 0, $"{allocated} bytes over {MeasuredFrames} frames on {device.Adapter.Name}");
        PassKit.AssertPixel(kit.ReadImages(readback)[0], 32, 32, second.Apply(first.Apply(_white)));
    });

    // The scene's frame; returns the number of steps that failed (0 or more), and allocates nothing in a steady state.
    private sealed class Scene(FrameKit kit, BindGroupHandle sampleWhite, BufferHandle firstTint, BufferHandle readback, byte[] firstBytes, byte[] secondBytes)
    {
        private static readonly TextureDescription _transient = new() { Format = TextureFormat.Rgba8Unorm, Width = FrameKit.Extent, Height = FrameKit.Extent, Usage = TextureUsage.ColorTarget | TextureUsage.Sampled, DebugName = "scene transient" };

        private readonly byte[] _pixels = new byte[16];

        public int Frame()
        {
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
            _ = device.TryReadBuffer(readback, 0, _pixels);
            return failures;
        }
    }
}
