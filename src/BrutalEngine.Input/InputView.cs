using System;
using System.Numerics;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

/// <summary>
/// The state of an <see cref="InputService"/>'s actions over an interval, which is a frame or a fixed step: which buttons
/// are held at its end, which were pressed or released in it, and what the axes read.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="InputService.Frame"/>, for code that runs once per frame, covers the batch of the last
/// <see cref="InputService.BeginFrame"/>. <see cref="InputService.Fixed"/>, for code that runs in fixed steps, covers
/// everything since the step before, up to the last <see cref="InputService.BeginFixedStep"/>, and reads the same until the
/// next one. So a press is in exactly one frame, and in exactly one step, however many steps a frame has. "Pressed in this
/// step" is <see cref="WasPressed"/>, and "held in this step" is <see cref="IsPressed"/>.
/// </para>
/// <para>
/// A key or mouse button reads 1 while it is held, and otherwise 0. <see cref="ControlKind.MouseDelta"/> and
/// <see cref="ControlKind.MouseWheel"/> read the interval's amounts, added up over its events, and
/// <see cref="ControlKind.MousePosition"/> the last position, which stays when the mouse doesn't move.
/// <see cref="CompositeKind"/> says how a composite puts its parts together. A binding reads 0 unless all its modifiers are
/// held; the order they go down in doesn't matter.
/// </para>
/// <para>
/// The binding's processors then run on its value. An action takes the value with the largest magnitude, which is the
/// absolute value of a scalar and the length of a 2D value, and runs its own processors on that. At a tie the first binding
/// wins. Values are never added up, so two keys for one direction don't make it faster. The arithmetic is single
/// precision. A value that overflows is infinite, and one that is not a number, such as infinity times 0, reads 0. The
/// length of a 2D value is worked out from its square, so a value longer than about 1.8e19 reads (0, 0) through
/// <see cref="ProcessorKind.Normalize"/> or <see cref="ProcessorKind.Deadzone"/>, and a binding's value shorter than about
/// 2.6e-23 counts as none.
/// </para>
/// <para>
/// A button is pressed while the absolute value of the result is at least its
/// <see cref="InputActionDefinition.PressThreshold"/>. Going from not pressed to pressed is a press edge, and the way back
/// a release edge. Edges are found event by event, so a press and a release within one interval both show. A second binding
/// that goes down while the action is pressed makes no edge.
/// </para>
/// <para>
/// An axis is worked out once per interval, at its end. Its processors run on the sum of a movement and not on each part of
/// it, and its keys and modifiers are read then too: one that was pressed and released within the interval doesn't count.
/// </para>
/// <para>
/// <see cref="InputService.Rebase"/> and <see cref="InputService.SetMap"/> start both views over at once: they read an
/// interval without events. A key or mouse button that is down at the call doesn't count as held here until it has been
/// released and pressed again, although <see cref="InputService.IsKeyDown"/> and <see cref="InputService.Mouse"/> show it.
/// The same goes for one that is down when a context gets to see it, at <see cref="InputService.PushContext"/> or
/// <see cref="InputService.PopContext"/>, in the actions of that context alone. The mouse's position is never held: it
/// counts as soon as a context sees it.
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
/// A <see cref="ControlKind.MouseWheelStep"/> control is pressed and released by each whole notch of the wheel. Smaller
/// amounts are gathered, over frames too, until they make a notch, and turning the other way starts over. A sum that is at
/// most 1/1024 short of a notch counts as one, because parts such as 1/120 don't add up exactly. A notch is over at once:
/// it makes no edge while the action is pressed through another binding, and in an axis a wheel step always reads 0, as a
/// control, a part or a modifier. Bind <see cref="ControlKind.MouseWheel"/> there.
/// </para>
/// <para>
/// When the OS repeats a held key, each repeat adds a press edge, without a release edge, to the actions with
/// <see cref="InputActionDefinition.KeyRepeat"/> that the key presses on its own: through a binding that has it as its
/// control, not as a modifier. An action gets one per repeat, however many of its bindings have the key.
/// </para>
/// <para>
/// Only the actions of the contexts in the service's stack count, and an action of any other context reads idle. A change of
/// the stack (<see cref="InputService.PushContext"/>, <see cref="InputService.PopContext"/>) shows from the next frame on.
/// Only the axes in <see cref="InputService.Fixed"/> show it from the next step on, also when that comes before the frame.
/// </para>
/// <para>
/// While an operation of <see cref="InputService.StartRebind"/> listens, every action reads idle, as if the stack were empty,
/// although <see cref="InputService.IsContextActive"/> is still <see langword="true"/> for its contexts. It shows like a
/// change of the stack, and presses and releases from before the call that no step has had yet still reach the next one.
/// </para>
/// <para>
/// A context in the stack hides controls from the ones below it, whether its own actions are pressed or not: those that its
/// actions bind, as a control or a part but not as a modifier. An action with
/// <see cref="InputActionDefinition.PassThrough"/> hides none. A context with
/// <see cref="InputContextDefinition.TextEntry"/> hides every key too, and one with
/// <see cref="InputContextDefinition.BlocksLowerContexts"/> everything. Below, a hidden control reads 0, and that holds for
/// a modifier, the mouse's motion and position, and key repeats too.
/// </para>
/// <para>
/// Get a view once: it belongs to the service, which keeps the same two for its life. Every member throws
/// <see cref="WrongThreadException"/> when called from a thread other than the service's, before it checks the id. An id
/// whose action the current map lacks is valid and reads idle: not pressed, no edges, 0. No member allocates, except when
/// it throws.
/// </para>
/// </remarks>
public sealed class InputView
{
    private readonly InputService _service;
    private readonly InputViewKind _kind;

