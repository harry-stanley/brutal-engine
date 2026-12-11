using System;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    /// <summary>
    /// Records the laid-out frame into the open graphics frame, drawn over <paramref name="target"/>: the frame's texture
    /// requests, its geometry in transient memory and one render pass over the target (docs/design/debug-overlay.md
    /// section 4, "Draw data"). The pass's draws aren't recorded yet. Call it once per frame, after every other renderer,
    /// so the overlay draws on top.
    /// </summary>
    /// <param name="commands">The device's open frame, from <see cref="GraphicsDevice.BeginFrame"/>.</param>
    /// <param name="target">The view to draw over, its size in pixels and its format.</param>
    /// <returns>
    /// What was recorded; <c>default</c> when nothing was, because the overlay is hidden, its window is minimised (a
    /// zero <see cref="IWindow.PixelSize"/> side), or no frame was laid out since the last
    /// <see cref="BeginFrame(in OverlayInput)"/>. Or a failure, with no pass recorded: <see cref="ErrorKind.Unsupported"/>
    /// when the target's format lacks <see cref="FormatSupport.ColorTarget"/> or <see cref="FormatSupport.Blendable"/>
    /// (before the texture requests are looked at); the texture step's first failure, unchanged (for example
    /// <see cref="ErrorKind.OutOfMemory"/>), as the frame would read a texture that doesn't exist; or the failure of a
    /// transient allocation, unchanged. On a lost device nothing throws: a step that reaches the device (a pipeline or a
    /// texture to create, the transient allocations) returns <see cref="ErrorKind.Unavailable"/>, also when the loss is
    /// detected during this call.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="target"/>'s width or height is below 1, or its format isn't a defined <see cref="TextureFormat"/>
    /// other than <see cref="TextureFormat.Undefined"/>; the message names the member. Thrown before any other step.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The device's own exceptions for misuse propagate: a <paramref name="commands"/> that isn't the open frame, or a
    /// <paramref name="target"/> view that isn't a live colour target of the format.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check, the disposal check, then the target's. Then, unless nothing is recorded: under the
    /// process-wide ImGui lock, the pipeline for the target's format, created on the format's first use, then the texture
    /// step, which honours the draw data's texture requests. A frame without vertices or indices stops there. Otherwise
    /// one <see cref="CommandList.AllocateTransient"/> of <c>TotalVtxCount</c> x 20 bytes with
    /// <see cref="TransientUsage.Vertex"/>, then one of <c>TotalIdxCount</c> x 2 bytes rounded up to 4 with
    /// <see cref="TransientUsage.Index"/>, into which every draw list's vertices and 16-bit indices are copied in list order.
    /// </para>
    /// <para>
    /// <b>The pass</b> has one colour attachment, <see cref="OverlayTarget.View"/> with <see cref="LoadOp.Load"/> and
    /// <see cref="StoreOp.Store"/>, and the device's label <c>DebugOverlay</c>, so it gets a GPU timing like any labelled
    /// pass. It sets the pipeline, the viewport over the whole target, and the vertex and index memory.
    /// </para>
    /// <para>
    /// <b>Allocation.</b> A call that creates a texture or a pipeline allocates, and says so through
    /// <see cref="OverlayRecordStats.CreatedResources"/>; so do the exceptions and logging a texture failure.
    /// </para>
    /// </remarks>
    public Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(Record));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        target.ThrowIfInvalid(nameof(target));
        if (!_visible)
        {
            return default(OverlayRecordStats);
        }

        WindowSize pixels = _window.PixelSize;
        if (pixels.Width == 0 || pixels.Height == 0)
        {
            return default(OverlayRecordStats);
        }

        // A minimised BeginFrame starts no ImGui frame and leaves the previous frame's draw data valid, so ImGui's state
        // can't tell whether a frame was rendered since the last BeginFrame: the overlay's own mark does.
        if (!_rendered)
        {
            return default(OverlayRecordStats);
        }

        using ImGuiScope scope = EnterScope();
        ImDrawDataPtr drawData = ImGui.GetDrawData();

        OverlayGpuObjects gpu = _gpu!;
        Result<GraphicsPipelineHandle> pipeline = gpu.Pipelines.GetOrCreate(target.Format, out bool created);
        if (!pipeline.TryGetValue(out GraphicsPipelineHandle handle))
        {
            return pipeline.Error;
        }

        if (UpdateTextures().TryGetError(out EngineError failed))
        {
            return failed;
        }

        TextureTable textures = gpu.Textures;
        bool empty = drawData.TotalVtxCount == 0 || drawData.TotalIdxCount == 0;
        if (!empty && DrawRecorder.Record(commands, target, drawData, handle, gpu).TryGetError(out failed))
        {
            return failed;
        }

        return new OverlayRecordStats(
            0, empty ? 0 : drawData.TotalVtxCount, empty ? 0 : drawData.TotalIdxCount, textures.Created, textures.Updated, textures.Destroyed, created ? 1 : 0);
    }
}
