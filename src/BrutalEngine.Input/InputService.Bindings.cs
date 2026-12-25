using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;

namespace BrutalEngine.Input;

// The player's changes to the map's bindings.
public sealed partial class InputService
{
    // The most dropped changes that a log line names.
    private const int MaxNamedChanges = 8;

    // Each slot once, in the order of their first change. Like the bindings in use, it is replaced and never written to.
    private BindingOverride[] _overrides = [];

    /// <summary>
    /// The bindings in use: the current map's with the player's changes on top. Unlike in a map, a slot can be without a control.
    /// </summary>
    internal InputMapDefinition Bindings { get; private set; }

    /// <summary>
    /// Gives a slot another control: what a settings menu calls with one that the player picked from a list. For one that the
    /// player pressed there is <see cref="RebindOperation.Apply"/>, which also deals with the other slots that have it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only the control changes. The binding keeps its modifiers and its processors, and the other parts of a composite their
    /// controls. <see cref="Map"/> doesn't change: the service keeps the change beside it, and <see cref="SetMap"/> puts it on
    /// the new map if it fits there.
    /// </para>
    /// <para>
    /// The slot's <see cref="BindingSlot.Binding"/> can be the number of bindings that the action has, those added before
    /// included. That adds a simple binding after the last one, 16 in all at most, to a <see cref="ActionKind.Button"/> or an
    /// <see cref="ActionKind.Axis1D"/> action. An <see cref="ActionKind.Axis2D"/> action takes only composites, so it can't get
    /// one.
    /// </para>
    /// <para>
    /// The slot takes the controls that the rules of an input map (<see cref="InputMap.Create"/>) allow there, mouse motion
    /// included, but not one of the binding's own modifiers. A part of a <see cref="CompositeKind.Vector2"/> takes only the sort
    /// of control that the map has in it: an amount (<see cref="InputControl.IsDelta"/>) or the mouse's position.
    /// </para>
    /// <para>
    /// A slot that gets another control starts over, and nothing else does. A key or mouse button that is down at the call does
    /// nothing in this slot until it has been released and pressed again, and goes on in the others. The slot no longer reads its
    /// old control: a button that only this held has its release edge in the next <see cref="BeginFrame"/>. Until then
    /// <see cref="Frame"/> keeps what it read, while a <see cref="BeginFixedStep"/> before it already works out the axes with the
    /// new control. The presses and releases that no step has had yet still reach the next one.
    /// </para>
    /// <para>
    /// Motion and wheel amounts belong to the mouse and not to a slot. So in the next fixed step the slot reads all that no
    /// step has had yet through its new control, those from before the call too, and none through the old one.
    /// </para>
    /// <para>
    /// The slot's context now takes the new control away from the contexts below it, unless the action has
    /// <see cref="InputActionDefinition.PassThrough"/>. It no longer takes the old one, unless another slot of it does, or it
    /// takes that anyway: a key with <see cref="InputContextDefinition.TextEntry"/>, everything with
    /// <see cref="InputContextDefinition.BlocksLowerContexts"/> (see <see cref="PushContext"/>). A key or mouse button that the
    /// ones below get back while it is down does nothing there until it has been released and pressed again.
    /// </para>
    /// <para>
    /// An operation of <see cref="StartRebind"/> goes on, whether it listens or has completed. An entry of
    /// <see cref="ApplyUserBindings"/> that the map couldn't take is no longer kept when it is one of this slot
    /// (<see cref="GetUserBindings"/>). Allocates.
    /// </para>
    /// </remarks>
    /// <param name="slot">A slot of an action of the current map.</param>
    /// <param name="control">
    /// The control, or <c>default(InputControl)</c> to leave the slot without one. It can be bound in other slots too.
    /// </param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// The slot's action id is default, or another service gave it out. The current map lacks the action, or the action has no
    /// such slot. Or the slot can't take <paramref name="control"/>, which is checked last. The message says which. Nothing has
    /// changed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The service has at least 4,096 changed slots, the most that a file of bindings has, and this would be one more. Nothing
    /// has changed.
    /// </exception>
    public void SetBinding(BindingSlot slot, InputControl control)
    {
        _owner.ThrowIfNotCurrentThread("InputService.SetBinding");
        (string name, _) = FindChange(slot);
        BindingOverride change = new(name, slot.Binding, slot.Part, control);
        ThrowIf(BindingOverrides.ControlProblem(ActionTable.Find(_map.Definition, name)!, change), nameof(control));
        Change([change]);
    }