    /// <summary>Creates a view of a service.</summary>
    /// <param name="service">The service, which owns the view.</param>
    /// <param name="kind">The interval it covers.</param>
    internal InputView(InputService service, InputViewKind kind)
    {
        _service = service;
        _kind = kind;
    }

    /// <summary>
    /// The interval this view covers: <see cref="InputViewKind.Frame"/> for <see cref="InputService.Frame"/>,
    /// <see cref="InputViewKind.FixedStep"/> for <see cref="InputService.Fixed"/>.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    public InputViewKind Kind
    {
        get
        {
            _service.ThrowIfNotOwnerThread("InputView.Kind");
            return _kind;
        }
    }

    /// <summary>Whether an action is pressed at the end of the interval.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> while the action is pressed.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool IsPressed(ButtonAction action) => _service.StateOf(_kind, action, "InputView.IsPressed").IsPressed;

    /// <summary>
    /// Whether an action went from not pressed to pressed in the interval, even if it was released again in it, or got a press
    /// from a key repeat.
    /// </summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> when the interval has at least one press edge.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool WasPressed(ButtonAction action) => _service.StateOf(_kind, action, "InputView.WasPressed").PressCount > 0;

    /// <summary>
    /// Whether an action went from pressed to not pressed in the interval, even if it was pressed again in it.
    /// </summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns><see langword="true"/> when the interval has at least one release edge.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public bool WasReleased(ButtonAction action) => _service.StateOf(_kind, action, "InputView.WasReleased").WasReleased;

    /// <summary>How often an action was pressed in the interval, by key repeats too.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>The number of press edges. It stops at <see cref="int.MaxValue"/>.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public int GetPressCount(ButtonAction action) => _service.StateOf(_kind, action, "InputView.GetPressCount").PressCount;

    /// <summary>How far an action is pressed at the end of the interval, before the press threshold is applied.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>
    /// The absolute value of the action after its processors. Without any it is 1 while a binding is held, otherwise 0. It
    /// can be above 1, and it can be above 0 while the action isn't pressed.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public float GetMagnitude(ButtonAction action) => _service.StateOf(_kind, action, "InputView.GetMagnitude").Magnitude;

    /// <summary>The value of a 1D axis action at the end of the interval.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>
    /// The value after the action's processors. Any range: -1 to 1 from keys and buttons without processors, and window
    /// coordinates or wheel amounts from the mouse.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public float GetValue(Axis1DAction action) => _service.ValueOf(_kind, action.Id, "InputView.GetValue").X;

    /// <summary>The value of a 2D axis action at the end of the interval.</summary>
    /// <param name="action">An id the service gave out.</param>
    /// <returns>
    /// The value after the action's processors, with +X right and +Y down, as in window coordinates. Only the wheel's Y is
    /// the other way round: positive when it is scrolled away from the user. Without a processor, two keys of an
    /// <see cref="CompositeKind.Axis2D"/> make a diagonal longer than 1, which <see cref="ProcessorKind.Normalize"/> cuts.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's.</exception>
    /// <exception cref="ArgumentException"><paramref name="action"/> is default, or another service gave it out.</exception>
    public Vector2 GetValue(Axis2DAction action) => _service.ValueOf(_kind, action.Id, "InputView.GetValue");
}
