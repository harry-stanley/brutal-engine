using System;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

// Listening for the control that a player wants an action on.
public sealed partial class InputService
{
    // The last operation, which can be over. Null before the first.
    private RebindOperation? _rebind;

    /// <summary>
    /// Starts an operation that asks the player for the new control of a slot: the "press the new key" of a settings menu.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Nothing completes an operation yet: it listens until it is cancelled, and the actions read as they do without it.
    /// </para>
    /// <para>
    /// A service has one operation at a time. One that has completed is cancelled when the next one starts.
    /// </para>
    /// <para>
    /// Only a control that reads as a button can be pressed: a key, a mouse button or a step of the wheel. So the slot has to
    /// hold one in the current map, or be a new binding of a <see cref="ActionKind.Button"/> action. A slot that holds a mouse
    /// axis is refused, and so is a new binding of an axis action. Allocates.
    /// </para>
    /// </remarks>
    /// <param name="request">The slot, and how to listen. Copied, its lists too.</param>
    /// <returns>The operation, which listens.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="request"/> or one of its lists is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The slot's action id is default, or another service gave it out. The current map lacks the action, or the slot isn't one
    /// of its slots, or nothing that can be pressed fits it. <see cref="RebindRequest.KeyMode"/> is undefined, or a control in
    /// one of the lists doesn't read as a button. The message says which. Nothing has started, and the last operation is as it
    /// was.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The last operation is still listening, and goes on. The request is checked before this.
    /// </exception>
    public RebindOperation StartRebind(RebindRequest request)
    {
        _owner.ThrowIfNotCurrentThread("InputService.StartRebind");
        ArgumentNullException.ThrowIfNull(request);
        string action = _actions.NameOf(SlotOf(request.Slot.Action, nameof(request)));
        RebindRequest copy = request.CheckedCopy(_map, action, nameof(request));
        if (_rebind?.State == RebindState.Listening)
        {
            throw new InvalidOperationException("Can't start a rebind: the last one is still listening. Cancel it first.");
        }

        _rebind?.Cancel();
        _rebind = new RebindOperation(this, copy);
        return _rebind;
    }
}
