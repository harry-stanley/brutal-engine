using System;
using Brutal;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records a frame plan's command stream into a command buffer (docs/design/graphics-vulkan.md section 10, "Barriers and
/// layouts", its "Render passes" bullet, and section 13, rule 3): it reads the records in order with
/// <see cref="CommandReader"/> and hands each kind to <see cref="PassRecorder"/>, <see cref="DrawRecorder"/> or
/// <see cref="CopyRecorder"/>, which make the <c>vkCmd*</c> calls through the device's raw function table.
/// </summary>
/// <remarks>
/// <para>
/// The kinds recorded here are <see cref="CommandKind.BeginRenderPass"/>, <see cref="CommandKind.EndRenderPass"/>,
/// <see cref="CommandKind.SetPipeline"/>, <see cref="CommandKind.SetBindGroup"/>, <see cref="CommandKind.SetVertexBuffer"/>,
/// <see cref="CommandKind.SetIndexBuffer"/>, <see cref="CommandKind.SetViewport"/>, <see cref="CommandKind.SetScissor"/>,
/// <see cref="CommandKind.Draw"/> and <see cref="CommandKind.DrawIndexed"/>, and through <see cref="ComputeRecorder"/>
/// <see cref="CommandKind.BeginComputePass"/>, <see cref="CommandKind.EndComputePass"/>,
/// <see cref="CommandKind.PushConstants"/> and <see cref="CommandKind.Dispatch"/>, and through
/// <see cref="DebugGroupRecorder"/> <see cref="CommandKind.PushDebugGroup"/> and <see cref="CommandKind.PopDebugGroup"/>,
/// with the passes' labels, and through <see cref="CopyRecorder"/> <see cref="CommandKind.CopyBufferToBuffer"/>,
/// <see cref="CommandKind.CopyBufferToTexture"/>, <see cref="CommandKind.CopyTextureToBuffer"/> and
/// <see cref="CommandKind.CopyTextureToTexture"/>, and through <see cref="BarrierRecorder"/> <see cref="CommandKind.Barrier"/>
/// and through <see cref="SwapchainClear"/> <see cref="CommandKind.ClearSwapchainImage"/>: every kind the reader accepts.
/// A kind added later without a case here stops the recording with the <see cref="ErrorKind.Native"/> error
/// <see cref="UnhandledKind"/>, so a frame is never recorded with a command silently left out. The bound pipeline's
/// layout and bind point, the open compute pass and the open debug groups last for the
/// call: each call starts with none. Labels are recorded when <see cref="Labels"/> is on: for a device, when it enabled
/// <c>VK_EXT_debug_utils</c> (<see cref="LabelsEnabled"/>). With a query pool given, a pass whose begin or end record
/// carries a timestamp query index (0 or more) gets <c>vkCmdWriteTimestamp2</c> (docs/design/graphics-vulkan.md section
/// 11, "Writes") outside its rendering scope and labels: at <c>TOP_OF_PIPE</c> into its begin index before the pass's
/// begin record is recorded, and at <c>BOTTOM_OF_PIPE</c> into its end index once its end record is; without a pool,
/// or with an index of -1, nothing is written. <see cref="WroteHostReadback"/> tells the caller whether the
/// call recorded a copy to a <see cref="BackendMemory.HostReadback"/> buffer; when it did, a successful call ends with the
/// host-read barrier (<see cref="BarrierRecorder.HostRead"/>, docs/design/graphics-vulkan.md section 5, "Host visibility
/// for readback") as its last command, and a call without one records none.
/// </para>
/// <para>
/// The frame's acquired swapchain images come resolved, as <see cref="AcquiredImage"/>s in the order of
/// <see cref="FramePlan.Acquired"/>: a clear names one by position, and a barrier on one of their images gets the
/// acquired-image stage rules (<see cref="BarrierRecorder"/>).
/// </para>
/// <para>
/// A failure stops the recording at the failing record: the records before it are recorded, the failing one and every
/// later one aren't (a failing begin record keeps its start timestamp, written before the record's checks), and the
/// command buffer is left recording, for the caller to report the error and reset it; a frame
/// that ends with a debug group open fails after its last record (<see cref="DebugGroupRecorder.Finish"/>). A
/// malformed stream throws from <see cref="CommandReader.MoveNext"/>, as the reader documents. The recorder adds no checks
/// beyond the ones <see cref="PassRecorder"/>, <see cref="DrawRecorder"/>, <see cref="ComputeRecorder"/> and
/// <see cref="DebugGroupRecorder"/>, <see cref="CopyRecorder"/>, <see cref="BarrierRecorder"/> and <see cref="SwapchainClear"/>
/// name: values the front end encoded are recorded as given.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Record"/> allocates no managed memory, on success and on
/// failure, except to throw.
/// </para>
/// </remarks>
internal sealed class FrameRecorder
{
    /// <summary>The message for a record of a kind this recorder doesn't record.</summary>
    internal const string UnhandledKind = "the command stream has a kind the frame recorder doesn't record";

