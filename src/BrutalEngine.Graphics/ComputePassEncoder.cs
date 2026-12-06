using System;
using System.Runtime.InteropServices;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics;

/// <summary>
/// Records the commands of one compute pass (docs/design/graphics.md section 9): <see cref="CommandList.BeginComputePass"/>
/// hands one out, and <see cref="End"/> closes the pass.
/// </summary>
/// <remarks>
/// <para>
/// A small value tied to one device, one frame and one pass; the same validity, checks, ordering, lost-device behaviour
/// and threading as <see cref="RenderPassEncoder"/>. <c>default(ComputePassEncoder)</c> belongs to no pass.
/// </para>
/// <para>Owner thread of its device. No method allocates, except the exceptions and the stream's growth.</para>
/// </remarks>
public readonly struct ComputePassEncoder
{
    private const string SetPipelineApi = nameof(ComputePassEncoder) + "." + nameof(SetPipeline);
    private const string SetBindGroupApi = nameof(ComputePassEncoder) + "." + nameof(SetBindGroup);
    private const string PushConstantsApi = nameof(ComputePassEncoder) + "." + nameof(PushConstants);
    private const string EndApi = nameof(ComputePassEncoder) + "." + nameof(End);
    private const EncodingState.PassKind Kind = EncodingState.PassKind.Compute;

    internal ComputePassEncoder(GraphicsDevice device, long frameNumber, int pass)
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

    /// <summary>Sets the compute pipeline the dispatches after it use.</summary>
    /// <param name="pipeline">A live compute pipeline of the encoder's device.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="ArgumentException"><paramref name="pipeline"/> is the null handle.</exception>
    /// <exception cref="StaleHandleException"><paramref name="pipeline"/> isn't a live compute pipeline of the device.</exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// A pipeline whose layout handle differs from the previous pipeline's in this pass forgets every bound group;
    /// pipelines that share a layout keep them. Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void SetPipeline(ComputePipelineHandle pipeline) =>
        State(SetPipelineApi, out CommandWriter? stream).SetPipeline(Pass, Kind, pipeline.Value, stream, SetPipelineApi);

    /// <summary>Binds a bind group at a group index for the dispatches after it.</summary>
    /// <param name="index">The group index: from 0 to the pipeline layout's group count minus 1.</param>
    /// <param name="group">A live bind group of the encoder's device.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no pipeline is set in the pass; <paramref name="index"/> is past the pipeline layout's groups; or <paramref name="group"/> wasn't created from the bind group layout the pipeline layout has at <paramref name="index"/>.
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
    /// As for <see cref="RenderPassEncoder.SetBindGroup"/>; a compute pass has no attachments. Allocates nothing, except the
    /// exceptions and the stream's growth.
    /// </remarks>
    public void SetBindGroup(int index, BindGroupHandle group) =>
        State(SetBindGroupApi, out CommandWriter? stream).SetBindGroup(Pass, Kind, index, group, stream, SetBindGroupApi);

    /// <summary>Writes push-constant bytes for the dispatches after it.</summary>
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
    /// <remarks>As for <see cref="RenderPassEncoder.PushConstants{T}"/>. Allocates nothing, except the exceptions and the stream's growth.</remarks>
    public void PushConstants<T>(in T data, int offset = 0)
        where T : unmanaged =>
        State(PushConstantsApi, out CommandWriter? stream).PushConstants(Pass, Kind, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in data)), offset, stream, PushConstantsApi);

    /// <summary>Records a compute dispatch.</summary>
    /// <param name="groupsX">The number of workgroups along X, recorded as given.</param>
    /// <param name="groupsY">The number of workgroups along Y, recorded as given; 1 by default.</param>
    /// <param name="groupsZ">The number of workgroups along Z, recorded as given; 1 by default.</param>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted. Or no pipeline is set in the pass, or a group index its layout declares has no bind group.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; nothing is recorded.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>
    /// Section 9's encoding rules don't check the counts: the Vulkan backend passes them to <c>vkCmdDispatch</c>, which
    /// takes unsigned counts and requires each to be at most the device's <c>maxComputeWorkGroupCount</c> for that axis.
    /// Allocates nothing, except the exceptions and the stream's growth.
    /// </remarks>
    public void Dispatch(int groupsX, int groupsY = 1, int groupsZ = 1) =>
        State(nameof(ComputePassEncoder) + "." + nameof(Dispatch), out CommandWriter? stream).Dispatch(Pass, new DispatchCommand { GroupCountX = groupsX, GroupCountY = groupsY, GroupCountZ = groupsZ }, stream);

    /// <summary>Ends the pass; the encoder and its copies are invalid from then on.</summary>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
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
        (Device ?? throw new InvalidOperationException($"{api}: the encoder is default and belongs to no pass. Use the one BeginComputePass returned."))
            .PassState(FrameNumber, api, out stream);
}
