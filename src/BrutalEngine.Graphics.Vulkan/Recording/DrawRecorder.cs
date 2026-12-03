using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Descriptors;
using BrutalEngine.Graphics.Vulkan.Pipelines;
using BrutalEngine.Graphics.Vulkan.Resources;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records the state and draw records of a frame's command stream (docs/design/graphics-vulkan.md section 10, and section
/// 13, rule 3): pipeline and bind group binds, vertex and index buffers, viewports, scissors and draws, one raw
/// <c>vkCmd*</c> call each (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs</c>: <c>vkCmdBindPipeline</c> at 123,
/// <c>vkCmdBindDescriptorSets</c> 124, <c>vkCmdSetViewport</c> and <c>vkCmdSetScissor</c> 138-139,
/// <c>vkCmdBindIndexBuffer</c> 147, <c>vkCmdBindVertexBuffers</c> 148, <c>vkCmdDraw</c> and <c>vkCmdDrawIndexed</c>
/// 149-150).
/// </summary>
/// <remarks>
/// <para>
/// <b>Binds.</b> A pipeline record looks its id up in the compute or the graphics pipeline table, as
/// <see cref="SetPipelineCommand.IsCompute"/> says, binds it at that bind point, and keeps its layout and bind point: a
/// bind group record binds its group's set at its index on the last pipeline's layout and bind point. Each id is one
/// lookup in its table (<see cref="RecorderContext"/>). An id that isn't live in its table is an
/// <see cref="ErrorKind.Native"/> error with no call (<see cref="StalePipeline"/>, <see cref="StaleBindGroup"/>,
/// <see cref="StaleBuffer"/>), and so is a bind group record before any pipeline record (<see cref="NoPipeline"/>).
/// </para>
/// <para>
/// <b>Draws.</b> A draw or indexed draw record before any pipeline record in the call is the same
/// <see cref="NoPipeline"/> error, with no call. The front end's encoder already rejects a draw without a pipeline when
/// it encodes the command (graphics note section 9); this is the backend's own guard, because drivers crash on a draw
/// with no pipeline bound instead of reporting it.
/// </para>
/// <para>
/// <b>Values.</b> Everything else is recorded as given, with no checks of the backend's own: buffer offsets, slots, group
/// indices and draw arguments as encoded (Vulkan requires, among others, an index buffer offset that is a multiple of the
/// index size), the index format by value (<see cref="IndexFormat"/>'s members have <c>VkIndexType</c>'s values), the
/// viewport through <see cref="ViewportMapping"/> (flipped) and the scissor unchanged.
/// </para>
/// <para>
/// A value on the stack of one <see cref="FrameRecorder.Record"/> call, which owns its bind state; the device's owner
/// thread uses it. No member allocates managed memory, on success and on failure.
/// </para>
/// </remarks>
internal unsafe struct DrawRecorder
{
    /// <summary>The message for a pipeline record whose id isn't live in the table its kind names.</summary>
    internal const string StalePipeline = "pipeline record names no live pipeline of its kind on this device";

    /// <summary>The message for a bind group record whose id isn't live.</summary>
    internal const string StaleBindGroup = "bind group record names no live bind group of this device";

    /// <summary>The message for a vertex or index buffer record whose id isn't live.</summary>
    internal const string StaleBuffer = "buffer record names no live buffer of this device";

    /// <summary>The message for a bind group or draw record with no pipeline bound before it.</summary>
    internal const string NoPipeline = "bind group or draw record comes before any pipeline record";

    private readonly FrameRecorder.INative _native;
    private readonly VkCommandBuffer _commands;
    private VkPipelineLayout _layout;
    private VkPipelineBindPoint _bindPoint;
    private bool _hasPipeline;

    /// <summary>Starts with no pipeline bound.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="commands">The command buffer, recording.</param>
    public DrawRecorder(FrameRecorder.INative native, VkCommandBuffer commands)
    {
        _native = native;
        _commands = commands;
    }

    /// <summary>Binds a pipeline and keeps its layout and bind point.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="StalePipeline"/> with no call.</returns>
    public Result SetPipeline(in SetPipelineCommand command, in RecorderContext context)
    {
        ObjectTable<PipelineCache.Entry> table = command.IsCompute ? context.ComputePipelines : context.GraphicsPipelines;
        if (!table.TryGet(command.Pipeline, out PipelineCache.Entry pipeline))
        {
            return new EngineError(ErrorKind.Native, StalePipeline);
        }

        VkPipelineBindPoint bindPoint = command.IsCompute ? VkPipelineBindPoint.Compute : VkPipelineBindPoint.Graphics;
        _native.BindPipeline(_commands, bindPoint, pipeline.Pipeline);
        _layout = pipeline.Layout;
        _bindPoint = bindPoint;
        _hasPipeline = true;
        return Result.Success;
    }