    private readonly INative _native;
    private bool _wroteHostReadback;
    private VkQueryPool _timestamps;

    /// <summary>Creates the recorder of a live device.</summary>
    /// <param name="core">The device; it outlives the recorder.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public FrameRecorder(VulkanDeviceCore core)
        : this(new NativeCommands((core ?? throw new ArgumentNullException(nameof(core))).Device), LabelsEnabled(core))
    {
    }

    /// <summary>Creates a recorder over a given native seam, so tests can observe the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <param name="labels">Whether debug groups and pass labels are recorded as labels.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> is <see langword="null"/>.</exception>
    internal FrameRecorder(INative native, bool labels = false)
    {
        _native = native ?? throw new ArgumentNullException(nameof(native));
        Labels = labels;
    }

    /// <summary>Gets whether debug groups and pass labels are recorded as labels (<see cref="DebugGroupRecorder"/>).</summary>
    public bool Labels { get; }

    /// <summary>
    /// Gets whether the last <see cref="Record"/> call recorded a copy to a <see cref="BackendMemory.HostReadback"/>
    /// buffer: false before the first call; each call clears it first, and a failed call keeps what the copies recorded
    /// before the failure set.
    /// </summary>
    public bool WroteHostReadback => _wroteHostReadback;

    /// <summary>Returns whether a device records labels.</summary>
    /// <param name="core">The live device.</param>
    /// <returns>Whether the device can name objects and its function table holds both label commands.</returns>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    internal static unsafe bool LabelsEnabled(VulkanDeviceCore core)
    {
        // The table loads extension commands through vkGetDeviceProcAddr, which leaves them null when the extension isn't
        // enabled; both are checked too, so a loader that left one null can never be called.
        Device device = core.Device;
        return core.Naming.Enabled && device.PInvoke.vkCmdBeginDebugUtilsLabelEXT.Invoke != null && device.PInvoke.vkCmdEndDebugUtilsLabelEXT.Invoke != null;
    }

