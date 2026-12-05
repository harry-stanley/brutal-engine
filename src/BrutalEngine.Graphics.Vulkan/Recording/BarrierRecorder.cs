using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the barrier records of a frame's command stream (docs/design/graphics-vulkan.md section 10, "Barriers and
/// layouts"), and the host-read barrier that ends a frame which wrote a readback buffer (section 5, "Host visibility for
/// readback"), with <c>vkCmdPipelineBarrier2</c> (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs:193</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Transitions.</b> Each <see cref="ResourceTransition"/> becomes one buffer or image barrier with the stages, access
/// and layout <see cref="ResourceStateMapping"/> gives its two states: the source side from
/// <see cref="ResourceTransition.Before"/> and <see cref="ResourceTransition.BeforeStages"/>, the destination side from
/// <see cref="ResourceTransition.After"/> and <see cref="ResourceTransition.AfterStages"/>. A buffer barrier covers the
/// whole buffer (offset 0, <c>VK_WHOLE_SIZE</c>); an image barrier covers the transition's mip and layer range, with the
/// depth aspect for a depth format and the color aspect otherwise. Every barrier uses <c>QUEUE_FAMILY_IGNORED</c> on both
/// sides, no dependency flags and no chain.
/// </para>
/// <para>
/// <b>Batches.</b> A record's barriers are built on the stack and recorded in calls of at most <see cref="BatchSize"/>
/// transitions each, in the record's order: one call for a record of up to <see cref="BatchSize"/>, more for a longer one.
/// The transitions of one record don't depend on each other (<see cref="BarrierCommand"/>), so splitting them changes
/// nothing.
/// </para>
/// <para>
/// <b>Acquired images.</b> An image barrier whose image is one of the frame's acquired swapchain images gets the two stage
/// rules, whatever the table gives its states: a transition out of <see cref="ResourceState.Undefined"/> has
/// <c>COLOR_ATTACHMENT_OUTPUT</c> as its source stage, the stage the acquire semaphore is waited at; a transition to
/// <see cref="ResourceState.Present"/> has <c>COLOR_ATTACHMENT_OUTPUT</c> as its destination stage with no access, the
/// stage the render-finished semaphore signals at (<c>samples/HelloWindow/FrameRenderer.cs:277-294</c>, <c>:318-333</c>).
/// </para>
/// <para>
/// <b>Failures.</b> Every transition is checked before the first call, so a record that fails makes no call. A
/// <see cref="BarrierCommand.Count"/> below 1 or different from the trailing part's length is the
/// <see cref="ErrorKind.Native"/> error <see cref="MalformedBarrier"/>; a buffer or texture id that isn't live is
/// <see cref="StaleBuffer"/> or <see cref="StaleTexture"/>. A state that isn't a <see cref="ResourceState"/> member, or
/// stages that aren't valid for it, throw from <see cref="ResourceStateMapping.Get"/> (front-end bugs), also before the
/// first call. Mip and layer ranges are recorded as given: the front end puts them inside the texture.
/// </para>
/// <para>
/// Pure apart from the native calls; the device's owner thread uses it. Allocates no managed memory, on success and on
/// failure, except to throw: the barriers are on the stack.
/// </para>
/// </remarks>
internal static unsafe class BarrierRecorder
{
    /// <summary>The most transitions one <c>vkCmdPipelineBarrier2</c> call records: the barriers are on the stack.</summary>
    internal const int BatchSize = 64;

    /// <summary>The message for a barrier record whose count doesn't match its trailing part.</summary>
    internal const string MalformedBarrier = "barrier record's transition count is below 1 or doesn't match its trailing part";

    /// <summary>The message for a buffer transition whose id isn't live.</summary>
    internal const string StaleBuffer = "barrier transition names no live buffer of this device";

    /// <summary>The message for a texture transition whose id isn't live.</summary>
    internal const string StaleTexture = "barrier transition names no live texture of this device";

