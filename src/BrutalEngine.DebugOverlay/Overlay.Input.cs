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
    /// Feeds this frame's mouse, wheel, focus, key and text events to the overlay's ImGui context and starts an ImGui
    /// frame. Call it once per frame after the event pump.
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
    /// <b>Events</b> are fed in batch order; events for another window are skipped, events with the default window id are
    /// fed. Mouse motion becomes a position in content units (window coordinates × <see cref="IWindow.PixelDensity"/> /
    /// <see cref="IWindow.DisplayScale"/>); a button press or release sends its position, then the button by ImGui's
    /// number (left 0, right 1, middle 2, X1 3, X2 4; any other button is skipped); the wheel's X is negated and its Y
    /// passed unchanged; the mouse leaving the window sends ImGui's "no mouse" position; focus gained and lost are sent;
    /// text is sent one Unicode scalar at a time. A key press or release first sends ImGui's Ctrl, Shift, Alt and Super
    /// modifiers from <see cref="KeyEventData.Modifiers"/> (either side counting), then the key: by
    /// <see cref="KeyEventData.Keycode"/> when it is a letter, a digit or one of the eleven punctuation keys ImGui names,
    /// otherwise by <see cref="KeyEventData.Scancode"/>; a key with neither mapping is skipped after the modifiers.
    /// Repeats are passed on. Every other kind is ignored.
    /// </para>
    /// <para>
    /// <b>Frame.</b> ImGui's display size is the window's <see cref="IWindow.PixelSize"/> / <see cref="IWindow.DisplayScale"/>
    /// per side, unrounded; its framebuffer scale is the display scale on both axes; its delta is
    /// <see cref="OverlayInput.Delta"/> in seconds, at least 0.0001. Then an ImGui frame starts. A window with a zero
    /// pixel side (minimised) gets its events fed but no frame: they reach ImGui with the next frame that starts.
    /// </para>
    /// </remarks>
    public void BeginFrame(in OverlayInput input)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(BeginFrame));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        WindowId window = _window.Id;
        WindowSize pixels = _window.PixelSize;
        float density = _window.PixelDensity;
        float scale = _window.DisplayScale;

        using ImGuiScope scope = new(_native, _context);
        if (_frameOpen)
        {
            ImGui.EndFrame();
            _frameOpen = false;
        }

        ImGuiIOPtr io = ImGui.GetIO();
        InputFeeder.Feed(io, input.Events, window, density, scale);
        if (pixels.Width == 0 || pixels.Height == 0)
        {
            return;
        }

        io.DisplaySize = new float2(pixels.Width / scale, pixels.Height / scale);
        io.DisplayFramebufferScale = new float2(scale, scale);
        io.DeltaTime = MathF.Max((float)input.Delta.TotalSeconds, MinDeltaTime);
        ImGui.NewFrame();
        _frameOpen = true;
    }
}