    /// <summary>Records a plan's command stream, as the remarks give it.</summary>
    /// <param name="commands">A command buffer of the device, recording.</param>
    /// <param name="plan">The plan; its <see cref="FramePlan.Commands"/> are read, and the length of its <see cref="FramePlan.Acquired"/>.</param>
    /// <param name="context">The device's tables the stream's ids resolve in.</param>
    /// <param name="acquired">
    /// The plan's acquired images resolved, one per <see cref="FramePlan.Acquired"/> entry in the same order: empty when
    /// the frame acquired none. Read during the call only.
    /// </param>
    /// <param name="timestamps">
    /// The slot's timestamp query pool, reset in the prologue for every index the plan uses; <c>default</c> for none, when
    /// the device has no timestamp queries.
    /// </param>
    /// <returns>Success once every record is recorded, or the first failure's error.</returns>
    /// <exception cref="ArgumentException">
    /// <paramref name="acquired"/> doesn't have one entry per acquired image; thrown before anything is recorded or the
    /// flag changes.
    /// </exception>
    /// <exception cref="InvalidOperationException">The stream is malformed (<see cref="CommandReader.MoveNext"/>).</exception>
    /// <exception cref="StaleHandleException">
    /// A pass's attachment view names a texture handle the front end's handle table has no entry for, or labels are on and
    /// a group's or a pass's label was never interned (front-end bugs).
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A push record's stages have a bit that isn't a <see cref="ShaderStages"/> member, a copy record's aspect isn't a
    /// <see cref="TextureAspect"/> member, or a transition's state or stages aren't members (front-end bugs).
    /// </exception>
    public Result Record(VkCommandBuffer commands, in FramePlan plan, in RecorderContext context, ReadOnlySpan<AcquiredImage> acquired = default, VkQueryPool timestamps = default)
    {
        if (acquired.Length != plan.Acquired.Length)
        {
            throw new ArgumentException("Needs one resolved image per acquired image of the plan.", nameof(acquired));
        }

        _wroteHostReadback = false;
        _timestamps = timestamps;
        CommandReader reader = new(plan.Commands);
        DrawRecorder draws = new(_native, commands);
        ComputeRecorder compute = new(_native, commands);
        DebugGroupRecorder groups = new(_native, commands, Labels);
        while (reader.MoveNext())
        {
            Result recorded = reader.Kind switch
            {
                CommandKind.BeginRenderPass => BeginRenderPass(commands, reader.Payload<BeginRenderPassCommand>(), reader.Trailing<AttachmentCommand>(), context, ref groups),
                CommandKind.EndRenderPass => Ended(commands, PassRecorder.End(_native, commands, ref groups), reader.Payload<EndPassCommand>()),
                CommandKind.BeginComputePass => BeginComputePass(commands, ref compute, ref groups, reader.Payload<BeginComputePassCommand>(), context),
                CommandKind.EndComputePass => Ended(commands, EndComputePass(ref compute, ref groups), reader.Payload<EndPassCommand>()),
                CommandKind.SetPipeline => SetPipeline(ref draws, ref compute, reader.Payload<SetPipelineCommand>(), context),
                CommandKind.SetBindGroup => draws.SetBindGroup(reader.Payload<SetBindGroupCommand>(), context),
                CommandKind.SetVertexBuffer => draws.SetVertexBuffer(reader.Payload<SetVertexBufferCommand>(), context),
                CommandKind.SetIndexBuffer => draws.SetIndexBuffer(reader.Payload<SetIndexBufferCommand>(), context),
                CommandKind.SetViewport => draws.SetViewport(reader.Payload<SetViewportCommand>()),
                CommandKind.SetScissor => draws.SetScissor(reader.Payload<SetScissorCommand>()),
                CommandKind.Draw => draws.Draw(reader.Payload<DrawCommand>()),
                CommandKind.DrawIndexed => draws.DrawIndexed(reader.Payload<DrawIndexedCommand>()),
                CommandKind.PushConstants => compute.PushConstants(reader.Payload<PushConstantsCommand>(), reader.Trailing<byte>()),
                CommandKind.Dispatch => compute.Dispatch(reader.Payload<DispatchCommand>()),
                CommandKind.PushDebugGroup => groups.Push(reader.Payload<DebugGroupCommand>(), context),
                CommandKind.PopDebugGroup => groups.Pop(),
                CommandKind.CopyBufferToBuffer => CopyRecorder.BufferToBuffer(_native, commands, reader.Payload<CopyBufferToBufferCommand>(), context, ref _wroteHostReadback),
                CommandKind.CopyBufferToTexture => CopyRecorder.BufferToTexture(_native, commands, reader.Payload<CopyBufferTextureCommand>(), context),
                CommandKind.CopyTextureToBuffer => CopyRecorder.TextureToBuffer(_native, commands, reader.Payload<CopyBufferTextureCommand>(), context, ref _wroteHostReadback),
                CommandKind.CopyTextureToTexture => CopyRecorder.TextureToTexture(_native, commands, reader.Payload<CopyTextureToTextureCommand>(), context),
                CommandKind.Barrier => BarrierRecorder.Record(_native, commands, reader.Payload<BarrierCommand>(), reader.Trailing<ResourceTransition>(), context, acquired),
                CommandKind.ClearSwapchainImage => SwapchainClear.Record(_native, commands, reader.Payload<ClearSwapchainImageCommand>(), acquired),
                _ => new EngineError(ErrorKind.Native, UnhandledKind),
            };
            if (recorded.IsFailure)
            {
                return recorded;
            }
        }

        Result finished = groups.Finish();
        if (finished.IsSuccess && _wroteHostReadback)
        {
            BarrierRecorder.HostRead(_native, commands);
        }

        return finished;
    }

