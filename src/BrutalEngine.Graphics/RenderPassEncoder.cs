using System;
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

    /// <summary>Ends the pass; the encoder and its copies are invalid from then on.</summary>
    /// <exception cref="InvalidOperationException">
    /// The encoder's pass isn't open: <c>default</c>, ended, or of a frame already submitted.
    /// </exception>
    /// <exception cref="OutOfMemoryException">The frame's command stream couldn't grow; the pass stays open.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the device's owner thread.</exception>
    /// <remarks>Allocates nothing, except the exceptions and the stream's growth.</remarks>
    public void End() => State(EndApi, out CommandWriter? stream).End(Pass, Kind, stream, EndApi);

    private EncodingState State(string api, out CommandWriter? stream) =>
        (Device ?? throw new InvalidOperationException($"{api}: the encoder is default and belongs to no pass. Use the one BeginRenderPass returned."))
            .PassState(FrameNumber, api, out stream);
}
