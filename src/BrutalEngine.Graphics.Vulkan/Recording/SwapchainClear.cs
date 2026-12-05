using System;
using Brutal.Numerics;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records a <see cref="CommandKind.ClearSwapchainImage"/> record (docs/design/graphics-vulkan.md section 10, "Barriers
/// and layouts", its <c>ClearSwapchainImage</c> bullet): an empty dynamic-rendering pass over the whole acquired image
/// that clears it to opaque black, <c>vkCmdBeginRendering</c> then <c>vkCmdEndRendering</c>.
/// </summary>
/// <remarks>
/// <para>
/// The image is named by its position in the frame's acquired images. Its one color attachment is the image's view in
/// <c>COLOR_ATTACHMENT_OPTIMAL</c>, the layout the <see cref="ResourceState.ColorTarget"/> state maps to, with
/// <c>LOAD_OP_CLEAR</c> to (0, 0, 0, 1) and <c>STORE_OP_STORE</c>; the render area is the image's extent, with one layer.
/// The clear needs only colour-attachment usage, so the planner surrounds the record with <c>ColorTarget</c> transitions.
/// No viewport or scissor is set: the pass draws nothing.
/// </para>
/// <para>
/// An index outside the acquired images is the <see cref="ErrorKind.Native"/> error <see cref="NoImage"/> with no call.
/// Pure apart from the native calls; the device's owner thread uses it. Allocates no managed memory: the infos are on the
/// stack.
/// </para>
/// </remarks>
internal static unsafe class SwapchainClear
{
    /// <summary>The message for a clear whose index names no acquired image.</summary>
    internal const string NoImage = "swapchain clear names no image the frame acquired";

    /// <summary>Records the clear, as the remarks give it.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording, outside a render pass.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="acquired">The frame's acquired images, in the plan's order.</param>
    /// <returns>Success after the calls, or <see cref="NoImage"/> with no call.</returns>
    public static Result Record(FrameRecorder.INative native, VkCommandBuffer commands, in ClearSwapchainImageCommand command, ReadOnlySpan<FrameRecorder.AcquiredImage> acquired)
    {
        if ((uint)command.AcquiredIndex >= (uint)acquired.Length)
        {
            return new EngineError(ErrorKind.Native, NoImage);
        }

        ref readonly FrameRecorder.AcquiredImage image = ref acquired[command.AcquiredIndex];
        VkClearValue black = default;
        black.Color.Float32 = new float4(0, 0, 0, 1);
        VkRenderingAttachmentInfo attachment = new()
        {
            ImageView = image.View,
            ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            LoadOp = VkAttachmentLoadOp.Clear,
            StoreOp = VkAttachmentStoreOp.Store,
            ClearValue = black,
        };
        VkRenderingInfo info = new()
        {
            RenderArea = new VkRect2D { Extent = image.Extent },
            LayerCount = 1,
            ColorAttachmentCount = 1,
            ColorAttachments = &attachment,
        };

        // Sound: the info and its one attachment are stack locals of this frame.
        native.BeginRendering(commands, &info);
        native.EndRendering(commands);
        return Result.Success;
    }
}