    private Result BeginRenderPass(VkCommandBuffer commands, in BeginRenderPassCommand command, ReadOnlySpan<AttachmentCommand> attachments, in RecorderContext context, ref DebugGroupRecorder groups)
    {
        WriteTimestamp(commands, command.TimestampQueryIndex, VkPipelineStageFlags2.TopOfPipeBit);
        return PassRecorder.Begin(_native, commands, command, attachments, context, ref groups);
    }

    private Result BeginComputePass(VkCommandBuffer commands, ref ComputeRecorder compute, ref DebugGroupRecorder groups, in BeginComputePassCommand command, in RecorderContext context)
    {
        WriteTimestamp(commands, command.TimestampQueryIndex, VkPipelineStageFlags2.TopOfPipeBit);
        groups.BeginPass(command.Label, context);
        return compute.BeginPass();
    }

    // A pass's end timestamp, written only once its end record was recorded.
    private Result Ended(VkCommandBuffer commands, Result ended, in EndPassCommand command)
    {
        if (ended.IsSuccess)
        {
            WriteTimestamp(commands, command.TimestampQueryIndex, VkPipelineStageFlags2.BottomOfPipeBit);
        }

        return ended;
    }

    private void WriteTimestamp(VkCommandBuffer commands, int query, VkPipelineStageFlags2 stage)
    {
        if (query >= 0 && !_timestamps.IsNull())
        {
            _native.WriteTimestamp(commands, stage, _timestamps, query);
        }
    }

    // Both checks come before the pass's end label.
    private static Result EndComputePass(ref ComputeRecorder compute, ref DebugGroupRecorder groups)
    {
        Result ended = groups.CheckPassEnd();
        if (ended.IsSuccess)
        {
            ended = compute.EndPass();
        }

        if (ended.IsSuccess)
        {
            groups.EndPass();
        }

        return ended;
    }

    // A pipeline record binds through the draw recorder, which keeps the state of binds and draws; the compute recorder
    // then keeps the layout pushes use and whether a dispatch has a compute pipeline.
    private static Result SetPipeline(ref DrawRecorder draws, ref ComputeRecorder compute, in SetPipelineCommand command, in RecorderContext context)
    {
        Result bound = draws.SetPipeline(command, context);
        if (bound.IsSuccess)
        {
            compute.OnPipeline(command, context);
        }

        return bound;
    }

    /// <summary>An acquired swapchain image, resolved from its <see cref="SwapchainImageUse"/> by the device.</summary>
    /// <param name="Image">The image, as the swapchain's texture entry holds it.</param>
    /// <param name="View">The image's view, a clear's attachment.</param>
    /// <param name="Extent">The swapchain's extent, a clear's render area.</param>
    /// <remarks>Immutable. No member allocates, except <c>ToString</c>.</remarks>
    internal readonly record struct AcquiredImage(VkImage Image, VkImageView View, VkExtent2D Extent);

