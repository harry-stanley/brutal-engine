using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

// Listening for the control that a player wants an action on.
public sealed partial class InputService
{
    // The last operation, which can be over. Null before the first.
    private RebindOperation? _rebind;

    private bool IsListening => _rebind?.State == RebindState.Listening;

    /// <summary>
    /// Starts an operation that asks the player for the new control of a slot: the "press the new key" of a settings menu.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The operation listens in <see cref="BeginFrame"/>, and the first press ends it. One of
    /// <see cref="RebindRequest.CancelControls"/> cancels it, one of <see cref="RebindRequest.ExcludedControls"/> is ignored,
    /// and any other control completes it. A press is a key or mouse button that goes down, or a whole notch of the wheel, to
    /// which a part from before the call counts. What is down at the call has to be released first. Key repeats, motion and
    /// keys that have no control in <see cref="RebindRequest.KeyMode"/> are ignored, but such a key can still cancel.
    /// </para>
    /// <para>
    /// A modifier of the slot's own binding is ignored like an excluded control, a key by its scancode and by its keycode alike.
    /// So for a binding on the left Ctrl key and S the player can press the new key with that Ctrl key or without it. The
    /// right one is a key like any other there.
    /// </para>
    /// <para>
    /// While it listens every action reads idle, as if the context stack were empty: <see cref="Frame"/> keeps what it read
    /// until the next <see cref="BeginFrame"/>, in which a button that was pressed has its release edge.
    /// <see cref="IsKeyDown"/>, <see cref="Mouse"/>, <see cref="Text"/> and the stack go on as always, and a context pushed or
    /// popped meanwhile counts afterwards.
    /// </para>
    /// <para>
    /// <see cref="Fixed"/> keeps what it read until the next <see cref="BeginFixedStep"/>. When that comes before the next
    /// frame, the axes read 0 in it, but a button that was pressed still reads as pressed. Presses and releases from before the
    /// call that no step has had still reach the next one, also while the operation listens.
    /// </para>
    /// <para>
    /// When it ends, a key or mouse button that is down does nothing in any context until it has been released and pressed
    /// again. So the press that ends it triggers no action. What comes after that press in the same batch counts. An event that
    /// turns the wheel on both axes is one press: the notch on X comes first, and that on Y triggers nothing either.
    /// </para>
    /// <para>
    /// Motion and wheel amounts from the time it listens reach no axis, not in a later step either, and the notch that ends it
    /// is among them. So a list that scrolls with the wheel stays where it is. Motion from before the call that no step has had
    /// still reaches the next step, unless that comes while it listens, when it is dropped.
    /// </para>
    /// <para>
    /// <see cref="Rebase"/>, <see cref="MarkBatchesSkipped"/> and a lost focus don't end it. Don't listen while a context for
    /// text (<see cref="InputContextDefinition.TextEntry"/>) is on top of the stack: the key that is pressed can type there.
    /// </para>
    /// <para>
    /// The operation changes no binding until <see cref="RebindOperation.Apply"/>. A service has one at a time: one that has
    /// completed and isn't applied is cancelled when the next one starts.
    /// </para>
    /// <para>
    /// Only a control that reads as a button can be pressed: a key, a mouse button or a step of the wheel. So the slot has to
    /// hold one in the current map, whatever <see cref="SetBinding"/> has put there, or be a binding of a
    /// <see cref="ActionKind.Button"/> action that the map doesn't have: a new one, or one that is there
    /// already because the player added it or a later one. A slot that holds a mouse axis in the map is refused, and so is such
    /// a binding of an axis action. Allocates.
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
        RebindRequest copy = request.CheckedCopy(_map, Bindings, action, nameof(request));
        if (_rebind?.State == RebindState.Listening)
        {
            throw new InvalidOperationException("Can't start a rebind: the last one is still listening. Cancel it first.");
        }

