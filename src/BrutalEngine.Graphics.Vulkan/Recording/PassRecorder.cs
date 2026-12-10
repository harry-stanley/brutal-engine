using System;
using Brutal.Numerics;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the start and end of a render pass with dynamic rendering (docs/design/graphics-vulkan.md section 10, "Barriers
/// and layouts", its "Render passes" bullet): <c>vkCmdBeginRendering</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:208</c>) with one
/// <c>VkRenderingAttachmentInfo</c> per attachment, then the viewport and scissor reset to the full attachment (graphics
/// note section 9); <c>vkCmdEndRendering</c> (<c>:209</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Attachments.</b> Each <see cref="AttachmentCommand"/> resolves its view id in the view table, then the view's texture
/// handle through the front end's handle table to the texture's entry. A color attachment is in
/// <c>COLOR_ATTACHMENT_OPTIMAL</c> and clears to <see cref="AttachmentCommand.ClearColor"/>; the depth attachment is in
/// <c>DEPTH_STENCIL_ATTACHMENT_OPTIMAL</c> and clears to <see cref="AttachmentCommand.ClearDepth"/> (the layouts the
/// <c>ColorTarget</c> and <c>DepthReadWrite</c> states map to). <see cref="LoadOp"/> and <see cref="StoreOp"/> are recorded
/// as given: their members have the numeric values of <c>VkAttachmentLoadOp</c> and <c>VkAttachmentStoreOp</c>, and the
/// backend requires a member. The pass has no stencil attachment, one layer and no view mask.
/// </para>
/// <para>
/// <b>Size.</b> An attachment's size is its texture's at the view's base mip level (halved per level, at least 1). The
/// render area, and the viewport and scissor the pass starts with, cover the smallest width and the smallest height over
/// the attachments: the whole of every attachment when their sizes match. The viewport goes through
/// <see cref="ViewportMapping"/>, so it is flipped like every other viewport, with the depth range 0 to 1.
/// </para>
/// <para>
/// <b>Failures.</b> A begin record whose attachments the backend can't record is an <see cref="ErrorKind.Native"/> error
/// with no call: <see cref="MalformedPass"/> when the trailing part isn't <see cref="BeginRenderPassCommand.ColorCount"/>
/// attachments plus one with depth, when the pass has no attachment, or when it has more than
/// <see cref="MaxColorAttachments"/> color attachments (the stack bound); <see cref="StaleAttachment"/> when a view id, or
/// its texture's id, isn't live. A stale texture handle in a view throws from the handle table, as it documents. The
/// pass's label is recorded through <see cref="DebugGroupRecorder"/>, its begin label after the checks and before
/// <c>vkCmdBeginRendering</c>, its end label after <c>vkCmdEndRendering</c>; an end while a group opened in the pass is
/// still open is its <see cref="DebugGroupRecorder.Unbalanced"/> error with no call. The timestamp query indices are
/// written by <see cref="FrameRecorder"/>, before <see cref="Begin"/> and after <see cref="End"/>.
/// </para>
/// <para>
/// Pure apart from the native calls; the device's owner thread uses it. Allocates no managed memory: the attachment infos
/// are on the stack.
/// </para>
/// </remarks>
internal static unsafe class PassRecorder
{
    /// <summary>The most color attachments a pass records: the attachment infos are on the stack.</summary>
    internal const int MaxColorAttachments = 8;

    /// <summary>The message for a begin record whose attachments don't match its payload or the stack bound.</summary>
    internal const string MalformedPass = "render pass attachments don't match the begin record or the recorder's bound";

    /// <summary>The message for an attachment whose view, or the view's texture, isn't live.</summary>
    internal const string StaleAttachment = "render pass attachment names no live texture view of this device";

    /// <summary>Records a pass's start, as the remarks give it.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="pass">The begin record's payload.</param>
    /// <param name="attachments">The begin record's trailing part: the color attachments, then the depth one.</param>
    /// <param name="context">The device's tables.</param>
    /// <param name="groups">The call's debug groups, which record the pass's label.</param>
    /// <returns>Success after the calls, or the error with no call.</returns>
    public static Result Begin(FrameRecorder.INative native, VkCommandBuffer commands, in BeginRenderPassCommand pass, ReadOnlySpan<AttachmentCommand> attachments, in RecorderContext context, ref DebugGroupRecorder groups)
    {
        int colors = pass.ColorCount;
        if (colors > MaxColorAttachments || attachments.Length == 0 || attachments.Length != colors + (pass.HasDepth ? 1 : 0))
        {
            return new EngineError(ErrorKind.Native, MalformedPass);
        }

        // Sound: room for the most attachments a pass records, a stack local of this frame; the info below points into it
        // only during the call, which copies what it reads.
        VkRenderingAttachmentInfo* infos = stackalloc VkRenderingAttachmentInfo[MaxColorAttachments + 1];
        int width = int.MaxValue;
        int height = int.MaxValue;
        for (int i = 0; i < attachments.Length; i++)
        {
            ref readonly AttachmentCommand attachment = ref attachments[i];
            if (!TryGetSize(attachment.View, context, out ViewFactory.Entry view, out int attachmentWidth, out int attachmentHeight))
            {
                return new EngineError(ErrorKind.Native, StaleAttachment);
            }

            bool depth = i == colors;
            VkClearValue clear = default;
            if (depth)
            {
                clear.DepthStencil.Depth = attachment.ClearDepth;
            }
            else
            {
                ColorValue color = attachment.ClearColor;
                clear.Color.Float32 = new float4(color.R, color.G, color.B, color.A);
            }

            infos[i] = new VkRenderingAttachmentInfo
            {
                ImageView = view.View,
                ImageLayout = depth ? VkImageLayout.DepthStencilAttachmentOptimal : VkImageLayout.ColorAttachmentOptimal,
                LoadOp = (VkAttachmentLoadOp)attachment.Load,
                StoreOp = (VkAttachmentStoreOp)attachment.Store,
                ClearValue = clear,
            };
            width = Math.Min(width, attachmentWidth);
            height = Math.Min(height, attachmentHeight);
        }

        VkRect2D area = new() { Extent = new VkExtent2D { Width = width, Height = height } };
        VkRenderingInfo info = new()
        {
            RenderArea = area,
            LayerCount = 1,
            ColorAttachmentCount = colors,
            ColorAttachments = colors == 0 ? null : infos,
            DepthAttachment = pass.HasDepth ? infos + colors : null,
        };
        VkViewport viewport = ViewportMapping.ToVk(new Viewport(0, 0, width, height));

        groups.BeginPass(pass.Label, context);

        // Sound: the info, its attachments, the viewport and the area are stack locals of this frame.
        native.BeginRendering(commands, &info);
        native.SetViewport(commands, &viewport);
        native.SetScissor(commands, &area);
        return Result.Success;
    }

    /// <summary>Records the open pass's end.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording, inside a pass.</param>
    /// <param name="groups">The call's debug groups, which record the pass's end label.</param>
    /// <returns>Success after the calls, or <see cref="DebugGroupRecorder.Unbalanced"/> with no call.</returns>
    public static Result End(FrameRecorder.INative native, VkCommandBuffer commands, ref DebugGroupRecorder groups)
    {
        Result balanced = groups.CheckPassEnd();
        if (balanced.IsFailure)
        {
            return balanced;
        }

        native.EndRendering(commands);
        groups.EndPass();
        return Result.Success;
    }

    // Resolves an attachment's view and its size at the view's base mip level; false when the view or its texture isn't live.
    // A swapchain image's view carries its texture's backend id, since its description names no texture.
    private static bool TryGetSize(ulong viewId, in RecorderContext context, out ViewFactory.Entry view, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (!context.Views.TryGet(viewId, out view)
            || !context.Textures.TryGet(view.SwapchainTexture != 0 ? view.SwapchainTexture : context.Objects.GetId(view.Description.Texture), out TextureFactory.Entry texture))
        {
            return false;
        }

        int level = view.Description.BaseMipLevel;
        width = Math.Max(1, texture.Description.Width >> level);
        height = Math.Max(1, texture.Description.Height >> level);
        return true;
    }
}
