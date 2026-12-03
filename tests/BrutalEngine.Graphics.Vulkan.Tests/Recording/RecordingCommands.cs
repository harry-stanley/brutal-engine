using System.Collections.Generic;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Recording;

namespace BrutalEngine.Graphics.Vulkan.Tests.Recording;

/// <summary>
/// A frame recorder seam that copies every call, in order, into <see cref="Calls"/> (the structures it points to included,
/// read during the call) and then forwards it to <see cref="Inner"/> when one is set. A copy counts the call before it
/// forwards, so rows over this seam prove only what the recorder asked for; the GPU rows observe the driver's effect.
/// </summary>
internal sealed unsafe class RecordingCommands : FrameRecorder.INative
{
    public FrameRecorder.INative? Inner { get; init; }

    public List<object> Calls { get; } = [];

    public void BeginRendering(VkCommandBuffer commands, VkRenderingInfo* info)
    {
        var colors = new VkRenderingAttachmentInfo[info->ColorAttachmentCount];
        for (int i = 0; i < colors.Length; i++)
        {
            colors[i] = info->ColorAttachments[i];
        }

        VkRenderingAttachmentInfo? depth = info->DepthAttachment == null ? null : *info->DepthAttachment;
        Calls.Add(new Begin(commands, *info, colors, depth, info->ColorAttachments == null, info->StencilAttachment == null));
        Inner?.BeginRendering(commands, info);
    }

    public void EndRendering(VkCommandBuffer commands)
    {
        Calls.Add(new End(commands));
        Inner?.EndRendering(commands);
    }

    public void SetViewport(VkCommandBuffer commands, VkViewport* viewport)
    {
        Calls.Add(new Viewport(commands, *viewport));
        Inner?.SetViewport(commands, viewport);
    }

    public void SetScissor(VkCommandBuffer commands, VkRect2D* scissor)
    {
        Calls.Add(new Scissor(commands, *scissor));
        Inner?.SetScissor(commands, scissor);
    }

    /// <summary>A <c>vkCmdBeginRendering</c>: the info (its pointers valid only during the call) and copies of what they pointed to.</summary>
    public sealed record Begin(VkCommandBuffer Commands, VkRenderingInfo Info, VkRenderingAttachmentInfo[] Colors, VkRenderingAttachmentInfo? Depth, bool NullColors, bool NullStencil);

    public sealed record End(VkCommandBuffer Commands);

    public sealed record Viewport(VkCommandBuffer Commands, VkViewport Value);

    public sealed record Scissor(VkCommandBuffer Commands, VkRect2D Value);
}
