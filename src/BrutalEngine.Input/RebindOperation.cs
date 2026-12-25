using System;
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
/// rules. Once it is <see cref="RebindState.Completed"/>, <see cref="Control"/> has what was pressed and
/// <see cref="Conflicts"/> the other slots with that control. It has changed no binding by then: a menu can show both and ask
/// the player, and <see cref="Apply"/> changes the bindings.
/// </para>
/// <para>
/// A service has one operation at a time. <see cref="InputService.SetMap"/> and <see cref="InputService.ApplyUserBindings"/>
/// cancel it, and so does the next <see cref="InputService.StartRebind"/> once it is <see cref="RebindState.Completed"/>. One
/// that is <see cref="RebindState.Applied"/> stays as it is.
/// </para>
/// <para>
/// Threading: it belongs to the service's owner thread. Every member throws <see cref="WrongThreadException"/> when called from
/// another one. No member allocates, except <see cref="Apply"/>, and when it throws.
/// </para>
/// </remarks>
public sealed class RebindOperation
{
    private readonly InputService _service;
    private readonly RebindRequest _request;
    private readonly IReadOnlyList<InputControl> _modifiers;
    private RebindState _state;
    private InputControl _control;
    private IReadOnlyList<BindingSlot> _conflicts = [];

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
    /// The control that the player pressed, while the operation is <see cref="RebindState.Completed"/> or
    /// <see cref="RebindState.Applied"/>, and <c>default(InputControl)</c> in every other state.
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
    /// The conflicts: the other slots that have <see cref="Control"/> too, in the context of the slot's action. Those of the
    /// action itself are among them. Empty unless the operation is <see cref="RebindState.Completed"/> or
    /// <see cref="RebindState.Applied"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// They are looked for when the operation completes, and again by <see cref="Apply"/>, because the bindings can have changed
    /// meanwhile. So an applied operation has those that <see cref="Apply"/> found and dealt with.
    /// </para>
    /// <para>
    /// They are in the order of the map: by action, then by binding, those that the player added last, then by part.
    /// </para>
    /// <para>
    /// Only the controls count, and not the modifiers: S alone and S with Ctrl are a conflict, and one press can trigger both.
    /// Nor does a control count that is a modifier somewhere. A key by its scancode and one by its keycode are never a conflict,
    /// also when it is the same key now, because that changes with the keyboard layout.
    /// </para>
    /// <para>A list of its own, which nothing can write to and which later changes of the bindings leave as it is.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public IReadOnlyList<BindingSlot> Conflicts
    {
        get
        {
            _service.ThrowIfNotOwnerThread("RebindOperation.Conflicts");
            return _conflicts;
        }
    }

    /// <summary>
    /// Ends the operation: a listening one stops listening, and a completed one forgets its control and the conflicts. Does
    /// nothing when it is cancelled or applied already.
    /// </summary>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    public void Cancel()
    {
        _service.ThrowIfNotOwnerThread("RebindOperation.Cancel");
        if (_state != RebindState.Applied)
        {
            End(RebindState.Cancelled, default, []);
        }
    }

    /// <summary>Gives the slot the control that the player pressed, and does what the player decided with the conflicts.</summary>
    /// <remarks>
    /// <para>
    /// The slots change as with <see cref="InputService.SetBinding"/>, all at once. Each slot that gets another control starts
    /// over, so the key that the player pressed does nothing there while it is still down. Each slot that this gives a control or
    /// takes one from counts as changed by the player. <see cref="InputService.ResetBinding"/> brings the map's control back
    /// there, and not one that the player had set before.
    /// </para>
    /// <para>
    /// What counts is how the bindings are now, not at the press: which slots are conflicts, and for
    /// <see cref="RebindResolution.Swap"/> the control that the slot has. If the slot was in an added binding that is gone, the
    /// binding is added again, after ones without a control where some are missing in between.
    /// </para>
    /// <para>Allocates.</para>
    /// </remarks>
    /// <param name="resolution">What happens to the conflicts. It makes no difference when there are none.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the service's owner thread.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="resolution"/> is undefined. This is checked before the state.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The operation isn't <see cref="RebindState.Completed"/>. Or more than 4,096 slots would be changed, the most that a
    /// player's bindings have: then <see cref="RebindResolution.KeepConflicts"/>, which changes only one, can still fit. No
    /// binding has changed, and the operation is as it was.
    /// </exception>
    public void Apply(RebindResolution resolution)
    {
        _service.ThrowIfNotOwnerThread("RebindOperation.Apply");
        if (resolution is not (RebindResolution.KeepConflicts or RebindResolution.UnbindConflicts or RebindResolution.Swap))
        {
            throw new ArgumentOutOfRangeException(nameof(resolution), resolution, "The resolution must be KeepConflicts, UnbindConflicts or Swap.");
        }

        if (_state != RebindState.Completed)
        {
            throw new InvalidOperationException($"Can't apply a rebind that is {_state}: only one that is Completed has a control to give.");
        }

        // Both still fit: another map would have cancelled the operation.
        _conflicts = _service.ApplyRebind(_request.Slot, _control, resolution);
        _state = RebindState.Applied;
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
            End(RebindState.Cancelled, default, []);
        }
        else if (control != default && !Has(_modifiers, control, otherName) && !Has(_request.ExcludedControls, control, otherName))
        {
            End(RebindState.Completed, control, _service.ConflictsOf(_request.Slot, control));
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

    private void End(RebindState state, InputControl control, IReadOnlyList<BindingSlot> conflicts)
    {
        // One that is over never reaches the service, where another one can be listening by now.
        bool wasListening = _state == RebindState.Listening;
        _state = state;
        _control = control;
        _conflicts = conflicts;
        if (wasListening)
        {
            _service.StopListening();
        }
    }
}
