using BrutalEngine.Graphics.Vulkan.Tests.EndToEnd;
using Xunit;

namespace BrutalEngine.Graphics.Vulkan.Tests.Swapchains;

/// <summary>
/// A render pass whose attachment is an acquired swapchain image's view, through <see cref="GraphicsDevice"/>: the
/// backend resolves the attachment's size from the swapchain image's texture, which the view's description doesn't
/// name (the front end gives swapchain images their handles after the backend registered them).
/// </summary>
[Collection(EndToEndGroup.Name)]
[Trait("Category", "Gpu")]
public sealed class SwapchainViewPassTests(ITestOutputHelper output)
{
    [Fact]
    public void RenderPass_IntoEverySwapchainView_SubmitsClean()
    {
        using var session = GpuSession.AnyWindowed();
        GraphicsDevice device = session.Device;
        SwapchainInfo info = device.GetSwapchainInfo(session.Swapchain);
        output.WriteLine($"Adapter: {device.Adapter.Name}, SDL driver: {session.Platform!.VideoDriver}, {info}");

        // One frame more than there are images, so every image's view is an attachment at least once.
        for (int frame = 0; frame <= info.ImageCount; frame++)
        {
            Assert.Equal(FrameStatus.Ready, device.BeginFrame(out CommandList commands));
            Assert.Equal(AcquireStatus.Acquired, commands.AcquireSwapchainImage(session.Swapchain, out SwapchainImage image));
            RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription { ColorAttachments = [new ColorAttachment(image.View, LoadOp.Clear, StoreOp.Store, new ColorValue(0f, 0.2f, 0.4f, 1f))] });
            pass.End();
            Assert.Equal(FrameStatus.Ready, device.SubmitFrame(commands));
        }

        Assert.True(device.WaitIdle().IsSuccess);
        session.AssertNoValidationMessages();
        session.AssertClean();
    }
}
