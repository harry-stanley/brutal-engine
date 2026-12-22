using System;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// The state of an <see cref="InputService"/>'s button actions in the current frame: which are held, and which were
/// pressed or released by the events of the last <see cref="InputService.BeginFrame"/>.
/// </summary>
/// <remarks>
/// <para>
/// A binding reads 1 while its control and all its modifiers are held, whichever went down first, and 0 otherwise. A key
/// or mouse button that was already down at <see cref="InputService.SetMap"/> doesn't count as held here until it has been
/// released and pressed again, although <see cref="InputService.IsKeyDown"/> and <see cref="InputService.Mouse"/> show it.
/// An action takes the largest value of its bindings and is pressed while that is at least its
/// <see cref="InputActionDefinition.PressThreshold"/>. Going from not pressed to pressed is a press edge, and the way back
/// a release edge. Edges are found event by event, so a press and a release within one frame both show. A second binding
/// that goes down while the action is pressed makes no edge.
/// </para>
/// <para>
/// What the service releases itself (on a change of the focus, when the window is restored and after a skipped batch, see
/// <see cref="InputService"/>) makes release edges like any other release, at its place in the order of the events.
/// </para>
/// <para>
/// A <see cref="ControlKind.Keycode"/> control is held while any held key was pressed under that keycode. The keycode a
/// key's release reports doesn't matter: it can differ after a change of the keyboard layout.
/// </para>
/// <para>
/// Not evaluated yet: axis actions, processors, wheel steps, and key repeats as further presses. Contexts have no effect
/// yet either, so every button of the map is live.
/// </para>
/// <para>
/// Get it once, from <see cref="InputService.Frame"/>: it belongs to the service, which keeps the same one for its life.
/// Every member throws <see cref="WrongThreadException"/> when called from a thread other than the service's, before it
/// checks the id. An id whose action the current map lacks is valid and reads idle: not pressed, no edges, 0. No member
/// allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class InputView
{
    private readonly InputService _service;

    /// <summary>Creates the view of a service.</summary>
    /// <param name="service">The service, which owns the view.</param>
    internal InputView(InputService service) => _service = service;

    /// <summary>Whether an action is pressed after the frame's last event.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> while the action is pressed.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool IsPressed(ButtonAction action) => _service.StateOf(action, "InputView.IsPressed").IsPressed;

    /// <summary>
    /// Whether an action went from not pressed to pressed in this frame, even if it was released again in the same frame.
    /// </summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> when the frame has at least one press edge.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool WasPressed(ButtonAction action) => _service.StateOf(action, "InputView.WasPressed").PressCount > 0;

    /// <summary>
    /// Whether an action went from pressed to not pressed in this frame, even if it was pressed again in the same frame.
    /// </summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> when the frame has at least one release edge.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool WasReleased(ButtonAction action) => _service.StateOf(action, "InputView.WasReleased").WasReleased;

    /// <summary>How often an action was pressed in this frame.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>The number of press edges. It stops at <see cref="int.MaxValue"/>.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public int GetPressCount(ButtonAction action) => _service.StateOf(action, "InputView.GetPressCount").PressCount;

    /// <summary>How far an action is pressed after the frame's last event, before the press threshold is applied.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>The largest value of the action's bindings: 1 while one of them is held, otherwise 0.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public float GetMagnitude(ButtonAction action) => _service.StateOf(action, "InputView.GetMagnitude").Magnitude;
}
