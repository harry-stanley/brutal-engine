using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    /// <summary>The smallest delta ImGui is given, in seconds: ImGui needs a positive delta.</summary>
    internal const float MinDeltaTime = 0.0001f;

    // True between a NewFrame and the EndFrame that closes it.
    private bool _frameOpen;

    /// <summary>
    /// Starts an ImGui frame on the overlay's context, sized and timed from the window and <paramref name="input"/>.
    /// Call it once per frame after the event pump.
    /// </summary>
    /// <param name="input">This frame's event batch and delta.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check runs first, then the disposal check, then the window's snapshots are read; only then
    /// does the overlay call ImGui, under the process-wide lock. If the previous ImGui frame is still open (no
    /// <c>Layout</c> since), it is ended and discarded first, so ImGui's frame calls stay balanced.
    /// </para>
    /// <para>
    /// <b>Frame.</b> ImGui's display size is the window's <see cref="IWindow.PixelSize"/> / <see cref="IWindow.DisplayScale"/>
    /// per side, unrounded; its framebuffer scale is the display scale on both axes; its delta is
    /// <see cref="OverlayInput.Delta"/> in seconds, at least 0.0001. Then an ImGui frame starts. A window with a zero
    /// pixel side (minimised) gets no frame.
    /// </para>
    /// </remarks>
    public void BeginFrame(in OverlayInput input)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(BeginFrame));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        WindowSize pixels = _window.PixelSize;
        float scale = _window.DisplayScale;

        using ImGuiScope scope = new(_native, _context);
        if (_frameOpen)
        {
            ImGui.EndFrame();
            _frameOpen = false;
        }

        if (pixels.Width == 0 || pixels.Height == 0)
        {
            return;
        }

        ImGuiIOPtr io = ImGui.GetIO();

        io.DisplaySize = new float2(pixels.Width / scale, pixels.Height / scale);
        io.DisplayFramebufferScale = new float2(scale, scale);
        io.DeltaTime = MathF.Max((float)input.Delta.TotalSeconds, MinDeltaTime);
        ImGui.NewFrame();
        _frameOpen = true;
    }
}
