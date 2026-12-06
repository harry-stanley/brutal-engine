using System;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics;

/// <summary>
/// Records the commands of one render pass (docs/design/graphics.md section 9): <see cref="CommandList.BeginRenderPass"/>
/// hands one out, and <see cref="End"/> closes the pass.
/// </summary>
/// <remarks>
/// <para>
/// A small value tied to one device, one frame and one pass. Every copy is valid only while its pass is open: after
/// <see cref="End"/>, in a later pass, or once the frame was submitted, using it throws
/// <see cref="InvalidOperationException"/>. <c>default(RenderPassEncoder)</c> belongs to no pass.
/// </para>
/// <para>
/// Every method checks its encoding rules when it is called, then appends one command to the frame's stream, with
/// handles resolved to backend ids; nothing reaches the GPU until <see cref="GraphicsDevice.SubmitFrame"/>. A call that
/// throws records nothing and leaves the pass's state as it was. The owner-thread and disposal guards come first, then
/// the pass check, the arguments and the rules. On a lost device every check still runs and the pass's state still
/// moves on, but nothing is recorded.
/// </para>
/// <para>Owner thread of its device. No method allocates, except the exceptions and the stream's growth.</para>
/// </remarks>
public readonly struct RenderPassEncoder
{
    private const string SetPipelineApi = nameof(RenderPassEncoder) + "." + nameof(SetPipeline);
    private const string SetBindGroupApi = nameof(RenderPassEncoder) + "." + nameof(SetBindGroup);
    private const string PushConstantsApi = nameof(RenderPassEncoder) + "." + nameof(PushConstants);
    private const string PushDebugGroupApi = nameof(RenderPassEncoder) + "." + nameof(PushDebugGroup);
    private const string PopDebugGroupApi = nameof(RenderPassEncoder) + "." + nameof(PopDebugGroup);
    private const string EndApi = nameof(RenderPassEncoder) + "." + nameof(End);
    private const EncodingState.PassKind Kind = EncodingState.PassKind.Render;

    internal RenderPassEncoder(GraphicsDevice device, long frameNumber, int pass)
    {
        Device = device;
        FrameNumber = frameNumber;
        Pass = pass;
    }

    /// <summary>The device whose pass this is; <see langword="null"/> for <c>default</c>.</summary>
    internal GraphicsDevice? Device { get; }

    /// <summary>The pass's frame number on its device.</summary>
    internal long FrameNumber { get; }

    /// <summary>The pass's index in its frame.</summary>
    internal int Pass { get; }

    /// <summary>Sets the graphics pipeline the draws after it use.</summary>
    /// <param name="pipeline">A live graphics pipeline of the encoder's device.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or the pipeline's color target formats, depth format or sample count don't match the pass's attachments.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="pipeline"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException"><paramref name="pipeline"/> isn't a live graphics pipeline of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// The pipeline must target exactly the pass's attachments: the same color formats in attachment order, the same
    /// depth format (none without a depth attachment), and the same sample count. A pipeline whose layout handle differs
    /// from the previous pipeline's in this pass forgets every bound group, as a Vulkan pipeline-layout change does;
    /// pipelines that share a layout keep them. Vertex and index buffers stay bound. Allocates nothing, except the
    /// exceptions and the stream's growth.
    /// </remarks>
    public void SetPipeline(GraphicsPipelineHandle pipeline) =>
        State(SetPipelineApi, out CommandWriter? stream).SetPipeline(Pass, Kind, pipeline.Value, stream, SetPipelineApi);

    /// <summary>Binds a bind group at a group index for the draws after it.</summary>
    /// <param name="index">The group index: from 0 to the pipeline layout's group count minus 1.</param>
    /// <param name="group">A live bind group of the encoder's device.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no pipeline is set in the pass; <paramref name="index"/> is past the pipeline layout's groups; <paramref name="group"/> wasn't created from the bind group layout the pipeline layout has at <paramref name="index"/>; or it binds a view of a texture that is an attachment of the pass.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="group"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException">
    /// <paramref name="group"/> isn't a live bind group of the device (a frame group of a submitted frame among them), or
    /// a resource a persistent group references was destroyed; the message then names it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// A group matches when it was created from the very bind group layout handle the pipeline layout lists at that index.
    /// Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void SetBindGroup(int index, BindGroupHandle group) =>
        State(SetBindGroupApi, out CommandWriter? stream).SetBindGroup(Pass, Kind, index, group, stream, SetBindGroupApi);

    /// <summary>Binds a vertex buffer at a slot for the draws after it.</summary>
    /// <param name="slot">The vertex buffer slot, as the pipeline's vertex layout numbers it: at least 0.</param>
    /// <param name="buffer">A live buffer of the encoder's device with <see cref="BufferUsage.Vertex"/> usage, or a transient allocation's buffer.</param>
    /// <param name="offset">The byte offset where the slot's vertices start: at least 0, 0 by default.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slot"/> or <paramref name="offset"/> is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is the null handle or lacks <see cref="BufferUsage.Vertex"/> usage.</exception>
    /// <exception cref="StaleHandleException"><paramref name="buffer"/> isn't a live buffer of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Vertex buffers stay bound across pipeline changes, until the pass ends. Beyond the offset's sign, the offset is
    /// recorded as given: Vulkan's <c>vkCmdBindVertexBuffers</c> requires it to be less than the buffer's size. Allocates
    /// nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void SetVertexBuffer(int slot, BufferHandle buffer, long offset = 0) =>
        State(nameof(RenderPassEncoder) + "." + nameof(SetVertexBuffer), out CommandWriter? stream).SetVertexBuffer(Pass, slot, buffer, offset, stream);

    /// <summary>Binds the index buffer the indexed draws after it read.</summary>
    /// <param name="buffer">A live buffer of the encoder's device with <see cref="BufferUsage.Index"/> usage, or a transient allocation's buffer.</param>
    /// <param name="format">The size of each index.</param>
    /// <param name="offset">The byte offset where the indices start, recorded as given, 0 by default.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="format"/> isn't an <see cref="IndexFormat"/> member.</exception>
    /// <exception cref="ArgumentException"><paramref name="buffer"/> is the null handle or lacks <see cref="BufferUsage.Index"/> usage.</exception>
    /// <exception cref="StaleHandleException"><paramref name="buffer"/> isn't a live buffer of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// The offset isn't checked: Vulkan's <c>vkCmdBindIndexBuffer</c> requires it to be less than the buffer's size and a
    /// multiple of the index size. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void SetIndexBuffer(BufferHandle buffer, IndexFormat format, long offset = 0) =>
        State(nameof(RenderPassEncoder) + "." + nameof(SetIndexBuffer), out CommandWriter? stream).SetIndexBuffer(Pass, buffer, format, offset, stream);

    /// <summary>Sets the viewport for the draws after it; the pass starts with the viewport covering its whole attachments.</summary>
    /// <param name="viewport">The viewport in pixels, recorded as given.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Section 9's encoding rules don't check the values: Vulkan's <c>vkCmdSetViewport</c> requires a width above 0, a
    /// height other than 0, and depths from 0 to 1. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void SetViewport(in Viewport viewport) =>
        State(nameof(RenderPassEncoder) + "." + nameof(SetViewport), out CommandWriter? stream).SetViewport(Pass, viewport, stream);

    /// <summary>Sets the scissor rectangle for the draws after it; the pass starts with it covering its whole attachments.</summary>
    /// <param name="scissor">The rectangle in pixels, recorded as given.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Section 9's encoding rules don't check the values: Vulkan's <c>vkCmdSetScissor</c> requires a non-negative offset
    /// whose sum with the extent fits a 32-bit signed integer. Allocates nothing, except the exceptions and the stream's
    /// growth.
    /// </remarks>
    public void SetScissor(in ScissorRect scissor) =>
        State(nameof(RenderPassEncoder) + "." + nameof(SetScissor), out CommandWriter? stream).SetScissor(Pass, scissor, stream);

    /// <summary>Writes push-constant bytes for the draws after it.</summary>
    /// <typeparam name="T">The value's type, whose bytes are copied as they are in memory.</typeparam>
    /// <param name="data">The value.</param>
    /// <param name="offset">The byte offset in the push-constant range: at least 0, 0 by default.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no pipeline is set in the pass, or the value's bytes at <paramref name="offset"/> don't lie inside the pipeline layout's push-constant range.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is negative.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// The recorded stages are the pipeline layout's push-constant stages as the layout declares them, in a render or a
    /// compute pass alike: making them cover the pipeline's shader stages is the layout author's job. The size isn't
    /// checked beyond the range: Vulkan's
    /// <c>vkCmdPushConstants</c> requires it, and the offset, to be multiples of 4. Matrix layout is the shader's business
    /// (section 9). Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void PushConstants<T>(in T data, int offset = 0)
        where T : unmanaged =>
        State(PushConstantsApi, out CommandWriter? stream).PushConstants(Pass, Kind, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in data)), offset, stream, PushConstantsApi);

    /// <summary>Records a non-indexed draw.</summary>
    /// <param name="arguments">The vertex and instance ranges, recorded as given.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no pipeline is set in the pass, a group index its layout declares has no bind group, or a vertex buffer slot it declares has no buffer.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Section 9's encoding rules don't check the arguments: Vulkan's <c>vkCmdDraw</c> takes them as unsigned 32-bit
    /// values. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void Draw(in DrawArguments arguments) =>
        State(nameof(RenderPassEncoder) + "." + nameof(Draw), out CommandWriter? stream).Draw(Pass, arguments, stream);

    /// <summary>Records an indexed draw, which reads the index buffer <see cref="SetIndexBuffer"/> bound.</summary>
    /// <param name="arguments">The index, vertex and instance ranges, recorded as given.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or as for <see cref="Draw"/>, or no index buffer is set in the pass.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Section 9's encoding rules don't check the arguments: Vulkan's <c>vkCmdDrawIndexed</c> takes all but the base
    /// vertex as unsigned 32-bit values. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void DrawIndexed(in DrawIndexedArguments arguments) =>
        State(nameof(RenderPassEncoder) + "." + nameof(DrawIndexed), out CommandWriter? stream).DrawIndexed(Pass, arguments, stream);

    /// <summary>Opens a debug group inside the pass, which <see cref="PopDebugGroup"/> closes before <see cref="End"/>.</summary>
    /// <param name="label">The group's name: a label of the encoder's device, not <c>default</c>.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="label"/> is <c>default(DebugLabel)</c>.</exception>
    /// <exception cref="StaleHandleException"><paramref name="label"/> isn't a label of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Groups nest without a limit. Allocates nothing, except the exceptions, the stream's growth and, past the deepest
    /// nesting an earlier frame had, the state's label stack.
    /// </remarks>
    public void PushDebugGroup(DebugLabel label) =>
        State(PushDebugGroupApi, out CommandWriter? stream).PushDebugGroup(Pass, label, stream, PushDebugGroupApi);

    /// <summary>Closes the innermost debug group opened inside the pass.</summary>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no debug group opened inside the pass is open; groups the command list opened before the pass can't be closed inside it.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>The record carries the closed group's label. Allocates nothing, except the exceptions and the stream's growth.</remarks>
    public void PopDebugGroup() =>
        State(PopDebugGroupApi, out CommandWriter? stream).PopDebugGroup(Pass, stream, PopDebugGroupApi);

    /// <summary>Ends the pass; the encoder and its copies are invalid from then on.</summary>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or a debug group opened inside the pass is still open.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; the pass stays open.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// A labelled pass's end record carries its end timestamp's query index when timestamps are enabled. Allocates
    /// nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void End() => State(EndApi, out CommandWriter? stream).End(Pass, Kind, stream, EndApi);

    private EncodingState State(string api, out CommandWriter? stream) =>
        (Device ?? throw new InvalidOperationException($"{api}: the encoder is default and belongs to no pass. Use the one BeginRenderPass returned."))
            .PassState(FrameNumber, api, out stream);
}