    /// <summary>
    /// Takes back what <see cref="SetBinding"/>, <see cref="RebindOperation.Apply"/> or <see cref="ApplyUserBindings"/> changed in
    /// a slot: it has the map's control again.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A binding that was added has no control in the map, so it goes. When others were added after it, it stays without a
    /// control and still counts, so that those keep their index. Behind the map's own bindings an action has the added ones up
    /// to the last that is still changed: when that goes, those without a change right before it go too, and the next one to
    /// add (<see cref="BindingSlot.Binding"/>) has a lower index. An added binding that one of those three has unbound is a
    /// changed one, and one that is there only because a later one was added isn't.
    /// </para>
    /// <para>
    /// A slot that gets another control this way starts over as with <see cref="SetBinding"/>, and nothing else does. A slot
    /// that nobody has changed stays as it is. An operation of <see cref="StartRebind"/> goes on, whether it listens or has
    /// completed. Allocates.
    /// </para>
    /// <para>
    /// An entry of <see cref="ApplyUserBindings"/> for this slot that the map couldn't take is no longer kept
    /// (<see cref="GetUserBindings"/>), also when nobody has changed the slot.
    /// </para>
    /// </remarks>
    /// <param name="slot">A slot of an action of the current map. The one that would add a binding has no change to take back.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ArgumentException">
    /// The slot's action id is default, or another service gave it out. The current map lacks the action, or the action has no
    /// such slot. The message says which. Nothing has changed.
    /// </exception>
    public void ResetBinding(BindingSlot slot)
    {
        _owner.ThrowIfNotCurrentThread("InputService.ResetBinding");
        (string name, int index) = FindChange(slot);
        UserBindingsEntry[] kept = KeptWithout([new(name, slot.Binding, slot.Part, default)]);
        if (index >= 0)
        {
            UseOverrides([.. _overrides[..index], .. _overrides[(index + 1)..]]);
        }

        _keptEntries = kept;
    }

    /// <summary>
    /// Takes back all that <see cref="SetBinding"/>, <see cref="RebindOperation.Apply"/> and <see cref="ApplyUserBindings"/>
    /// changed: every slot has the map's control again, and the bindings that were added are gone. So are the entries that
    /// <see cref="GetUserBindings"/> has although the map couldn't take them.
    /// </summary>
    /// <remarks>
    /// The slots that get another control this way start over as with <see cref="SetBinding"/>, and nothing else does. An
    /// operation of <see cref="StartRebind"/> goes on, whether it listens or has completed. Allocates.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    public void ResetBindings()
    {
        _owner.ThrowIfNotCurrentThread("InputService.ResetBindings");
        if (_overrides.Length > 0)
        {
            UseOverrides([]);
        }

        _keptEntries = [];
    }

    /// <summary>
    /// Replaces the changes to the current map's bindings. Everything is built first, so an exception leaves the old ones.
    /// Doesn't check the thread.
    /// </summary>
    /// <param name="overrides">The changes, each slot once, checked. Kept, not copied.</param>
    internal void UseOverrides(BindingOverride[] overrides)
    {
        InputMapDefinition bindings = BindingOverrides.PutOn(_map.Definition, overrides);
        ActionEvaluator evaluator = new(bindings, _actions);
        evaluator.ContinueFrom(_evaluator, _devices);
        GiveStackTo(evaluator);
        _evaluator = evaluator;
        _overrides = overrides;
        Bindings = bindings;
    }

    // The changes with more of them. One of a slot that is changed already takes the place of the old one.
    private BindingOverride[] With(List<BindingOverride> changes)
    {
        List<BindingOverride> all = [.. _overrides];
        foreach (BindingOverride change in changes)
        {
            int index = all.FindIndex(known => IsSameSlot(known, change));
            if (index >= 0)
            {
                all[index] = change;
            }
            else if (all.Count < UserBindingsJson.MaxOverrides)
            {
                all.Add(change);
            }
            else
            {
                throw new InvalidOperationException("This would change more than 4,096 slots, the most that a player's bindings have.");
            }
        }

        return [.. all];
    }

    private static bool IsSameSlot(BindingOverride one, BindingOverride other) => one with { Control = other.Control } == other;

    private static string Describe(BindingOverride change) => FormattableString.Invariant(
        $"'{InputMessageText.Quote(change.Action)}' binding {change.Binding}{(change.Part == CompositePart.None ? "" : $" part {change.Part}")}");

    private static void ThrowIf(FormattableString? problem, string paramName)
    {
        if (problem is not null)
        {
            throw new ArgumentException($"{FormattableString.Invariant(problem)}.", paramName);
        }
    }

    // The names come from the maps before this one.
    private void LogDropped(BindingOverride[] dropped)
    {
        string names = string.Join(", ", dropped.Take(MaxNamedChanges).Select(Describe));
        string more = dropped.Length > MaxNamedChanges ? $" and {dropped.Length - MaxNamedChanges} more" : "";
        _log.Information($"Dropped the changed bindings that input map '{_map.Name}' can't take: {names}{more}.");
    }

    // The name of a slot's action, and where the slot's change is among the others: negative without one.
    private (string Action, int Index) FindChange(BindingSlot slot)
    {
        string name = _actions.NameOf(SlotOf(slot.Action, nameof(slot)));
        ThrowIf(SlotProblem(name, slot), nameof(slot));
        return (name, Array.FindIndex(_overrides, change => change == new BindingOverride(name, slot.Binding, slot.Part, change.Control)));
    }

    private FormattableString? SlotProblem(string name, BindingSlot slot)
    {
        if (ActionTable.Find(Bindings, name) is not { } action)
        {
            return $"Slot names action '{name}', which input map '{_map.Name}' lacks";
        }

        int count = action.Bindings.Count;
        int last = action.Kind == ActionKind.Axis2D ? count - 1 : Math.Min(count, InputActionRules.MaxBindings - 1);
        return BindingOverrides.SlotProblem(action, slot, last);
    }
}
