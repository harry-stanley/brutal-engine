using System;
using BrutalEngine.Core;
using BrutalEngine.Graphics.Recording;

namespace BrutalEngine.Graphics;

/// <content>Pass encoding state and per-pass GPU timings (docs/design/graphics.md sections 9 and 11).</content>
public sealed partial class GraphicsDevice
{
    private const string TryGetPassTimingsApi = nameof(GraphicsDevice) + "." + nameof(TryGetPassTimings);

    // The open frame's passes and debug groups, and each slot's labelled passes; made with the device.
    private readonly EncodingState _passes = new();

    /// <summary>Reads the GPU time of each labelled pass of a completed frame, without waiting.</summary>
    /// <param name="frameNumber">The frame's number, as <see cref="FrameNumber"/> was while it was open: at least 0.</param>
    /// <param name="destination">
    /// Receives one timing per labelled pass, in recording order. A pass beyond its length is left out.
    /// </param>
    /// <param name="written">The number of timings written; 0 when the result is <see langword="false"/>.</param>
    /// <returns>
    /// <see langword="true"/> once the frame's GPU work has completed, also for a frame without labelled passes (0
    /// written). <see langword="false"/> when <see cref="GraphicsFeatures.TimestampQueries"/> isn't enabled, on a lost
    /// device, for a frame not yet submitted, until the frame has completed, and for a frame older than the frames in
    /// flight: once a later frame has begun in its slot, its queries are reused.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frameNumber"/> is negative.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <remarks>
    /// <para>
    /// With the feature enabled, every labelled pass gets two timestamp queries, its start and its end, numbered from 0 in
    /// each frame; the number of queries a frame may use isn't bounded, and the backend grows its query pools to fit.
    /// A timing is the tick difference times <see cref="GraphicsLimits.TimestampPeriodNanoseconds"/>, in milliseconds. The
    /// thread and disposal guards come before the argument check, and the argument check comes before the feature and
    /// lost-device checks: a negative frame number throws without the feature and on a lost device too. Completion is the backend's non-blocking query result,
    /// so this can return <see langword="true"/> before <see cref="CompletedFrameNumber"/> reaches the frame. It never
    /// waits on the GPU.
    /// </para>
    /// <para>
    /// Owner thread. Allocates nothing, except the exception and, the first time a frame has more labelled passes than any
    /// before it, the device's tick buffer.
    /// </para>
    /// </remarks>
    public bool TryGetPassTimings(long frameNumber, Span<PassTiming> destination, out int written)
    {
        ThrowIfUnusable(TryGetPassTimingsApi);
        ArgumentOutOfRangeException.ThrowIfNegative(frameNumber);
        written = 0;
        int slot = (int)(frameNumber % _slots.Length);
        if (!Timestamps || IsLostCore || frameNumber >= _frameNumber
            || !_passes.TryGetPasses(frameNumber, slot, out ReadOnlySpan<int> passes, out ReadOnlySpan<DebugLabel> labels))
        {
            return false;
        }

        Span<ulong> ticks = _passes.Ticks(passes.Length * 2);
        if (!_backend.TryReadTimestamps(slot, ticks))
        {
            return false;
        }

        double period = Capabilities.Limits.TimestampPeriodNanoseconds;
        written = Math.Min(passes.Length, destination.Length);
        for (int i = 0; i < written; i++)
        {
            // Unsigned ticks: the difference is taken in ulong, so it stays correct when a counter with all 64 bits valid
            // wrapped once. A counter with fewer valid bits wraps sooner, and its difference isn't unwrapped here.
            destination[i] = new PassTiming(passes[i], labels[i], unchecked(ticks[(2 * i) + 1] - ticks[2 * i]) * period / 1_000_000.0);
        }

        return true;
    }

    // Whether the device writes pass timestamps.
    private bool Timestamps => (Capabilities.Features & GraphicsFeatures.TimestampQueries) != 0;

    /// <summary>
    /// The pass state of the open frame for a pass or debug-group call, after the owner-thread and disposal guards and a
    /// check that the caller belongs to the open frame.
    /// </summary>
    /// <param name="frameNumber">The frame the caller (a command list or a pass encoder) belongs to.</param>
    /// <param name="api">The calling member, for the exceptions.</param>
    /// <param name="stream">The frame's command stream; <see langword="null"/> on a lost device, where nothing is recorded.</param>
    /// <returns>The state, tied to this device.</returns>
    /// <exception cref="InvalidOperationException">No frame is open, or the caller belongs to another frame.</exception>
    /// <exception cref="ObjectDisposedException">The device has been disposed.</exception>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    internal EncodingState PassState(long frameNumber, string api, out CommandWriter? stream)
    {
        ThrowIfUnusable(api);
        if (!_frameOpen || frameNumber != _frameNumber)
        {
            throw new InvalidOperationException(
                $"{api}: the caller belongs to frame {frameNumber}, which isn't the open frame (open frame: {(_frameOpen ? _frameNumber : -1)}). Use the command list the last BeginFrame returned, and its encoders.");
        }

        stream = IsLostCore ? null : _slots[CurrentSlot()].Commands;
        return _passes.Bind(this, _handles);
    }

    /// <summary>Begins a pass of the open frame: <see cref="CommandList.BeginRenderPass"/>'s device side.</summary>
    /// <param name="commands">The open frame's list.</param>
    /// <param name="description">The pass.</param>
    /// <returns>The pass's encoder.</returns>
    internal RenderPassEncoder BeginRenderPass(CommandList commands, in RenderPassDescription description)
    {
        EncodingState state = PassState(commands.FrameNumber, nameof(CommandList) + "." + nameof(CommandList.BeginRenderPass), out CommandWriter? stream);
        return new RenderPassEncoder(this, commands.FrameNumber, state.BeginRenderPass(description, stream, Timestamps));
    }

    /// <summary>Begins a compute pass of the open frame: <see cref="CommandList.BeginComputePass"/>'s device side.</summary>
    /// <param name="commands">The open frame's list.</param>
    /// <param name="label">The pass's label.</param>
    /// <returns>The pass's encoder.</returns>
    internal ComputePassEncoder BeginComputePass(CommandList commands, DebugLabel label)
    {
        EncodingState state = PassState(commands.FrameNumber, nameof(CommandList) + "." + nameof(CommandList.BeginComputePass), out CommandWriter? stream);
        return new ComputePassEncoder(this, commands.FrameNumber, state.BeginComputePass(label, stream, Timestamps));
    }

    /// <summary>Throws unless a label is the null label or one this device interned.</summary>
    /// <param name="label">The label.</param>
    /// <exception cref="StaleHandleException"><paramref name="label"/> isn't null and isn't a label of this device.</exception>
    internal void ThrowIfLabelInvalid(DebugLabel label)
    {
        if (!label.IsNull && !_labels.IsValid(label.Value))
        {
            throw new StaleHandleException(label.Value);
        }
    }

    /// <summary>Finds the first of some textures that a live, usable bind group binds a view of.</summary>
    /// <param name="group">A live bind group whose references are live.</param>
    /// <param name="textures">The textures to look for.</param>
    /// <returns>The texture found, or the null handle.</returns>
    internal Handle FindGroupTexture(Handle group, ReadOnlySpan<Handle> textures) => _bindGroups.FindTexture(_handles, group, textures);
}
