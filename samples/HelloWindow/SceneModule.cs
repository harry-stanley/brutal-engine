using System;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime;

namespace HelloWindow;

/// <summary>
/// The scene: every frame with an image clears it to a slowly cycling colour, so a frozen window is easy to spot. The host
/// calls it only once the splash is over. Allocates nothing per frame.
/// </summary>
internal sealed class SceneModule() : EngineModule(new ModuleInfo { Name = "HelloWindow.Scene" })
{
    /// <summary>The colour frame <paramref name="frameNumber"/> clears to: linear values, which an sRGB image encodes.</summary>
    /// <param name="frameNumber">The frame's number.</param>
    /// <returns>Each channel 0.05 to 0.45, a third of a cycle apart, one cycle in 180π (about 565) frames; alpha 1.</returns>
    public static ColorValue ClearColour(long frameNumber)
    {
        float t = frameNumber / 90.0f;
        return new ColorValue(0.25f + (0.2f * MathF.Sin(t)), 0.25f + (0.2f * MathF.Sin(t + 2.1f)), 0.25f + (0.2f * MathF.Sin(t + 4.2f)), 1.0f);
    }

    /// <summary>Clears the acquired image; a frame without one (minimised, skipped, lost) records nothing.</summary>
    /// <param name="frame">The frame.</param>
    /// <param name="commands">The frame's command list.</param>
    /// <param name="target">The frame's swapchain image and how it was acquired.</param>
    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        if (target.Status is not (AcquireStatus.Acquired or AcquireStatus.Recreated))
        {
            return;
        }

        RenderPassEncoder pass = commands.BeginRenderPass(new RenderPassDescription
        {
            ColorAttachments = [new ColorAttachment(target.Image.View, LoadOp.Clear, StoreOp.Store, ClearColour(frame.FrameNumber))],
        });
        pass.End();
    }
}
