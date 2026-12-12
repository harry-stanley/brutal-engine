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
    /// requests, its geometry in transient memory and one render pass of scissored indexed draws
    /// (docs/design/debug-overlay.md section 4, "Draw data"). Call it once per frame, after every other renderer, so the
    /// overlay draws on top.
    /// </summary>
    /// <param name="commands">The device's open frame, from <see cref="GraphicsDevice.BeginFrame"/>.</param>
    /// <param name="target">The view to draw over, its size in pixels and its format.</param>
    /// <returns>
    /// What was recorded; <c>default</c> when nothing was, because the overlay is hidden, its window is minimised (a
    /// zero <see cref="IWindow.PixelSize"/> side), or no frame was laid out since the last
    /// <see cref="BeginFrame(in OverlayInput)"/>. Or a failure, with no draw recorded: <see cref="ErrorKind.Unsupported"/>
    /// when the target's format lacks <see cref="FormatSupport.ColorTarget"/> or <see cref="FormatSupport.Blendable"/>
    /// (before the texture requests are looked at); the texture step's first failure, unchanged (for example
    /// <see cref="ErrorKind.OutOfMemory"/>), as the frame's draws would read a texture that doesn't exist; or the failure
    /// of a transient allocation, unchanged. On a lost device nothing throws: a step that reaches the device (a pipeline or
    /// a texture to create, the transient allocations) returns <see cref="ErrorKind.Unavailable"/>, also when the loss is
    /// detected during this call.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="target"/>'s width or height is below 1, or its format isn't a defined <see cref="TextureFormat"/>
    /// other than <see cref="TextureFormat.Undefined"/>; the message names the member. Thrown before any other step.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A draw command has a user callback, which the overlay's renderer doesn't run (no overlay panel adds one), or names
    /// a texture id the overlay didn't issue (an overlay bug). Thrown after the texture step and before anything is
    /// allocated or recorded. The device's own exceptions for misuse (a <paramref name="commands"/> that isn't the open
    /// frame, a <paramref name="target"/> view that isn't a live colour target of the format) propagate too; one thrown
    /// inside the pass leaves it open.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check, the disposal check, then the target's. Then, unless nothing is drawn: under the
    /// process-wide ImGui lock, the pipeline for the target's format, created on the format's first use; the texture
    /// step, which honours the draw data's texture requests; the draw commands' check. A frame without vertices or
    /// indices stops there. Otherwise one <see cref="CommandList.AllocateTransient"/> of <c>TotalVtxCount</c> x 20 bytes
    /// with <see cref="TransientUsage.Vertex"/>, then one of <c>TotalIdxCount</c> x 2 bytes rounded up to 4 with
    /// <see cref="TransientUsage.Index"/>, into which every draw list's vertices and 16-bit indices are copied in list order.
    /// </para>
    /// <para>
    /// <b>The pass</b> has one colour attachment, <see cref="OverlayTarget.View"/> with <see cref="LoadOp.Load"/> and
    /// <see cref="StoreOp.Store"/>, and the device's label <c>DebugOverlay</c>, so it gets a GPU timing like any labelled
    /// pass. It sets the pipeline, the viewport over ImGui's display in framebuffer pixels (origin 0, 0, size
    /// <c>DisplaySize x FramebufferScale</c>, whatever the target's size, so a smaller target cuts the panels at its edge
    /// instead of scaling them down), the vertex and index memory, and the push
    /// constants: <c>Scale = (2 / DisplaySize.X, -2 / DisplaySize.Y)</c> and
    /// <c>Translate = (-1 - DisplayPos.X x Scale.X, 1 - DisplayPos.Y x Scale.Y)</c>, which map ImGui's y-down display
    /// rectangle onto the render interface's y-up clip space, and <c>DecodeSrgb</c>, 1 on a
    /// <see cref="TextureFormat.Rgba8UnormSrgb"/> or <see cref="TextureFormat.Bgra8UnormSrgb"/> target (the shader then
    /// decodes ImGui's sRGB colours, which the target encodes again) and 0 on any other.
    /// </para>
    /// <para>
    /// <b>Each draw command</b>'s clip rectangle is projected as <c>(ClipRect - DisplayPos) x FramebufferScale</c> and
    /// clamped to the target's width and height; a command whose rectangle is then empty is skipped. Otherwise the
    /// scissor is the rectangle's floor (minimum) and ceiling (maximum) corners, the command's texture's bind group is
    /// set at group 0 when it differs from the last one set in the pass, and the draw reads <c>ElemCount</c> indices from
    /// the command's <c>IdxOffset</c> plus the list's first index, with its <c>VtxOffset</c> plus the list's first vertex
    /// as the base vertex, so a list may hold more than 65,536 vertices.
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
        DrawRecorder.CheckCommands(drawData, textures);
        bool empty = drawData.TotalVtxCount == 0 || drawData.TotalIdxCount == 0;
        int drawCalls = 0;
        if (!empty)
        {
            Result<int> draws = DrawRecorder.Record(commands, target, drawData, handle, gpu);
            if (!draws.TryGetValue(out drawCalls))
            {
                return draws.Error;
            }
        }

        return new OverlayRecordStats(
            drawCalls, empty ? 0 : drawData.TotalVtxCount, empty ? 0 : drawData.TotalIdxCount, textures.Created, textures.Updated, textures.Destroyed, created ? 1 : 0);
    }
}
