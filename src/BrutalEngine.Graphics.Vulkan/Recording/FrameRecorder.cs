using System;
using Brutal.VulkanApi;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan.Devices;

namespace BrutalEngine.Graphics.Vulkan.Recording;

/// <summary>
/// Records a frame plan's command stream into a command buffer (docs/design/graphics-vulkan.md section 10, "Render
/// passes", and section 13, rule 3): it reads the records in order with <see cref="CommandReader"/> and hands each kind to
/// <see cref="PassRecorder"/>, which makes the <c>vkCmd*</c> calls through the device's raw
/// function table.
/// </summary>
/// <remarks>
/// <para>
/// The kinds recorded here are <see cref="CommandKind.BeginRenderPass"/> and <see cref="CommandKind.EndRenderPass"/>.
/// Every other kind stops the recording with the <see cref="ErrorKind.Native"/> error <see cref="UnhandledKind"/>, so a
/// frame is never recorded with a command silently left out.
/// </para>
/// <para>
/// A failure stops the recording at the failing record: the records before it are recorded, the failing one and every
/// later one aren't, and the command buffer is left recording, for the caller to report the error and reset it. A
/// malformed stream throws from <see cref="CommandReader.MoveNext"/>, as the reader documents. The recorder adds no checks
/// beyond the ones <see cref="PassRecorder"/> names: values the front end encoded are recorded as given.
/// </para>
/// <para>
/// Not thread-safe: the device's owner thread uses it. <see cref="Record"/> allocates no managed memory, on success and on
/// failure.
/// </para>
/// </remarks>
internal sealed class FrameRecorder
{
    /// <summary>The message for a record of a kind this recorder doesn't record.</summary>
    internal const string UnhandledKind = "the command stream has a kind the frame recorder doesn't record";

    private readonly INative _native;

    /// <summary>Creates the recorder of a live device.</summary>
    /// <param name="core">The device; it outlives the recorder.</param>
    /// <exception cref="ArgumentNullException"><paramref name="core"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException"><paramref name="core"/> is disposed.</exception>
    public FrameRecorder(VulkanDeviceCore core)
        : this(new NativeCommands((core ?? throw new ArgumentNullException(nameof(core))).Device))
    {
    }

    /// <summary>Creates a recorder over a given native seam, so tests can observe the calls.</summary>
    /// <param name="native">Makes the native calls.</param>
    /// <exception cref="ArgumentNullException"><paramref name="native"/> is <see langword="null"/>.</exception>
    internal FrameRecorder(INative native) => _native = native ?? throw new ArgumentNullException(nameof(native));

    /// <summary>Records a plan's command stream, as the remarks give it.</summary>
    /// <param name="commands">A command buffer of the device, recording.</param>
    /// <param name="plan">The plan; only its <see cref="FramePlan.Commands"/> are read.</param>
    /// <param name="context">The device's tables the stream's ids resolve in.</param>
    /// <returns>Success once every record is recorded, or the first failure's error.</returns>
    /// <exception cref="InvalidOperationException">The stream is malformed (<see cref="CommandReader.MoveNext"/>).</exception>
    /// <exception cref="StaleHandleException">
    /// A pass's attachment view names a texture handle the front end's handle table has no entry for (a front-end bug).
    /// </exception>
    public Result Record(VkCommandBuffer commands, in FramePlan plan, in RecorderContext context)
    {
        CommandReader reader = new(plan.Commands);
        while (reader.MoveNext())
        {
            Result recorded = reader.Kind switch
            {
                CommandKind.BeginRenderPass => PassRecorder.Begin(_native, commands, reader.Payload<BeginRenderPassCommand>(), reader.Trailing<AttachmentCommand>(), context),
                CommandKind.EndRenderPass => PassRecorder.End(_native, commands),
                _ => new EngineError(ErrorKind.Native, UnhandledKind),
            };
            if (recorded.IsFailure)
            {
                return recorded;
            }
        }

        return Result.Success;
    }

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
    }

    /// <summary>The real calls, through the device's raw function table (<c>Brutal.Vulkan/Generated/Handles/VkDevice.gen.cs</c>).</summary>
    /// <param name="device">The live device.</param>
    /// <remarks>
    /// Sound: every member passes the caller's pointers straight to the driver, as the <see cref="INative"/> contract gives
    /// them: each points to one structure (with the arrays it points to) that the caller keeps valid for the whole call,
    /// and each count passed is 1, so the driver reads exactly one element. The commands copy what they read; no pointer is
    /// kept after the call returns.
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
    }
}
