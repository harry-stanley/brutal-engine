using System;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.DebugOverlay;

public sealed partial class Overlay
{
    // The visibility the next BeginFrame starts from: the last SetVisible, or what the last BeginFrame left.
    private bool _requestedVisible;
    private bool _visible;

    /// <summary>Gets whether the overlay is shown.</summary>
    /// <value>
    /// <see cref="OverlayOptions.StartVisible"/> until the first <see cref="BeginFrame(in OverlayInput)"/>, then what the
    /// last one left. <see cref="SetVisible(bool)"/> and the toggle key change it only at the next
    /// <see cref="BeginFrame(in OverlayInput)"/>.
    /// </value>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>The thread check runs first, then the disposal check. Allocates nothing.</remarks>
    public bool IsVisible
    {
        get
        {
            _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(IsVisible));
            ObjectDisposedException.ThrowIf(_context == 0, this);
            return _visible;
        }
    }

    /// <summary>Gets the key that shows and hides the overlay: <see cref="OverlayOptions.ToggleKey"/>.</summary>
    /// <value>The key's scancode, or <see langword="null"/> when no key toggles the overlay.</value>
    /// <remarks>Immutable: readable from any thread, also after <see cref="Dispose"/>.</remarks>
    public Scancode? ToggleKey { get; }

    /// <summary>Shows or hides the overlay from the next <see cref="BeginFrame(in OverlayInput)"/> on.</summary>
    /// <param name="visible"><see langword="true"/> to show the overlay, <see langword="false"/> to hide it.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread, also after disposal.</exception>
    /// <exception cref="ObjectDisposedException">The overlay has been disposed.</exception>
    /// <remarks>
    /// <see cref="IsVisible"/> keeps its value until that <see cref="BeginFrame(in OverlayInput)"/>, which starts from the
    /// last call's value; toggle key presses in its batch then toggle from there. The thread check runs first, then the
    /// disposal check. Allocates nothing.
    /// </remarks>
    public void SetVisible(bool visible)
    {
        _owner.ThrowIfNotCurrentThread(nameof(Overlay) + "." + nameof(SetVisible));
        ObjectDisposedException.ThrowIf(_context == 0, this);
        _requestedVisible = visible;
    }

    /// <summary>
    /// The index of the first toggle key press at or after <paramref name="start"/>: a <see cref="PlatformEventKind.KeyDown"/>
    /// of <see cref="ToggleKey"/> on <paramref name="window"/> that isn't a repeat; <paramref name="events"/>' length if none.
    /// </summary>
    private int NextToggle(ReadOnlySpan<PlatformEvent> events, int start, WindowId window)
    {
        if (ToggleKey is not Scancode key)
        {
            return events.Length;
        }

        for (int i = start; i < events.Length; i++)
        {
            ref readonly PlatformEvent e = ref events[i];
            if (e.Kind == PlatformEventKind.KeyDown && e.Window == window && !e.Key.IsRepeat && e.Key.Scancode == key)
            {
                return i;
            }
        }

        return events.Length;
    }

    /// <summary>
    /// Inside the scope, as the overlay becomes visible: drops whatever ImGui held or queued before it was hidden, which
    /// also puts its mouse at the "no mouse" position, then sends the window's focus.
    /// </summary>
    private void Show(ImGuiIOPtr io, bool focused)
    {
        // Events fed before a hide (a minimised frame, or ahead of the toggle) would otherwise reach the next NewFrame.
        ImGui.GetCurrentContext().InputEventsQueue.Reset();
        io.ClearInputKeys();

        // Also sets MousePos to ImGui's "no mouse" (-FLT_MAX, InputFeeder.NoMouse), so no position event is needed.
        io.ClearInputMouse();
        io.AddFocusEvent(focused);
        _focus = focused;
    }
}
