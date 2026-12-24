using System.Collections.Generic;
using System.Numerics;
using BrutalEngine.Core;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// One "press the new key" of a settings menu, started by <see cref="InputService.StartRebind"/>. Read <see cref="State"/>
/// after each <see cref="InputService.BeginFrame"/>.
/// </summary>
/// <remarks>
/// <para>
/// It listens until the player presses something, or until it is cancelled. <see cref="InputService.StartRebind"/> has the
/// rules. The operation reports the control and changes no binding: <see cref="InputService.SetBinding"/> does.
/// </para>
/// <para>
/// A service has one operation at a time. <see cref="InputService.SetMap"/> cancels it, and so does the next
/// <see cref="InputService.StartRebind"/> once it is <see cref="RebindState.Completed"/>.
/// </para>
/// <para>
/// Threading: it belongs to the service's owner thread. Every member throws <see cref="WrongThreadException"/> when called from
/// another one. No member allocates, except when it throws.
/// </para>
/// </remarks>
public sealed class RebindOperation
{
    private readonly InputService _service;
    private readonly RebindRequest _request;
    private readonly IReadOnlyList<InputControl> _modifiers;
    private RebindState _state;
    private InputControl _control;

    /// <summary>Creates an operation that listens. Doesn't check the thread.</summary>
    /// <param name="service">The service it belongs to.</param>
    /// <param name="request">The request, checked, with lists of its own.</param>
    /// <param name="modifiers">The modifiers of the slot's binding, which it can't have as its control. Kept, not copied.</param>
    internal RebindOperation(InputService service, RebindRequest request, IReadOnlyList<InputControl> modifiers)
    {
        _service = service;
        _request = request;
        _modifiers = modifiers;
    }

    /// <summary>
    /// What was asked for: a copy of the request given to <see cref="InputService.StartRebind"/>, with copies of its lists.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public RebindRequest Request
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.Request");
            return _request;
        }
    }

    /// <summary>How far the operation is.</summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public RebindState State
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.State");
            return _state;
        }
    }

    /// <summary>
    /// The control that the player pressed while the operation is <see cref="RebindState.Completed"/>, and
    /// <c>default(InputControl)</c> in every other state.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public InputControl Control
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.Control");
            return _control;
        }
    }

    /// <summary>
    /// Ends the operation: a listening one stops listening, and a completed one forgets its control. Does nothing when it is
    /// cancelled already.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public void Cancel()
    {
        _service.ThrowIfNotOwnerThread("RebindOperation.Cancel");
        End(RebindState.Cancelled, default);
    }

    /// <summary>Takes a new press of a key. Doesn't check the thread, like the others below.</summary>
    /// <param name="scancode">The key, one that <see cref="InputDevices"/> tracks.</param>
    /// <param name="keycode">The keycode of the press.</param>
    internal void PressKey(Scancode scancode, Keycode keycode)
    {
        // Not every key has both: a scancode can be without a member, and a keycode 0.
        InputControl key = InputControl.IsKeyScancode(scancode) ? InputControl.ForKey(scancode) : default;
        InputControl letter = keycode.Value != 0 ? InputControl.ForKeycode(keycode) : default;
        bool isByLetter = _request.KeyMode == RebindKeyMode.Keycode;
        Press(isByLetter ? letter : key, isByLetter ? key : letter);
    }

    /// <summary>Takes a turn of the wheel: the first whole notch that isn't excluded, X before Y.</summary>
    /// <param name="notches">The whole notches of one event, negative the other way.</param>
    internal void TurnWheel(Vector2 notches)
    {
        TurnWheel(AxisComponent.X, notches.X);
        TurnWheel(AxisComponent.Y, notches.Y);
    }

    /// <summary>Takes a press while the operation listens, and does nothing otherwise.</summary>
    /// <param name="control">The control that completes it, or default when the press has none.</param>
    /// <param name="otherName">Another control of the same press, which the lists can name.</param>
    internal void Press(InputControl control, InputControl otherName = default)
    {
        if (_state != RebindState.Listening)
        {
            return;
        }

        if (Has(_request.CancelControls, control, otherName))
        {
            End(RebindState.Cancelled, default);
        }
        else if (control != default && !Has(_modifiers, control, otherName) && !Has(_request.ExcludedControls, control, otherName))
        {
            End(RebindState.Completed, control);
        }
    }

    // The lists never have default in them.
    private static bool Has(IReadOnlyList<InputControl> list, InputControl control, InputControl otherName)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == control || list[i] == otherName)
            {
                return true;
            }
        }

        return false;
    }

    private void TurnWheel(AxisComponent component, float notches)
    {
        if (notches != 0f)
        {
            Press(InputControl.ForMouseWheelStep(component, notches < 0f));
        }
    }

    private void End(RebindState state, InputControl control)
    {
        // One that is over never reaches the service, where another one can be listening by now.
        bool wasListening = _state == RebindState.Listening;
        _state = state;
        _control = control;
        if (wasListening)
        {
            _service.StopListening();
        }
    }
}