    /// <summary>Makes the native calls, so tests can observe them. Each takes the command buffer it records into.</summary>
    internal unsafe interface INative
    {
        /// <summary>Calls <c>vkCmdBeginRendering</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="info">The pass, with its attachments; valid during the call only.</param>
        public void BeginRendering(VkCommandBuffer commands, VkRenderingInfo* info);

        /// <summary>Calls <c>vkCmdEndRendering</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        public void EndRendering(VkCommandBuffer commands);

        /// <summary>Calls <c>vkCmdSetViewport</c> for viewport 0.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="viewport">The viewport; valid during the call only.</param>
        public void SetViewport(VkCommandBuffer commands, VkViewport* viewport);

        /// <summary>Calls <c>vkCmdSetScissor</c> for scissor 0.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="scissor">The scissor rectangle; valid during the call only.</param>
        public void SetScissor(VkCommandBuffer commands, VkRect2D* scissor);

        /// <summary>Calls <c>vkCmdBindPipeline</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="bindPoint">The bind point.</param>
        /// <param name="pipeline">The pipeline.</param>
        public void BindPipeline(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipeline pipeline);

        /// <summary>Calls <c>vkCmdBindDescriptorSets</c> for one set with no dynamic offsets.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="bindPoint">The bind point.</param>
        /// <param name="layout">The layout of the pipeline bound there.</param>
        /// <param name="index">The set's index in the layout.</param>
        /// <param name="set">The set; valid during the call only.</param>
        public void BindDescriptorSet(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipelineLayout layout, int index, VkDescriptorSet* set);

        /// <summary>Calls <c>vkCmdBindVertexBuffers</c> for one binding.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="slot">The binding.</param>
        /// <param name="buffer">The buffer; valid during the call only.</param>
        /// <param name="offset">The byte offset; valid during the call only.</param>
        public void BindVertexBuffer(VkCommandBuffer commands, int slot, VkBuffer* buffer, ByteSize64* offset);

        /// <summary>Calls <c>vkCmdBindIndexBuffer</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="buffer">The buffer.</param>
        /// <param name="offset">The byte offset.</param>
        /// <param name="type">The index type.</param>
        public void BindIndexBuffer(VkCommandBuffer commands, VkBuffer buffer, ByteSize64 offset, VkIndexType type);

        /// <summary>Calls <c>vkCmdDraw</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="vertexCount">The vertices.</param>
        /// <param name="instanceCount">The instances.</param>
        /// <param name="firstVertex">The first vertex.</param>
        /// <param name="firstInstance">The first instance.</param>
        public void Draw(VkCommandBuffer commands, int vertexCount, int instanceCount, int firstVertex, int firstInstance);

        /// <summary>Calls <c>vkCmdDrawIndexed</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="indexCount">The indices.</param>
        /// <param name="instanceCount">The instances.</param>
        /// <param name="firstIndex">The first index.</param>
        /// <param name="vertexOffset">The value added to each index.</param>
        /// <param name="firstInstance">The first instance.</param>
        public void DrawIndexed(VkCommandBuffer commands, int indexCount, int instanceCount, int firstIndex, int vertexOffset, int firstInstance);

        /// <summary>Calls <c>vkCmdPushConstants</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="layout">The layout of the last pipeline bound.</param>
        /// <param name="stages">The stages the bytes are for.</param>
        /// <param name="offset">The byte offset in the push-constant block.</param>
        /// <param name="size">The number of bytes; at least 1.</param>
        /// <param name="values">The bytes, <paramref name="size"/> of them; valid during the call only.</param>
        public void PushConstants(VkCommandBuffer commands, VkPipelineLayout layout, VkShaderStageFlags stages, int offset, int size, byte* values);

        /// <summary>Calls <c>vkCmdDispatch</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="groupCountX">The workgroups along x.</param>
        /// <param name="groupCountY">The workgroups along y.</param>
        /// <param name="groupCountZ">The workgroups along z.</param>
        public void Dispatch(VkCommandBuffer commands, int groupCountX, int groupCountY, int groupCountZ);