        // First the new one: without the memory for it, one that has completed keeps its control.
        IReadOnlyList<InputBinding> bindings = ActionTable.Find(Bindings, action)!.Bindings;
        RebindOperation next = new(this, copy, copy.Slot.Binding < bindings.Count ? bindings[copy.Slot.Binding].Modifiers : []);
        _rebind?.Cancel();
        _rebind = next;
        GiveStackTo(_evaluator);
        return next;
    }

    /// <summary>
    /// The other slots that have a control, in the context of a slot's action and in the order of the bindings in use. Allocates
    /// only when there are any, because the press that completes an operation asks for them. Doesn't check the thread.
    /// </summary>
    /// <param name="slot">The slot, of an action that the current map has. It can name a binding that isn't there.</param>
    /// <param name="control">The control, not <c>default</c>.</param>
    /// <returns>The slots, in a list that nothing can write to.</returns>
    internal IReadOnlyList<BindingSlot> ConflictsOf(BindingSlot slot, InputControl control)
    {
        List<BindingSlot>? conflicts = null;
        IReadOnlyList<InputActionDefinition> actions = ActionsBeside(_actions.NameOf(slot.Action.Slot));
        for (int a = 0; a < actions.Count; a++)
        {
            _ = _actions.TryFind(actions[a].Name, out ushort action, out ActionKind kind);
            for (int b = 0; b < actions[a].Bindings.Count; b++)
            {
                // A simple binding is one slot, without a part.
                InputBinding binding = actions[a].Bindings[b];
                bool isSimple = binding.Composite == CompositeKind.None;
                for (int p = 0; p < (isSimple ? 1 : binding.Parts.Count); p++)
                {
                    CompositeControl part = isSimple ? new(CompositePart.None, binding.Control) : binding.Parts[p];
                    BindingSlot other = new(new(action, _token, kind), b, part.Part);
                    if (part.Control == control && other != slot)
                    {
                        (conflicts ??= []).Add(other);
                    }
                }
            }
        }

        return conflicts is null ? [] : [.. conflicts];
    }

    /// <summary>
    /// Gives a slot a control, and deals with the other slots that have it. All of them change or, after an exception, none.
    /// Doesn't check the thread.
    /// </summary>
    /// <param name="slot">
    /// A slot of the current map, or one that a binding would add: also one behind bindings that are missing, up to index 15.
    /// </param>
    /// <param name="control">A control that it can take.</param>
    /// <param name="resolution">What happens to the others.</param>
    /// <returns>The others, as <see cref="ConflictsOf"/> finds them before the change.</returns>
    /// <exception cref="InvalidOperationException">More than 4,096 slots would be changed.</exception>
    internal IReadOnlyList<BindingSlot> ApplyRebind(BindingSlot slot, InputControl control, RebindResolution resolution)
    {
        IReadOnlyList<BindingSlot> conflicts = ConflictsOf(slot, control);
        List<BindingOverride> changes = [ChangeOf(slot, control)];
        if (resolution != RebindResolution.KeepConflicts)
        {
            changes.AddRange(conflicts.Select(conflict => ChangeOf(conflict, default)));
        }

        if (resolution == RebindResolution.Swap && conflicts.Count > 0)
        {
            IReadOnlyList<InputBinding> bindings = ActionTable.Find(Bindings, changes[0].Action)!.Bindings;
            InputControl before = slot.Binding < bindings.Count ? BindingOverrides.ControlOf(bindings[slot.Binding], slot.Part) : default;
            BindingOverride first = changes[1] with { Control = before };
            if (before == control)
            {
                changes.RemoveAt(1); // it keeps what it has, so the player hasn't changed it
            }
            else if (BindingOverrides.ControlProblem(ActionTable.Find(_map.Definition, first.Action)!, first) is null)
            {
                changes[1] = first;
            }
        }

        UseOverrides(With(changes));
        return conflicts;

        BindingOverride ChangeOf(BindingSlot slot, InputControl control) => new(_actions.NameOf(slot.Action.Slot), slot.Binding, slot.Part, control);
    }

    /// <summary>
    /// Gives the actions their controls back when the operation has stopped listening, also between two events of a batch. Only
    /// what moves after this reaches an axis. Doesn't check the thread.
    /// </summary>
    internal void StopListening()
    {
        _devices.ClearAmounts();
        GiveStackTo(_evaluator);
    }

    // The actions of the context that has an action, with the bindings in use. Allocates nothing.
    private IReadOnlyList<InputActionDefinition> ActionsBeside(string name)
    {
        for (int c = 0; c < Bindings.Contexts.Count; c++)
        {
            IReadOnlyList<InputActionDefinition> actions = Bindings.Contexts[c].Actions;
            for (int a = 0; a < actions.Count; a++)
            {
                if (actions[a].Name == name)
                {
                    return actions;
                }
            }
        }

        return [];
    }
}