    /// <summary>Records one barrier record, as the remarks give it.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording, outside a render pass.</param>
    /// <param name="command">The record's payload.</param>
    /// <param name="transitions">The record's trailing part.</param>
    /// <param name="context">The device's tables.</param>
    /// <param name="acquired">The frame's acquired images, whose barriers get the stage rules.</param>
    /// <returns>Success after the calls, or the error with no call.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A state isn't a <see cref="ResourceState"/> member, or stages have a bit that isn't a <see cref="ShaderStages"/>
    /// member.
    /// </exception>
    /// <exception cref="ArgumentException">A shader state's stages are <see cref="ShaderStages.None"/>.</exception>
    public static Result Record(FrameRecorder.INative native, VkCommandBuffer commands, in BarrierCommand command, ReadOnlySpan<ResourceTransition> transitions, in RecorderContext context, ReadOnlySpan<FrameRecorder.AcquiredImage> acquired)
    {
        Result checkedAll = Check(command, transitions, context);
        if (checkedAll.IsFailure)
        {
            return checkedAll;
        }

        // Sound: room for one batch of each kind, stack locals of this frame; the dependency info points into them only
        // during each call, which copies what it reads.
        VkBufferMemoryBarrier2* buffers = stackalloc VkBufferMemoryBarrier2[BatchSize];
        VkImageMemoryBarrier2* images = stackalloc VkImageMemoryBarrier2[BatchSize];
        int bufferCount = 0;
        int imageCount = 0;
        for (int i = 0; i < transitions.Length; i++)
        {
            ref readonly ResourceTransition transition = ref transitions[i];
            (VkPipelineStageFlags2 srcStages, VkAccessFlags2 srcAccess, VkImageLayout oldLayout) = ResourceStateMapping.Get(transition.Before, transition.BeforeStages);
            (VkPipelineStageFlags2 dstStages, VkAccessFlags2 dstAccess, VkImageLayout newLayout) = ResourceStateMapping.Get(transition.After, transition.AfterStages);
            if (transition.IsTexture)
            {
                _ = context.Textures.TryGet(transition.Resource, out TextureFactory.Entry texture);
                if (IsAcquired(texture.Image, acquired))
                {
                    srcStages = transition.Before == ResourceState.Undefined ? VkPipelineStageFlags2.ColorAttachmentOutputBit : srcStages;
                    dstStages = transition.After == ResourceState.Present ? VkPipelineStageFlags2.ColorAttachmentOutputBit : dstStages;
                }

                images[imageCount++] = new VkImageMemoryBarrier2
                {
                    SrcStageMask = srcStages,
                    SrcAccessMask = srcAccess,
                    DstStageMask = dstStages,
                    DstAccessMask = dstAccess,
                    OldLayout = oldLayout,
                    NewLayout = newLayout,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Image = texture.Image,
                    SubresourceRange = new VkImageSubresourceRange
                    {
                        AspectMask = texture.Description.Format is TextureFormat.Depth16Unorm or TextureFormat.Depth32Float ? VkImageAspectFlags.DepthBit : VkImageAspectFlags.ColorBit,
                        BaseMipLevel = transition.BaseMipLevel,
                        LevelCount = transition.MipLevelCount,
                        BaseArrayLayer = transition.BaseArrayLayer,
                        LayerCount = transition.ArrayLayerCount,
                    },
                };
            }
            else
            {
                _ = context.Buffers.TryGet(transition.Resource, out BufferFactory.Entry buffer);
                buffers[bufferCount++] = new VkBufferMemoryBarrier2
                {
                    SrcStageMask = srcStages,
                    SrcAccessMask = srcAccess,
                    DstStageMask = dstStages,
                    DstAccessMask = dstAccess,
                    SrcQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    DstQueueFamilyIndex = VK.QUEUE_FAMILY_IGNORED,
                    Buffer = buffer.Buffer,
                    Size = new ByteSize64(ulong.MaxValue),
                };
            }

            if (bufferCount + imageCount == BatchSize || i == transitions.Length - 1)
            {
                VkDependencyInfo dependency = new()
                {
                    BufferMemoryBarrierCount = bufferCount,
                    BufferMemoryBarriers = bufferCount == 0 ? null : buffers,
                    ImageMemoryBarrierCount = imageCount,
                    ImageMemoryBarriers = imageCount == 0 ? null : images,
                };
                native.PipelineBarrier(commands, &dependency);
                bufferCount = 0;
                imageCount = 0;
            }
        }

        return Result.Success;
    }

    /// <summary>
    /// Records the host-read barrier: one <c>VkMemoryBarrier2</c> from <c>COPY</c> / <c>TRANSFER_WRITE</c> to
    /// <c>HOST</c> / <c>HOST_READ</c>, which makes a frame's copies to readback buffers visible to the host once its fence
    /// has signalled.
    /// </summary>
    /// <param name="native">Makes the native call.</param>
    /// <param name="commands">The command buffer, recording, outside a render pass.</param>
    public static void HostRead(FrameRecorder.INative native, VkCommandBuffer commands)
    {
        VkMemoryBarrier2 barrier = new()
        {
            SrcStageMask = VkPipelineStageFlags2.CopyBit,
            SrcAccessMask = VkAccessFlags2.TransferWriteBit,
            DstStageMask = VkPipelineStageFlags2.HostBit,
            DstAccessMask = VkAccessFlags2.HostReadBit,
        };
        VkDependencyInfo dependency = new() { MemoryBarrierCount = 1, MemoryBarriers = &barrier };

        // Sound: the barrier and the dependency info are stack locals of this frame.
        native.PipelineBarrier(commands, &dependency);
    }

    // Checks the count and every transition's id and states, so a record that fails makes no call.
    private static Result Check(in BarrierCommand command, ReadOnlySpan<ResourceTransition> transitions, in RecorderContext context)
    {
        if (command.Count < 1 || command.Count != transitions.Length)
        {
            return new EngineError(ErrorKind.Native, MalformedBarrier);
        }

        foreach (ref readonly ResourceTransition transition in transitions)
        {
            if (transition.IsTexture ? !context.Textures.TryGet(transition.Resource, out _) : !context.Buffers.TryGet(transition.Resource, out _))
            {
                return new EngineError(ErrorKind.Native, transition.IsTexture ? StaleTexture : StaleBuffer);
            }

            _ = ResourceStateMapping.Get(transition.Before, transition.BeforeStages);
            _ = ResourceStateMapping.Get(transition.After, transition.AfterStages);
        }

        return Result.Success;
    }

    // Whether an image is one of the frame's acquired swapchain images.
    private static bool IsAcquired(VkImage image, ReadOnlySpan<FrameRecorder.AcquiredImage> acquired)
    {
        foreach (ref readonly FrameRecorder.AcquiredImage candidate in acquired)
        {
            if (candidate.Image.VkHandle == image.VkHandle)
            {
                return true;
            }
        }

        return false;
    }
}