        /// <summary>Calls <c>vkCmdBeginDebugUtilsLabelEXT</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="label">The label, with its NUL-terminated name; valid during the call only.</param>
        public void BeginLabel(VkCommandBuffer commands, VkDebugUtilsLabelEXT* label);

        /// <summary>Calls <c>vkCmdEndDebugUtilsLabelEXT</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        public void EndLabel(VkCommandBuffer commands);

        /// <summary>Calls <c>vkCmdCopyBuffer2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="info">The copy, with its one region; valid during the call only.</param>
        public void CopyBuffer(VkCommandBuffer commands, VkCopyBufferInfo2* info);

        /// <summary>Calls <c>vkCmdCopyBufferToImage2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="info">The copy, with its one region; valid during the call only.</param>
        public void CopyBufferToImage(VkCommandBuffer commands, VkCopyBufferToImageInfo2* info);

        /// <summary>Calls <c>vkCmdCopyImageToBuffer2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="info">The copy, with its one region; valid during the call only.</param>
        public void CopyImageToBuffer(VkCommandBuffer commands, VkCopyImageToBufferInfo2* info);

        /// <summary>Calls <c>vkCmdCopyImage2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="info">The copy, with its one region; valid during the call only.</param>
        public void CopyImage(VkCommandBuffer commands, VkCopyImageInfo2* info);

        /// <summary>Calls <c>vkCmdPipelineBarrier2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="dependency">The barriers, with their arrays; valid during the call only.</param>
        public void PipelineBarrier(VkCommandBuffer commands, VkDependencyInfo* dependency);

        /// <summary>Calls <c>vkCmdWriteTimestamp2</c>.</summary>
        /// <param name="commands">The command buffer.</param>
        /// <param name="stage">The stage the timestamp is written at.</param>
        /// <param name="pool">The timestamp query pool.</param>
        /// <param name="query">The query, reset in this command buffer and inside the pool.</param>
        public void WriteTimestamp(VkCommandBuffer commands, VkPipelineStageFlags2 stage, VkQueryPool pool, int query);
    }

    /// <summary>The real calls, through the device's raw function table (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs</c>).</summary>
    /// <param name="device">The live device.</param>
    /// <remarks>
    /// Sound: every member passes the caller's pointers straight to the driver, as the <see cref="INative"/> contract gives
    /// them: each points to one structure (with the arrays it points to) that the caller keeps valid for the whole call,
    /// and each count passed is 1 (no dynamic offsets, so that pointer is null), so the driver reads exactly one element of each. The commands copy what they read; no pointer is
    /// kept after the call returns. The push-constant bytes are the <c>size</c> bytes the caller keeps valid for the call.
    /// Each copy info's region count is 1 and its region pointer points to that one region, so the driver reads one region.
    /// A dependency info's three counts are the numbers of elements its three array pointers point to (null with a count of
    /// 0), so the driver reads exactly those barriers.
    /// </remarks>
    internal sealed unsafe class NativeCommands(Device device) : INative
    {
        /// <inheritdoc/>
        public void BeginRendering(VkCommandBuffer commands, VkRenderingInfo* info) => device.PInvoke.vkCmdBeginRendering.Invoke(commands, info);

        /// <inheritdoc/>
        public void EndRendering(VkCommandBuffer commands) => device.PInvoke.vkCmdEndRendering.Invoke(commands);

        /// <inheritdoc/>
        public void SetViewport(VkCommandBuffer commands, VkViewport* viewport) => device.PInvoke.vkCmdSetViewport.Invoke(commands, 0, 1, viewport);

        /// <inheritdoc/>
        public void SetScissor(VkCommandBuffer commands, VkRect2D* scissor) => device.PInvoke.vkCmdSetScissor.Invoke(commands, 0, 1, scissor);

        /// <inheritdoc/>
        public void BindPipeline(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipeline pipeline) => device.PInvoke.vkCmdBindPipeline.Invoke(commands, bindPoint, pipeline);