    /// <summary>Binds a bind group's set at its index, on the last pipeline's layout and bind point.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="NoPipeline"/> or <see cref="StaleBindGroup"/> with no call.</returns>
    public readonly Result SetBindGroup(in SetBindGroupCommand command, in RecorderContext context)
    {
        if (!_hasPipeline)
        {
            return new EngineError(ErrorKind.Native, NoPipeline);
        }

        if (!context.BindGroups.TryGet(command.BindGroup, out PersistentPools.PooledSet group))
        {
            return new EngineError(ErrorKind.Native, StaleBindGroup);
        }

        VkDescriptorSet set = group.Set;

        // Sound: the set is a local of this frame.
        _native.BindDescriptorSet(_commands, _bindPoint, _layout, command.Index, &set);
        return Result.Success;
    }

    /// <summary>Binds a vertex buffer at its slot and offset.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="StaleBuffer"/> with no call.</returns>
    public readonly Result SetVertexBuffer(in SetVertexBufferCommand command, in RecorderContext context)
    {
        if (!context.Buffers.TryGet(command.Buffer, out BufferFactory.Entry buffer))
        {
            return new EngineError(ErrorKind.Native, StaleBuffer);
        }

        VkBuffer handle = buffer.Buffer;
        ByteSize64 offset = new((ulong)command.Offset);

        // Sound: the buffer and the offset are locals of this frame.
        _native.BindVertexBuffer(_commands, command.Slot, &handle, &offset);
        return Result.Success;
    }

    /// <summary>Binds the index buffer at its offset, with its index format.</summary>
    /// <param name="command">The record's payload.</param>
    /// <param name="context">The device's tables.</param>
    /// <returns>Success after the call, or <see cref="StaleBuffer"/> with no call.</returns>
    public readonly Result SetIndexBuffer(in SetIndexBufferCommand command, in RecorderContext context)
    {
        if (!context.Buffers.TryGet(command.Buffer, out BufferFactory.Entry buffer))
        {
            return new EngineError(ErrorKind.Native, StaleBuffer);
        }

        _native.BindIndexBuffer(_commands, buffer.Buffer, new ByteSize64((ulong)command.Offset), (VkIndexType)command.Format);
        return Result.Success;
    }

    /// <summary>Sets the viewport, flipped (<see cref="ViewportMapping"/>).</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>Success after the call.</returns>
    public readonly Result SetViewport(in SetViewportCommand command)
    {
        VkViewport viewport = ViewportMapping.ToVk(command.Viewport);

        // Sound: the viewport is a local of this frame.
        _native.SetViewport(_commands, &viewport);
        return Result.Success;
    }

    /// <summary>Sets the scissor rectangle, unchanged.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>Success after the call.</returns>
    public readonly Result SetScissor(in SetScissorCommand command)
    {
        VkRect2D scissor = ViewportMapping.ToVk(command.Scissor);

        // Sound: the rectangle is a local of this frame.
        _native.SetScissor(_commands, &scissor);
        return Result.Success;
    }

    /// <summary>Records a non-indexed draw.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>Success after the call, or <see cref="NoPipeline"/> with no call.</returns>
    public readonly Result Draw(in DrawCommand command)
    {
        if (!_hasPipeline)
        {
            return new EngineError(ErrorKind.Native, NoPipeline);
        }

        DrawArguments a = command.Arguments;
        _native.Draw(_commands, a.VertexCount, a.InstanceCount, a.FirstVertex, a.FirstInstance);
        return Result.Success;
    }

    /// <summary>Records an indexed draw.</summary>
    /// <param name="command">The record's payload.</param>
    /// <returns>Success after the call, or <see cref="NoPipeline"/> with no call.</returns>
    public readonly Result DrawIndexed(in DrawIndexedCommand command)
    {
        if (!_hasPipeline)
        {
            return new EngineError(ErrorKind.Native, NoPipeline);
        }

        DrawIndexedArguments a = command.Arguments;
        _native.DrawIndexed(_commands, a.IndexCount, a.InstanceCount, a.FirstIndex, a.BaseVertex, a.FirstInstance);
        return Result.Success;
    }
}
