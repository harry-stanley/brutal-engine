using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// Works out the state of one map's button actions from the keys and mouse buttons that go down and up.
/// </summary>
/// <remarks>
/// <para>
/// Every control the map's buttons use, as a binding's own control or as a modifier, counts the keys and mouse buttons
/// that hold it. That is one at most, but for a keycode, which several keys can be pressed under at once. After a change,
/// the actions that use one of its controls are evaluated from these counts. No other action can have changed.
/// </para>
/// <para>
/// Only a press that the evaluator is told of counts. A key or mouse button that was already down when it was created is
/// masked: it holds no control, its release only takes the mask off, and it has to be pressed again to count. Nothing has
/// to be carried over from one evaluator to the next for that, so a mask can't outlive its key.
/// </para>
/// <para>
/// Not thread-safe: its service uses it on one thread. Only the constructor allocates. The arrays hold no references and
/// never grow.
/// </para>
/// </remarks>
internal sealed class ActionEvaluator
{
    // The map's distinct controls in ascending order, each packed by Pack. The index in here identifies a control below.
    private readonly ulong[] _controls;
    private readonly int[] _holders;

    // By control: the actions that use it. By action: its bindings. By binding: its control and its modifiers.
    private readonly IndexLists _actionsOf;
    private readonly IndexLists _bindingsOf;
    private readonly IndexLists _controlsOf;

    // By action, which is its slot in the service's action table. An axis action and one that the map lacks have no
    // bindings here, so they never change and read idle.
    private readonly float[] _thresholds;
    private readonly ButtonState[] _states;

    // The scancodes, then the mouse buttons: whether the key or button is down through a press that counted.
    private readonly bool[] _isCounted = new bool[InputDevices.ScancodeCount + (int)MouseButton.X2 + 1];

    /// <summary>Creates an evaluator with every action idle and every key and button that is down masked.</summary>
    /// <param name="map">The map.</param>
    /// <param name="table">The service's action table, which has the map's actions.</param>
    public ActionEvaluator(InputMap map, ActionTable table)
    {
        _thresholds = new float[table.Count];
        _states = new ButtonState[table.Count];
        List<(int Action, int Binding)> bindings = [];
        List<(int Binding, ulong Control)> uses = [];
        foreach (InputActionDefinition action in ActionTable.ActionsOf(map).Where(action => action.Kind == ActionKind.Button))
        {
            _ = table.TryFind(action.Name, out ushort slot, out _);
            _thresholds[slot] = action.PressThreshold;
            foreach (InputBinding binding in action.Bindings)
            {
                int index = bindings.Count;
                bindings.Add((slot, index));
                uses.Add((index, Pack(binding.Control.Kind, binding.Control.Code)));
                uses.AddRange(binding.Modifiers.Select(modifier => (index, Pack(modifier.Kind, modifier.Code))));
            }
        }

        _controls = [.. uses.Select(use => use.Control).Distinct().Order()];
        _holders = new int[_controls.Length];
        _bindingsOf = new(table.Count, bindings);
        _controlsOf = new(bindings.Count, [.. uses.Select(use => (use.Binding, IndexOf(use.Control)))]);
        _actionsOf = new(
            _controls.Length, [.. uses.Select(use => (IndexOf(use.Control), bindings[use.Binding].Action)).Distinct()]);
    }

    /// <summary>Forgets every action's edges and keeps the levels: the start of a frame.</summary>
    public void ClearEdges()
    {
        foreach (ref ButtonState state in _states.AsSpan())
        {
            state.ClearEdges();
        }
    }

    /// <summary>The state of an action after the last change.</summary>
    /// <param name="slot">The action's slot in the table: one it had when the evaluator was created.</param>
    /// <returns>The state, idle when the map has no such button.</returns>
    public ButtonState StateOf(int slot) => _states[slot];

    /// <summary>Takes a key's change into account.</summary>
    /// <param name="scancode">The key, one that <see cref="InputDevices"/> tracks.</param>
    /// <param name="keycode">The keycode of its press, for the release too.</param>
    /// <param name="isDown"><see langword="true"/> when the key went down.</param>
    public void ChangeKey(Scancode scancode, Keycode keycode, bool isDown) =>
        Change(
            (int)scancode,
            IndexOf(Pack(ControlKind.Key, (uint)scancode)),
            IndexOf(Pack(ControlKind.Keycode, keycode.Value)), // no binding has keycode 0, the unknown one
            isDown);

    /// <summary>Takes a mouse button's change into account.</summary>
    /// <param name="button">The button, one with a member.</param>
    /// <param name="isDown"><see langword="true"/> when the button went down.</param>
    public void ChangeButton(MouseButton button, bool isDown) =>
        Change(InputDevices.ScancodeCount + (int)button, IndexOf(Pack(ControlKind.MouseButton, (uint)button)), -1, isDown);

    private static ulong Pack(ControlKind kind, uint code) => ((ulong)kind << 32) | code;

    // Negative when no binding uses the control.
    private int IndexOf(ulong control) => _controls.AsSpan().BinarySearch(control);

    // Both controls change before any action is evaluated, so no action sees one event half applied. Evaluating an action
    // that uses both a second time changes nothing.
    private void Change(int source, int control, int secondControl, bool isDown)
    {
        if (isDown == _isCounted[source])
        {
            return; // the release of a masked key or button
        }

        _isCounted[source] = isDown;
        Hold(control, isDown);
        Hold(secondControl, isDown);
        EvaluateActionsOf(control);
        EvaluateActionsOf(secondControl);
    }

    private void Hold(int control, bool isDown)
    {
        if (control >= 0)
        {
            _holders[control] += isDown ? 1 : -1;
        }
    }

    private void EvaluateActionsOf(int control)
    {
        if (control < 0)
        {
            return;
        }

        foreach (int action in _actionsOf[control])
        {
            float magnitude = 0;
            foreach (int binding in _bindingsOf[action])
            {
                magnitude = Math.Max(magnitude, Read(binding));
            }

            _states[action].Update(magnitude, _thresholds[action]);
        }
    }

    private float Read(int binding)
    {
        foreach (int control in _controlsOf[binding])
        {
            if (_holders[control] == 0)
            {
                return 0;
            }
        }

        return 1;
    }
}
