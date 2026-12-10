using System;
using System.Collections.Generic;
using System.Text;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Graphics.Vulkan.Devices;
using BrutalEngine.Graphics.Vulkan.Recording;
using Xunit;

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

    public void BindPipeline(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipeline pipeline)
    {
        Calls.Add(new Pipeline(commands, bindPoint, pipeline));
        Inner?.BindPipeline(commands, bindPoint, pipeline);
    }

    public void BindDescriptorSet(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipelineLayout layout, int index, VkDescriptorSet* set)
    {
        Calls.Add(new Set(commands, bindPoint, layout, index, *set));
        Inner?.BindDescriptorSet(commands, bindPoint, layout, index, set);
    }

    public void BindVertexBuffer(VkCommandBuffer commands, int slot, VkBuffer* buffer, ByteSize64* offset)
    {
        Calls.Add(new VertexBuffer(commands, slot, *buffer, offset->Value));
        Inner?.BindVertexBuffer(commands, slot, buffer, offset);
    }

    public void BindIndexBuffer(VkCommandBuffer commands, VkBuffer buffer, ByteSize64 offset, VkIndexType type)
    {
        Calls.Add(new IndexBuffer(commands, buffer, offset.Value, (int)type));
        Inner?.BindIndexBuffer(commands, buffer, offset, type);
    }

    public void Draw(VkCommandBuffer commands, int vertexCount, int instanceCount, int firstVertex, int firstInstance)
    {
        Calls.Add(new DrawCall(commands, vertexCount, instanceCount, firstVertex, firstInstance));
        Inner?.Draw(commands, vertexCount, instanceCount, firstVertex, firstInstance);
    }

    public void DrawIndexed(VkCommandBuffer commands, int indexCount, int instanceCount, int firstIndex, int vertexOffset, int firstInstance)
    {
        Calls.Add(new DrawIndexedCall(commands, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance));
        Inner?.DrawIndexed(commands, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);
    }

    public void PushConstants(VkCommandBuffer commands, VkPipelineLayout layout, VkShaderStageFlags stages, int offset, int size, byte* values)
    {
        Calls.Add(new PushConstantsCall(commands, layout, stages, offset, new ReadOnlySpan<byte>(values, size).ToArray()));
        Inner?.PushConstants(commands, layout, stages, offset, size, values);
    }

    public void Dispatch(VkCommandBuffer commands, int groupCountX, int groupCountY, int groupCountZ)
    {
        Calls.Add(new DispatchCall(commands, groupCountX, groupCountY, groupCountZ));
        Inner?.Dispatch(commands, groupCountX, groupCountY, groupCountZ);
    }

    public void BeginLabel(VkCommandBuffer commands, VkDebugUtilsLabelEXT* label)
    {
        // The name must be NUL-terminated within the recorder's stack buffer.
        ReadOnlySpan<byte> name = new(label->LabelName, DebugNames.BufferSize);
        int length = name.IndexOf((byte)0);
        Assert.InRange(length, 0, DebugNames.BufferSize - 1);
        Calls.Add(new BeginLabelCall(commands, Encoding.UTF8.GetString(name[..length]), label->Next == null));
        Inner?.BeginLabel(commands, label);
    }

    public void EndLabel(VkCommandBuffer commands)
    {
        Calls.Add(new EndLabelCall(commands));
        Inner?.EndLabel(commands);
    }

    public void CopyBuffer(VkCommandBuffer commands, VkCopyBufferInfo2* info)
    {
        Assert.True(info->Next == null && info->RegionCount == 1);
        Calls.Add(new CopyBufferCall(commands, info->SrcBuffer, info->DstBuffer, Describe(*info->Regions)));
        Inner?.CopyBuffer(commands, info);
    }

    public void CopyBufferToImage(VkCommandBuffer commands, VkCopyBufferToImageInfo2* info)
    {
        Assert.True(info->Next == null && info->RegionCount == 1);
        Calls.Add(new CopyBufferToImageCall(commands, info->SrcBuffer, info->DstImage, info->DstImageLayout, Describe(*info->Regions)));
        Inner?.CopyBufferToImage(commands, info);
    }

    public void CopyImageToBuffer(VkCommandBuffer commands, VkCopyImageToBufferInfo2* info)
    {
        Assert.True(info->Next == null && info->RegionCount == 1);
        Calls.Add(new CopyImageToBufferCall(commands, info->SrcImage, info->SrcImageLayout, info->DstBuffer, Describe(*info->Regions)));
        Inner?.CopyImageToBuffer(commands, info);
    }

    public void CopyImage(VkCommandBuffer commands, VkCopyImageInfo2* info)
    {
        Assert.True(info->Next == null && info->RegionCount == 1);
        Calls.Add(new CopyImageCall(commands, info->SrcImage, info->SrcImageLayout, info->DstImage, info->DstImageLayout, Describe(*info->Regions)));
        Inner?.CopyImage(commands, info);
    }

    public void PipelineBarrier(VkCommandBuffer commands, VkDependencyInfo* dependency)
    {
        // Each count must match its pointer: null exactly when the count is 0.
        Assert.True((dependency->MemoryBarriers == null) == (dependency->MemoryBarrierCount == 0));
        Assert.True((dependency->BufferMemoryBarriers == null) == (dependency->BufferMemoryBarrierCount == 0));
        Assert.True((dependency->ImageMemoryBarriers == null) == (dependency->ImageMemoryBarrierCount == 0));
        Calls.Add(new BarrierCall(
            commands,
            dependency->DependencyFlags,
            dependency->Next == null,
            new ReadOnlySpan<VkMemoryBarrier2>(dependency->MemoryBarriers, dependency->MemoryBarrierCount).ToArray(),
            new ReadOnlySpan<VkBufferMemoryBarrier2>(dependency->BufferMemoryBarriers, dependency->BufferMemoryBarrierCount).ToArray(),
            new ReadOnlySpan<VkImageMemoryBarrier2>(dependency->ImageMemoryBarriers, dependency->ImageMemoryBarrierCount).ToArray()));
        Inner?.PipelineBarrier(commands, dependency);
    }

    public void WriteTimestamp(VkCommandBuffer commands, VkPipelineStageFlags2 stage, VkQueryPool pool, int query)
    {
        Calls.Add(new TimestampCall(commands, stage, pool, query));
        Inner?.WriteTimestamp(commands, stage, pool, query);
    }

    /// <summary>A buffer region's fields, its chain's emptiness included, in one line a row can compare.</summary>
    public static string Describe(VkBufferCopy2 r) => $"src={r.SrcOffset.Value} dst={r.DstOffset.Value} size={r.Size.Value} next={r.Next == null}";

    /// <summary>A buffer-image region's fields in one line.</summary>
    public static string Describe(VkBufferImageCopy2 r) =>
        $"buffer={r.BufferOffset.Value} row={r.BufferRowLength} height={r.BufferImageHeight} {Describe(r.ImageSubresource)} at={Describe(r.ImageOffset)} extent=({r.ImageExtent.Width},{r.ImageExtent.Height},{r.ImageExtent.Depth}) next={r.Next == null}";

    /// <summary>An image region's fields in one line.</summary>
    public static string Describe(VkImageCopy2 r) =>
        $"{Describe(r.SrcSubresource)} at={Describe(r.SrcOffset)} -> {Describe(r.DstSubresource)} at={Describe(r.DstOffset)} extent=({r.Extent.Width},{r.Extent.Height},{r.Extent.Depth}) next={r.Next == null}";

    private static string Describe(VkImageSubresourceLayers s) => $"{s.AspectMask} mip={s.MipLevel} layer={s.BaseArrayLayer} layers={s.LayerCount}";

    private static string Describe(VkOffset3D o) => $"({o.X},{o.Y},{o.Z})";

    /// <summary>A <c>vkCmdBeginRendering</c>: the info (its pointers valid only during the call) and copies of what they pointed to.</summary>
    public sealed record Begin(VkCommandBuffer Commands, VkRenderingInfo Info, VkRenderingAttachmentInfo[] Colors, VkRenderingAttachmentInfo? Depth, bool NullColors, bool NullStencil);

    public sealed record End(VkCommandBuffer Commands);

    public sealed record Viewport(VkCommandBuffer Commands, VkViewport Value);

    public sealed record Scissor(VkCommandBuffer Commands, VkRect2D Value);

    public sealed record Pipeline(VkCommandBuffer Commands, VkPipelineBindPoint BindPoint, VkPipeline Handle);

    public sealed record Set(VkCommandBuffer Commands, VkPipelineBindPoint BindPoint, VkPipelineLayout Layout, int Index, VkDescriptorSet Handle);

    public sealed record VertexBuffer(VkCommandBuffer Commands, int Slot, VkBuffer Buffer, ulong Offset);

    /// <summary>A <c>vkCmdBindIndexBuffer</c>, with the index type's numeric value.</summary>
    public sealed record IndexBuffer(VkCommandBuffer Commands, VkBuffer Buffer, ulong Offset, int Type);

    public sealed record DrawCall(VkCommandBuffer Commands, int VertexCount, int InstanceCount, int FirstVertex, int FirstInstance);

    public sealed record DrawIndexedCall(VkCommandBuffer Commands, int IndexCount, int InstanceCount, int FirstIndex, int VertexOffset, int FirstInstance);

    /// <summary>A <c>vkCmdPushConstants</c>, with a copy of the bytes it was given (as many as its size).</summary>
    public sealed record PushConstantsCall(VkCommandBuffer Commands, VkPipelineLayout Layout, VkShaderStageFlags Stages, int Offset, byte[] Bytes)
    {
        public bool Equals(PushConstantsCall? other) =>
            other is not null && (Commands, Layout, Stages, Offset).Equals((other.Commands, other.Layout, other.Stages, other.Offset)) && Bytes.AsSpan().SequenceEqual(other.Bytes);

        public override int GetHashCode() => HashCode.Combine(Commands, Layout, Stages, Offset, Bytes.Length);
    }

    public sealed record DispatchCall(VkCommandBuffer Commands, int GroupCountX, int GroupCountY, int GroupCountZ);

    /// <summary>A <c>vkCmdBeginDebugUtilsLabelEXT</c>: the name read up to its NUL, and whether the chain was empty.</summary>
    public sealed record BeginLabelCall(VkCommandBuffer Commands, string Name, bool NullNext);

    public sealed record EndLabelCall(VkCommandBuffer Commands);

    /// <summary>A <c>vkCmdCopyBuffer2</c> of one region, the region as <see cref="Describe(VkBufferCopy2)"/> gives it.</summary>
    public sealed record CopyBufferCall(VkCommandBuffer Commands, VkBuffer Source, VkBuffer Destination, string Region);

    public sealed record CopyBufferToImageCall(VkCommandBuffer Commands, VkBuffer Source, VkImage Destination, VkImageLayout Layout, string Region);

    public sealed record CopyImageToBufferCall(VkCommandBuffer Commands, VkImage Source, VkImageLayout Layout, VkBuffer Destination, string Region);

    /// <summary>A <c>vkCmdPipelineBarrier2</c>: the flags, whether the chain was empty, and copies of its three arrays.</summary>
    public sealed record BarrierCall(VkCommandBuffer Commands, VkDependencyFlags Flags, bool NullNext, VkMemoryBarrier2[] Memory, VkBufferMemoryBarrier2[] Buffers, VkImageMemoryBarrier2[] Images);

    /// <summary>A <c>vkCmdWriteTimestamp2</c>.</summary>
    public sealed record TimestampCall(VkCommandBuffer Commands, VkPipelineStageFlags2 Stage, VkQueryPool Pool, int Query);

    public sealed record CopyImageCall(VkCommandBuffer Commands, VkImage Source, VkImageLayout SourceLayout, VkImage Destination, VkImageLayout DestinationLayout, string Region);
}