        /// <inheritdoc/>
        public void BindDescriptorSet(VkCommandBuffer commands, VkPipelineBindPoint bindPoint, VkPipelineLayout layout, int index, VkDescriptorSet* set) =>
            device.PInvoke.vkCmdBindDescriptorSets.Invoke(commands, bindPoint, layout, index, 1, set, 0, null);

        /// <inheritdoc/>
        public void BindVertexBuffer(VkCommandBuffer commands, int slot, VkBuffer* buffer, ByteSize64* offset) => device.PInvoke.vkCmdBindVertexBuffers.Invoke(commands, slot, 1, buffer, offset);

        /// <inheritdoc/>
        public void BindIndexBuffer(VkCommandBuffer commands, VkBuffer buffer, ByteSize64 offset, VkIndexType type) => device.PInvoke.vkCmdBindIndexBuffer.Invoke(commands, buffer, offset, type);

        /// <inheritdoc/>
        public void Draw(VkCommandBuffer commands, int vertexCount, int instanceCount, int firstVertex, int firstInstance) =>
            device.PInvoke.vkCmdDraw.Invoke(commands, vertexCount, instanceCount, firstVertex, firstInstance);

        /// <inheritdoc/>
        public void DrawIndexed(VkCommandBuffer commands, int indexCount, int instanceCount, int firstIndex, int vertexOffset, int firstInstance) =>
            device.PInvoke.vkCmdDrawIndexed.Invoke(commands, indexCount, instanceCount, firstIndex, vertexOffset, firstInstance);

        /// <inheritdoc/>
        public void PushConstants(VkCommandBuffer commands, VkPipelineLayout layout, VkShaderStageFlags stages, int offset, int size, byte* values) =>
            device.PInvoke.vkCmdPushConstants.Invoke(commands, layout, stages, offset, size, values);

        /// <inheritdoc/>
        public void Dispatch(VkCommandBuffer commands, int groupCountX, int groupCountY, int groupCountZ) =>
            device.PInvoke.vkCmdDispatch.Invoke(commands, groupCountX, groupCountY, groupCountZ);

        /// <inheritdoc/>
        public void BeginLabel(VkCommandBuffer commands, VkDebugUtilsLabelEXT* label) => device.PInvoke.vkCmdBeginDebugUtilsLabelEXT.Invoke(commands, label);

        /// <inheritdoc/>
        public void EndLabel(VkCommandBuffer commands) => device.PInvoke.vkCmdEndDebugUtilsLabelEXT.Invoke(commands);

        /// <inheritdoc/>
        public void CopyBuffer(VkCommandBuffer commands, VkCopyBufferInfo2* info) => device.PInvoke.vkCmdCopyBuffer2.Invoke(commands, info);

        /// <inheritdoc/>
        public void CopyBufferToImage(VkCommandBuffer commands, VkCopyBufferToImageInfo2* info) => device.PInvoke.vkCmdCopyBufferToImage2.Invoke(commands, info);

        /// <inheritdoc/>
        public void CopyImageToBuffer(VkCommandBuffer commands, VkCopyImageToBufferInfo2* info) => device.PInvoke.vkCmdCopyImageToBuffer2.Invoke(commands, info);

        /// <inheritdoc/>
        public void CopyImage(VkCommandBuffer commands, VkCopyImageInfo2* info) => device.PInvoke.vkCmdCopyImage2.Invoke(commands, info);

        /// <inheritdoc/>
        public void PipelineBarrier(VkCommandBuffer commands, VkDependencyInfo* dependency) => device.PInvoke.vkCmdPipelineBarrier2.Invoke(commands, dependency);

        /// <inheritdoc/>
        public void WriteTimestamp(VkCommandBuffer commands, VkPipelineStageFlags2 stage, VkQueryPool pool, int query) =>
            device.PInvoke.vkCmdWriteTimestamp2.Invoke(commands, stage, pool, query);
    }
}
