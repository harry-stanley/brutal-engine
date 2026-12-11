using BrutalEngine.Graphics.Conformance.Swapchain;
using BrutalEngine.Graphics.Conformance.Uploads;
using Xunit;

namespace BrutalEngine.Graphics.Conformance.FrameGraph;

/// <content>
/// Swapchain images presented: the row opens a window (<see cref="PresentingWindow"/>), so the class runs in
/// <see cref="SwapchainGroup"/>, alone after the parallel tests.
/// </content>
[Collection(SwapchainGroup.Name)]
public sealed partial class FrameGraphTests(ITestOutputHelper output)
{
    // Nine frames on a presenting window, three of each way an acquired image is written before it is presented: a pass
    // that samples an offscreen texture into it (after a pass that clears the texture, and before one that clears the
    // texture again: write after read on the texture); nothing (the front end clears it); a WriteTexture into it, where
    // the swapchain takes copies (else the sampling pass again). Each image goes from undefined to its write's state and
    // then to present, under synchronization validation.
    [Fact]
    public void SwapchainImages_Presented() => ConformanceFixture.Run(fixture =>
    {
        using var window = PresentingWindow.Open(fixture, output);
        GraphicsDevice device = window.Device;
        var kit = new FrameKit(device);
        TextureHandle texture = kit.Texture(TextureUsage.ColorTarget | TextureUsage.Sampled, "presented source");
        BindGroupHandle group = kit.SampleGroup(texture, new BufferBinding(kit.IdentityTint));
        SwapchainInfo info = device.GetSwapchainInfo(window.Swapchain);
        GraphicsPipelineHandle pipeline = kit.SamplePipeline(info.Format);
        output.WriteLine($"Swapchain: {info}");
        for (int frame = 0; frame < 9; frame++)
        {
            int kind = frame % 3;
            (AcquireStatus status, _) = window.Frame((commands, image) =>
            {
                if (kind == 1)
                {
                    return;
                }

                if (kind == 2 && info.SupportsCopyDestination)
                {
                    UploadKit.Succeeded(device.WriteTexture(new TextureWrite { Target = new TextureLocation(image.Texture), Region = new TextureRegion(0, 0, image.Width, image.Height) }, UploadKit.Pattern(image.Width * image.Height * 4, frame)));
                    return;
                }

                kit.Clear(commands, texture, new ColorValue(frame / 9f, 0.5f, 1, 1));
                kit.Sample(commands, group, image.View, pipeline);
                kit.Clear(commands, texture, default);
            });
            Assert.True(status is AcquireStatus.Acquired or AcquireStatus.Recreated, $"frame {frame}: {status}");
        }

        Assert.True(device.WaitIdle().IsSuccess);
        kit.Dispose();
    });
}
