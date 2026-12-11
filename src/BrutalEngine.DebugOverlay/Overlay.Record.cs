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
    /// Records the laid-out frame into the open graphics frame, drawn over <paramref name="target"/>
    /// (docs/design/debug-overlay.md section 4, "Draw data"). For now it makes the target format's pipeline and honours
    /// the frame's texture requests; it records no commands yet. Call it once per frame, after every other renderer.
    /// </summary>
    /// <param name="commands">The device's open frame, from <see cref="GraphicsDevice.BeginFrame"/>.</param>
    /// <param name="target">The view to draw over, its size in pixels and its format.</param>
    /// <returns>
    /// What was done; <c>default</c> when nothing was, because the overlay is hidden, its window is minimised (a zero
    /// <see cref="IWindow.PixelSize"/> side), or no frame was laid out since the last <see cref="BeginFrame(in OverlayInput)"/>.
    /// Or a failure: <see cref="ErrorKind.Unsupported"/> when the target's format lacks <see cref="FormatSupport.ColorTarget"/>
    /// or <see cref="FormatSupport.Blendable"/> (before the texture requests are looked at), or the texture step's first
    /// failure, unchanged (for example <see cref="ErrorKind.OutOfMemory"/>). On a lost device nothing throws: a step that
    /// reaches the device (a pipeline or a texture to create) returns <see cref="ErrorKind.Unavailable"/>, also when the
    /// loss is detected during this call.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="target"/>'s width or height is below 1, or its format isn't a defined <see cref="TextureFormat"/>
    /// other than <see cref="TextureFormat.Undefined"/>; the message names the member. Thrown before any other step.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check, the disposal check, then the target's. Then, unless nothing is done: under the
    /// process-wide ImGui lock, the pipeline for the target's format, created on the format's first use, then the texture
    /// step, which honours the draw data's texture requests.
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
        _ = commands;
        if (!_visible)
        {
            return default(OverlayRecordStats);
        }

        WindowSize pixels = _window.PixelSize;
        if (pixels.Width == 0 || pixels.Height == 0)
        {
            return default(OverlayRecordStats);
        }

        using ImGuiScope scope = EnterScope();

        // ImGui's NewFrame invalidates the draw data, so there is some only after a frame-finish step since BeginFrame;
        // a hidden or minimised BeginFrame starts no frame, but those return above.
        ImDrawDataPtr drawData = ImGui.GetDrawData();
        if (drawData.IsNull())
        {
            return default(OverlayRecordStats);
        }

        OverlayGpuObjects gpu = _gpu!;
        Result<GraphicsPipelineHandle> pipeline = gpu.Pipelines.GetOrCreate(target.Format, out bool created);
        if (pipeline.IsFailure)
        {
            return pipeline.Error;
        }

        if (UpdateTextures().TryGetError(out EngineError failed))
        {
            return failed;
        }

        TextureTable textures = gpu.Textures;
        return new OverlayRecordStats(0, 0, 0, textures.Created, textures.Updated, textures.Destroyed, created ? 1 : 0);
    }
}
