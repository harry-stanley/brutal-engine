using System;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    /// <summary>The smallest delta ImGui is given, in seconds: ImGui needs a positive delta.</summary>
    internal const float MinDeltaTime = 0.0001f;

    // True between a NewFrame and the EndFrame that closes it.
    private bool _frameOpen;

    // True once FinishFrame rendered a frame since the last BeginFrame: Record draws only then.
    private bool _rendered;
    private OverlayCapture _capture;

    // The last BeginFrame's delta, which the next Layout adds to the frame history.
    private TimeSpan _delta;

    // The focus the overlay last told ImGui: a new context assumes the app is focused.
    private bool _focus = true;
    private readonly CursorControl _cursor;

    /// <summary>Gets which of the last <see cref="BeginFrame(in OverlayInput)"/> batch's input ImGui wants for itself.</summary>
    /// <value>
    /// ImGui's three capture flags read after the frame's <c>NewFrame</c>, valid until the next
    /// <see cref="BeginFrame(in OverlayInput)"/>; <see cref="OverlayCapture.None"/> before the first one, after a
    /// frame for a minimised window and while the overlay is hidden.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>The thread check runs first, then the disposal check.</remarks>
    public OverlayCapture Capture
    {
        get
        {
            _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(Capture));
            ObjectDisposedException.ThrowIf(_context == 0, this);
            return _capture;
        }
    }

    /// <summary>
    /// Feeds this frame's mouse, wheel, focus, key and text events to the overlay's ImGui context, starts an ImGui frame
    /// and updates <see cref="Capture"/>. Call it once per frame after the event pump.
    /// </summary>
    /// <param name="input">This frame's event batch and delta.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// <para>
    /// <b>Order.</b> The thread check runs first, then the disposal check; then no frame counts as laid out any more, so
    /// <see cref="Record"/> draws nothing until the next frame is finished; then the window's snapshots are read; only then
    /// does the overlay call ImGui, under the process-wide lock. If the previous ImGui frame is still open (no
    /// <c>Layout</c> since), it is ended and discarded first, so ImGui's frame calls stay balanced.
    /// </para>
    /// <para>
    /// <b>Visibility.</b> The frame starts from the last <see cref="SetVisible(bool)"/>'s value, or else the visibility the
    /// previous frame left. Each <see cref="PlatformEventKind.KeyDown"/> of <see cref="ToggleKey"/> on the overlay's window
    /// that isn't a repeat toggles it at its place in the batch: only the events while it is shown are fed. Events of the
    /// toggle key are never fed. Becoming visible first drops ImGui's held keys, mouse buttons, mouse position (leaving
    /// ImGui's "no mouse" position) and queued events, then sends the window's focus (<see cref="WindowState.InputFocus"/>),
    /// before the rest of the batch. A frame that ends hidden starts no ImGui frame and leaves <see cref="Capture"/>
    /// <see cref="OverlayCapture.None"/>; one that is hidden throughout, with no toggle key press, makes no ImGui or native
    /// call at all.
    /// </para>
    /// <para>
    /// <b>Focus.</b> The overlay keeps the focus it last told ImGui. While shown, when the window's
    /// <see cref="WindowState.InputFocus"/> differs from it, the overlay sends the window's focus before the batch, and on
    /// gaining focus first drops ImGui's held keys and mouse buttons. So when focus is lost at some
    /// <see cref="BeginFrame(in OverlayInput)"/> (the window reads unfocused there) and regained later, a release in a
    /// batch the host didn't pass never leaves a key held. A loss and regain entirely between two calls, with no call
    /// while the window reads unfocused, isn't seen: a release in those batches can leave the key held.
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
    /// <para>
    /// <b>Capture and text input.</b> After <c>NewFrame</c>, <see cref="Capture"/> takes ImGui's
    /// <c>WantCaptureKeyboard</c>, <c>WantCaptureMouse</c> and <c>WantTextInput</c>; a minimised or hidden frame sets it
    /// to <see cref="OverlayCapture.None"/>. Then: when <see cref="OverlayCapture.TextInput"/> is set and
    /// <see cref="IWindow.IsTextInputActive"/> is <see langword="false"/>, the overlay calls
    /// <see cref="IWindow.StartTextInput"/> and remembers that it did; when it is clear, the overlay calls
    /// <see cref="IWindow.StopTextInput"/> only if it started text input, so text input the game started is never stopped.
    /// A failed start or stop is retried at the next <see cref="BeginFrame(in OverlayInput)"/>; the first failure of each
    /// logs one <see cref="LogLevel.Warning"/>. A frame that ends hidden also stops text input the overlay started, and
    /// restores the cursor if the overlay changed it (see <see cref="UpdateCursor"/>).
    /// </para>
    /// </remarks>
    public void BeginFrame(in OverlayInput input)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(BeginFrame));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        _rendered = false;
        _delta = input.Delta;
        WindowId window = _window.Id;
        WindowSize pixels = _window.PixelSize;
        float density = _window.PixelDensity;
        float scale = _window.DisplayScale;
        bool focused = (_window.State & WindowState.InputFocus) != 0;

        _capture = FeedAndStartFrame(input, window, pixels, density, scale, focused);
        _textInput.Update(_capture.TextInput);
        if (!_visible)
        {
            _cursor.Restore();
        }
    }

    /// <summary>
    /// The cursor step <see cref="Layout(in OverlayStats)"/> runs after <c>Render</c>: applies ImGui's mouse cursor to the
    /// platform while <see cref="Capture"/> has <see cref="OverlayCapture.Mouse"/>, and only when it changed; otherwise
    /// restores the cursor.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// Reads <c>ImGui.GetMouseCursor()</c> under the process-wide lock, then calls the platform outside it.
    /// <see cref="ImGuiMouseCursor.None"/> hides the cursor; any other shows it again if it was hidden and sets the
    /// <see cref="SystemCursor"/> it maps to one to one. Once the overlay stops capturing the mouse, hides or is disposed
    /// after changing the cursor, it sets <see cref="SystemCursor.Default"/> and shows the cursor, once. The first failed
    /// cursor call logs one <see cref="LogLevel.Warning"/>. Not honoured in M1: ImGui's
    /// <c>ImGuiConfigFlags.NoMouseCursorChange</c> (the step changes the cursor regardless) and <c>io.MouseDrawCursor</c>
    /// (ImGui's software cursor; the OS cursor isn't hidden for it).
    /// </remarks>
    internal void UpdateCursor()
    {
        ImGuiMouseCursor cursor;
        using (ImGuiScope scope = EnterScope())
        {
            cursor = ImGui.GetMouseCursor();
        }

        _cursor.Update(cursor, _capture.Mouse);
    }

    /// <summary>
    /// Unless hidden throughout: under the ImGui lock, ends a frame left open, applies the visibility changes, feeds the
    /// batch's events while shown and, when shown and not minimised, starts a frame.
    /// </summary>
    /// <returns>ImGui's capture flags after <c>NewFrame</c>; <see cref="OverlayCapture.None"/> when hidden or minimised.</returns>
    private OverlayCapture FeedAndStartFrame(in OverlayInput input, WindowId window, WindowSize pixels, float density, float scale, bool focused)
    {
        ReadOnlySpan<PlatformEvent> events = input.Events.Events;
        bool visible = _requestedVisible;
        int toggle = NextToggle(events, 0, window);
        if (!_visible && !visible && toggle == events.Length)
        {
            return OverlayCapture.None;
        }

        using ImGuiScope scope = new(_native, _context);
        if (_frameOpen)
        {
            ImGui.EndFrame();
            _frameOpen = false;
        }

        ImGuiIOPtr io = ImGui.GetIO();
        if (visible && !_visible)
        {
            Show(io, focused);
        }
        else if (visible)
        {
            ResyncFocus(io, focused);
        }

        for (int start = 0; ; start = toggle + 1, toggle = NextToggle(events, start, window))
        {
            if (visible)
            {
                InputFeeder.Feed(io, input.Events, events[start..toggle], new FeedTarget(window, density, scale, ToggleKey));
            }

            if (toggle == events.Length)
            {
                break;
            }

            visible = !visible;
            if (visible)
            {
                Show(io, focused);
            }
        }

        _visible = visible;
        _requestedVisible = visible;
        if (!visible || pixels.Width == 0 || pixels.Height == 0)
        {
            return OverlayCapture.None;
        }

        io.DisplaySize = new float2(pixels.Width / scale, pixels.Height / scale);
        io.DisplayFramebufferScale = new float2(scale, scale);
        io.DeltaTime = MathF.Max((float)input.Delta.TotalSeconds, MinDeltaTime);
        ImGui.NewFrame();
        _frameOpen = true;
        return new OverlayCapture(io.WantCaptureKeyboard, io.WantCaptureMouse, io.WantTextInput);
    }

    /// <summary>
    /// Inside the scope, while shown: when the window's focus differs from what ImGui was last told, sends it, after
    /// dropping ImGui's held keys and mouse buttons when it is a gain.
    /// </summary>
    private void ResyncFocus(ImGuiIOPtr io, bool focused)
    {
        if (focused == _focus)
        {
            return;
        }

        if (focused)
        {
            io.ClearInputKeys();
            io.ClearInputMouse();
        }

        io.AddFocusEvent(focused);
        _focus = focused;
    }
}
