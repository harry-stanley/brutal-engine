using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the copy records of a frame's command stream (docs/design/graphics-vulkan.md section 7, "Uploads", its "The
/// copies" bullet, and section 13, rule 3): <c>vkCmdCopyBuffer2</c>, <c>vkCmdCopyImage2</c>,
/// <c>vkCmdCopyBufferToImage2</c> and <c>vkCmdCopyImageToBuffer2</c>
/// (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs</c>: 196-199), one raw call with one region per record.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ids.</b> Each buffer id is one lookup in <see cref="RecorderContext.Buffers"/> and each texture id one in
/// <see cref="RecorderContext.Textures"/>, the source first. An id that isn't live is an <see cref="ErrorKind.Native"/>
/// error with no call: <see cref="StaleBuffer"/> or <see cref="StaleTexture"/>.
/// </para>
/// <para>
/// <b>Layouts and regions.</b> A source texture is read in <c>TRANSFER_SRC_OPTIMAL</c> and a destination texture written
/// in <c>TRANSFER_DST_OPTIMAL</c>, the layouts the <c>CopySource</c> and <c>CopyDestination</c> states map to (section
/// 10); the planner's barriers put them there. The region comes from <see cref="CopyRegionMapping"/>, with the texture's
/// format for a buffer-texture copy; an aspect that isn't a <see cref="TextureAspect"/> member throws
/// <see cref="ArgumentOutOfRangeException"/> from there, after the lookups and before the call.
/// </para>
/// <para>
/// <b>Host readback.</b> A copy to a buffer whose memory is <see cref="BackendMemory.HostReadback"/> sets the caller's flag
/// once its call is made (section 5, "Host visibility for readback"); the destination's lookup gives its memory, so this
/// costs nothing more. A copy to any other buffer, or to a texture, leaves the flag as it was.
/// </para>
/// <para>
/// Pure apart from the native calls and the flag; the device's owner thread uses it. Allocates no managed memory, on success
/// and on failure, except to throw: the infos and regions are on the stack.
/// </para>
/// </remarks>
internal static unsafe class CopyRecorder
{
    /// <summary>The message for a copy record whose buffer id isn't live.</summary>
    internal const string StaleBuffer = "copy record names no live buffer of this device";

    /// <summary>The message for a copy record whose texture id isn't live.</summary>
    internal const string StaleTexture = "copy record names no live texture of this device";

    /// <summary>Records a buffer-to-buffer copy.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <param name="hostReadback">Set when the destination is a <see cref="BackendMemory.HostReadback"/> buffer.</param>
    /// <returns>Success after the call, or <see cref="StaleBuffer"/> with no call.</returns>
    public static Result BufferToBuffer(FrameRecorder.INative native, VkCommandBuffer commands, in CopyBufferToBufferCommand command, in RecorderContext context, ref bool hostReadback)
    {
        if (!context.Buffers.TryGet(command.Source, out BufferFactory.Entry source) || !context.Buffers.TryGet(command.Destination, out BufferFactory.Entry destination))
        {
            return new EngineError(ErrorKind.Native, StaleBuffer);
        }

        VkBufferCopy2 region = CopyRegionMapping.Buffer(command);
        VkCopyBufferInfo2 info = new() { SrcBuffer = source.Buffer, DstBuffer = destination.Buffer, RegionCount = 1, Regions = &region };

        // Sound: the info and its one region are stack locals of this frame.
        native.CopyBuffer(commands, &info);
        hostReadback |= destination.Memory == BackendMemory.HostReadback;
        return Result.Success;
    }

    /// <summary>Records a buffer-to-texture copy.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="StaleBuffer"/> or <see cref="StaleTexture"/> with no call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The aspect isn't a <see cref="TextureAspect"/> member.</exception>
    public static Result BufferToTexture(FrameRecorder.INative native, VkCommandBuffer commands, in CopyBufferTextureCommand command, in RecorderContext context)
    {
        if (!context.Buffers.TryGet(command.Buffer, out BufferFactory.Entry buffer))
        {
            return new EngineError(ErrorKind.Native, StaleBuffer);
        }

        if (!context.Textures.TryGet(command.Texture, out TextureFactory.Entry texture))
        {
            return new EngineError(ErrorKind.Native, StaleTexture);
        }

        VkBufferImageCopy2 region = CopyRegionMapping.BufferImage(command, texture.Description.Format);
        VkCopyBufferToImageInfo2 info = new() { SrcBuffer = buffer.Buffer, DstImage = texture.Image, DstImageLayout = VkImageLayout.TransferDstOptimal, RegionCount = 1, Regions = &region };

        // Sound: the info and its one region are stack locals of this frame.
        native.CopyBufferToImage(commands, &info);
        return Result.Success;
    }

    /// <summary>Records a texture-to-buffer copy.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <param name="hostReadback">Set when the buffer is a <see cref="BackendMemory.HostReadback"/> buffer.</param>
    /// <returns>Success after the call, or <see cref="StaleTexture"/> or <see cref="StaleBuffer"/> with no call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The aspect isn't a <see cref="TextureAspect"/> member.</exception>
    public static Result TextureToBuffer(FrameRecorder.INative native, VkCommandBuffer commands, in CopyBufferTextureCommand command, in RecorderContext context, ref bool hostReadback)
    {
        if (!context.Textures.TryGet(command.Texture, out TextureFactory.Entry texture))
        {
            return new EngineError(ErrorKind.Native, StaleTexture);
        }

        if (!context.Buffers.TryGet(command.Buffer, out BufferFactory.Entry buffer))
        {
            return new EngineError(ErrorKind.Native, StaleBuffer);
        }

        VkBufferImageCopy2 region = CopyRegionMapping.BufferImage(command, texture.Description.Format);
        VkCopyImageToBufferInfo2 info = new() { SrcImage = texture.Image, SrcImageLayout = VkImageLayout.TransferSrcOptimal, DstBuffer = buffer.Buffer, RegionCount = 1, Regions = &region };

        // Sound: the info and its one region are stack locals of this frame.
        native.CopyImageToBuffer(commands, &info);
        hostReadback |= buffer.Memory == BackendMemory.HostReadback;
        return Result.Success;
    }

    /// <summary>Records a texture-to-texture copy.</summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="StaleTexture"/> with no call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An aspect isn't a <see cref="TextureAspect"/> member.</exception>
    public static Result TextureToTexture(FrameRecorder.INative native, VkCommandBuffer commands, in CopyTextureToTextureCommand command, in RecorderContext context)
    {
        if (!context.Textures.TryGet(command.Source, out TextureFactory.Entry source) || !context.Textures.TryGet(command.Destination, out TextureFactory.Entry destination))
        {
            return new EngineError(ErrorKind.Native, StaleTexture);
        }

        VkImageCopy2 region = CopyRegionMapping.Image(command);
        VkCopyImageInfo2 info = new()
        {
            SrcImage = source.Image,
            SrcImageLayout = VkImageLayout.TransferSrcOptimal,
            DstImage = destination.Image,
            DstImageLayout = VkImageLayout.TransferDstOptimal,
            RegionCount = 1,
            Regions = &region,
        };

        // Sound: the info and its one region are stack locals of this frame.
        native.CopyImage(commands, &info);
        return Result.Success;
    }
}
