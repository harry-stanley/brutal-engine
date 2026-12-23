using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>
/// Works out the state of one map's actions: its buttons at every key and mouse button that goes down or up, every key
/// repeat and every notch of the wheel, and its axes once at the end of a frame and once at a fixed step.
/// </summary>
/// <remarks>
/// <para>
/// Every key and mouse button that the map uses, as a control of a binding or as a modifier, has a count of what holds it.
/// That is one at most, but for a keycode, which several keys can be pressed under at once. After a change, the button
/// actions that use one of its controls are evaluated from these counts. No other button can have changed.
/// </para>
/// <para>
/// Only a press that the evaluator is told of counts. A key or mouse button that was already down when it was created, or
/// at the last <see cref="Rebase"/>, is masked: it holds no control, its release only takes the mask off, and it has to be
/// pressed again to count. Nothing has to be kept about it for that, so a mask can't outlive its key.
/// </para>
/// <para>
/// A notch of the wheel holds its control only while the buttons that use it are evaluated. So the control is up again
/// before anything else is, the axes included.
/// </para>
/// <para>
/// A control reads 0 in a context that doesn't see it (<see cref="ContextVisibility"/>), so the actions of a context outside
/// the stack are idle. When the stack changes, the buttons are evaluated again at the start of the next frame, which
/// releases those that have lost what held them.
/// </para>
/// <para>
/// A context that gets to see a control while it is held ignores it until it is released. A control has a bit for each
/// context that ignores it. A keycode's control can have several presses, and a new one counts, so each press has these bits
/// too: a context ignores the control when it ignores every press that holds it. They are about the keycode alone. The
/// control of the key itself has one press at most, and can be seen by other contexts.
/// </para>
/// <para>
/// When a slot of a binding gets another control, a new evaluator goes on where the old one was
/// (<see cref="ContinueFrom"/>). Only that slot starts over: it ignores the presses made before the change, which other slots
/// with the same control still read. So presses are numbered, and each part of a binding has the number of the last one it
/// ignores.
/// </para>
/// <para>
/// There are two sets of results: the frame's, and the last fixed step's. A frame's edges and amounts are also added to what
/// is pending, which the next fixed step takes over whole. The levels are the same in both: the step copies the buttons as
/// they are, and evaluates the axes again, with the pending amounts.
/// </para>
/// <para>
/// Not thread-safe: its service uses it on one thread. Only the constructor allocates. The arrays hold no references and
/// never grow.
/// </para>
/// </remarks>
internal sealed class ActionEvaluator
{
    // How far below a whole notch a sum still counts as it: parts such as 1/120 aren't exact in binary, so all of a notch's
    // parts can add up to slightly less than 1.
    private const float NotchTolerance = 1f / 1024f;

    // The most parts of a binding: the four of an Axis2D composite.
    private const int MaxParts = 4;

    // The map's distinct controls in ascending order, each packed by Pack. The index in here identifies a control below.
    private readonly ulong[] _controls;

    // By control: how many keys or mouse buttons hold it, the newest press among theirs, what it reads, the contexts that
    // ignore that, and the button actions that use it. A control that nothing holds is never ignored.
    private readonly int[] _holders;
    private readonly long[] _newestPress;
    private readonly float[] _amounts;
    private readonly ulong[] _ignoredBy;
    private readonly IndexLists<int> _buttonsOf;

    // By binding: the controls of its modifiers, its parts with their controls, and its processors. Then MaxParts numbers for
    // each: the last press that the part ignores.
    private readonly IndexLists<int> _modifiersOf;
    private readonly IndexLists<(CompositePart Part, int Control)> _partsOf;
    private readonly IndexLists<InputProcessor> _bindingProcessorsOf;
    private readonly long[] _ignoredUpTo;

    // By action, which is its slot in the service's action table. One that the map lacks has no context and no bindings here,
    // so it never changes and reads idle. An axis action has no state in the arrays of states, and a button no value in those
    // of values. A context is a bit here and below: 1 shifted by its place in the map, which has 64 at most.
    private readonly ulong[] _contextOf;
    private readonly IndexLists<int> _bindingsOf;
    private readonly IndexLists<InputProcessor> _actionProcessorsOf;
    private readonly bool[] _is2D;
    private readonly float[] _thresholds;
    private readonly ButtonState[] _states;
    private readonly Vector2[] _values;
    private readonly ButtonState[] _fixedStates;
    private readonly Vector2[] _fixedValues;

    // What no fixed step has had yet. Only the edges of the states count.
    private readonly ButtonState[] _pendingEdges;
    private Vector2 _pendingMotion;
    private Vector2 _pendingWheel;

    // The slots of the map's buttons, of those with KeyRepeat, and of its axis actions.
    private readonly int[] _buttons;
    private readonly int[] _repeating;
    private readonly int[] _axes;

    // The scancodes, then the mouse buttons: whether the key or button is down through a press that counted, and for such a
    // press its number, the control of its keycode and the contexts that ignore it there.
    private readonly bool[] _isCounted = new bool[InputDevices.ScancodeCount + (int)MouseButton.X2 + 1];
    private readonly long[] _pressOf = new long[InputDevices.ScancodeCount + (int)MouseButton.X2 + 1];
    private readonly ulong[] _pressIgnoredBy = new ulong[InputDevices.ScancodeCount + (int)MouseButton.X2 + 1];
    private readonly int[] _keycodeControls = new int[InputDevices.ScancodeCount + (int)MouseButton.X2 + 1];

    // The number of the last press, a notch of the wheel among them. The first is 1.
    private long _lastPress;

    // By AxisComponent: the part of a notch that the wheel has turned so far, negative the other way.
    private readonly float[] _partialNotches = new float[2];

    private readonly ContextVisibility _visibility;
    private bool _isStackChanged;

    /// <summary>
    /// Creates an evaluator for an empty stack, with every action idle and every key and button that is down masked.
    /// </summary>
    /// <param name="map">
    /// The map's definition with the bindings in use. A slot without a control has one that nothing holds: <c>default</c>.
    /// </param>
    /// <param name="table">The service's action table, which has the map's actions.</param>
    public ActionEvaluator(InputMapDefinition map, ActionTable table)
    {
        _contextOf = new ulong[table.Count];
        _is2D = new bool[table.Count];
        _thresholds = new float[table.Count];
        _states = new ButtonState[table.Count];
        _values = new Vector2[table.Count];
        _fixedStates = new ButtonState[table.Count];
        _fixedValues = new Vector2[table.Count];
        _pendingEdges = new ButtonState[table.Count];
        _controls = [.. ActionTable.ActionsOf(map).SelectMany(action => action.Bindings).SelectMany(ControlsOf).Distinct().Order()];
        _holders = new int[_controls.Length];
        _newestPress = new long[_controls.Length];
        _amounts = new float[_controls.Length];
        _ignoredBy = new ulong[_controls.Length];
        _visibility = new ContextVisibility(map, _controls);

        List<int> axes = [];
        List<int> repeating = [];
        List<(int Control, int Action)> buttonsOf = [];
        List<int> buttons = [];
        List<(int Action, int Binding)> bindings = [];
        List<(int Action, InputProcessor Processor)> actionProcessors = [];
        List<(int Binding, int Control)> modifiers = [];
        List<(int Binding, (CompositePart Part, int Control) Part)> parts = [];
        List<(int Binding, InputProcessor Processor)> bindingProcessors = [];
        foreach (InputActionDefinition action in ActionTable.ActionsOf(map))
        {
            _ = table.TryFind(action.Name, out ushort slot, out _);
            _is2D[slot] = action.Kind == ActionKind.Axis2D;
            _thresholds[slot] = action.PressThreshold;
            actionProcessors.AddRange(action.Processors.Select(processor => ((int)slot, processor)));
            if (action.Kind == ActionKind.Button)
            {
                buttons.Add(slot);
                buttonsOf.AddRange(action.Bindings.SelectMany(ControlsOf).Distinct().Select(control => (IndexOf(control), (int)slot)));
            }
            else
            {
                axes.Add(slot);
            }

            if (action.KeyRepeat)
            {
                repeating.Add(slot);
            }

            foreach (InputBinding binding in action.Bindings)
            {
                int index = bindings.Count;
                bindings.Add((slot, index));
                modifiers.AddRange(binding.Modifiers.Select(control => (index, IndexOf(Pack(control)))));
                parts.AddRange(PartsOf(binding).Select(part => (index, (part.Part, IndexOf(Pack(part.Control))))));
                bindingProcessors.AddRange(binding.Processors.Select(processor => (index, processor)));
            }
        }

        foreach ((int place, InputContextDefinition context) in map.Contexts.Index())
        {
            foreach (InputActionDefinition action in context.Actions)
            {
                _ = table.TryFind(action.Name, out ushort slot, out _);
                _contextOf[slot] = 1UL << place;
            }
        }

        _buttons = [.. buttons];
        _repeating = [.. repeating];
        _axes = [.. axes];
        _buttonsOf = new(_controls.Length, buttonsOf);
        _bindingsOf = new(table.Count, bindings);
        _actionProcessorsOf = new(table.Count, actionProcessors);
        _modifiersOf = new(bindings.Count, modifiers);
        _partsOf = new(bindings.Count, parts);
        _bindingProcessorsOf = new(bindings.Count, bindingProcessors);
        _ignoredUpTo = new long[bindings.Count * MaxParts];
    }

    /// <summary>
    /// Goes on where another evaluator is that has other controls in some slots: with its results, what is pending, and the keys
    /// and mouse buttons that count. A slot whose control is another one now, or that is new, ignores those that are down. The
    /// buttons are worked out again at the start of the next frame, once <see cref="SetStack"/> has given this one the stack.
    /// </summary>
    /// <param name="old">
    /// The other one, of the same map and action table. It isn't changed. An action has the same bindings in both, but for their
    /// controls and for simple ones at the end.
    /// </param>
    /// <param name="devices">What is down, by which keycode, and where the mouse is.</param>
    public void ContinueFrom(ActionEvaluator old, InputDevices devices)
    {
        old._states.CopyTo(_states, 0);
        old._values.CopyTo(_values, 0);
        old._fixedStates.CopyTo(_fixedStates, 0);
        old._fixedValues.CopyTo(_fixedValues, 0);
        old._pendingEdges.CopyTo(_pendingEdges, 0);
        old._partialNotches.CopyTo(_partialNotches, 0);
        old._isCounted.CopyTo(_isCounted, 0);
        old._pressOf.CopyTo(_pressOf, 0);
        old._pressIgnoredBy.CopyTo(_pressIgnoredBy, 0);
        _pendingMotion = old._pendingMotion;
        _pendingWheel = old._pendingWheel;
        _lastPress = old._lastPress;
        SetAmounts(ControlKind.MousePosition, devices.Mouse.Position);

        // The old one knows a keycode only when it had a control for it.
        for (int source = 0; source < _isCounted.Length; source++)
        {
            bool isKey = source < InputDevices.ScancodeCount;
            if (_isCounted[source])
            {
                _keycodeControls[source] = isKey ? IndexOf(Pack(ControlKind.Keycode, devices.KeycodeOf((Scancode)source).Value)) : -1;
                Hold(
                    IndexOf(isKey ? Pack(ControlKind.Key, (uint)source) : Pack(ControlKind.MouseButton, (uint)(source - InputDevices.ScancodeCount))),
                    isDown: true,
                    _pressOf[source]);
                Hold(_keycodeControls[source], isDown: true, _pressOf[source]);
            }
        }

        for (int control = 0; control < _controls.Length; control++)
        {
            int before = old.IndexOf(_controls[control]);
            if (before >= 0)
            {
                _ignoredBy[control] = old._ignoredBy[before];
                _visibility.ContinueFrom(control, old._visibility, before);
            }
        }

        for (int action = 0; action < _states.Length; action++)
        {
            IgnorePressesInChangedParts(old, _bindingsOf[action], old._bindingsOf[action]);
        }
    }

    /// <summary>
    /// Takes a new stack: from now on a context reads the controls it sees in it, but for those it hasn't seen before and that
    /// are held. The results keep what they have until they are worked out again, and what is pending stays.
    /// </summary>
    /// <param name="places">The places of the stack's contexts in the map, the bottom first.</param>
    public void SetStack(ReadOnlySpan<int> places)
    {
        _visibility.Update(places);
        _isStackChanged = true;
        for (int control = 0; control < _holders.Length; control++)
        {
            _ignoredBy[control] |= _holders[control] > 0 ? _visibility.ShownTo(control) : 0;
        }

        for (int key = 0; key < InputDevices.ScancodeCount; key++)
        {
            if (_isCounted[key] && _keycodeControls[key] >= 0)
            {
                _pressIgnoredBy[key] |= _visibility.ShownTo(_keycodeControls[key]);
            }
        }
    }

    /// <summary>
    /// Starts a frame: forgets the edges of the frame before, keeps the levels, and releases the buttons that a change of the
    /// stack has taken their controls from.
    /// </summary>
    public void BeginFrame()
    {
        foreach (ref ButtonState state in _states.AsSpan())
        {
            state.ClearEdges();
        }

        if (_isStackChanged)
        {
            _isStackChanged = false;
            foreach (int action in _buttons)
            {
                _states[action].Update(MagnitudeOf(action, _bindingsOf[action]), _thresholds[action]);
            }
        }
    }

    /// <summary>The number that stands for a control in here.</summary>
    /// <param name="control">The control.</param>
    /// <returns>Its kind in the upper half and its code in the lower.</returns>
    internal static ulong Pack(InputControl control) => Pack(control.Kind, control.Code);

    /// <summary>The kind of a control, from its number.</summary>
    /// <param name="control">The number.</param>
    /// <returns>The kind.</returns>
    internal static ControlKind KindOf(ulong control) => (ControlKind)(control >> 32);

    /// <summary>The controls of a binding, without its modifiers.</summary>
    /// <param name="binding">The binding.</param>
    /// <returns>Its parts. A simple binding is its control as the only one, X, which is where a scalar goes.</returns>
    internal static IEnumerable<CompositeControl> PartsOf(InputBinding binding) =>
        binding.Composite == CompositeKind.None ? [new(CompositePart.X, binding.Control)] : binding.Parts;

    /// <summary>The state of a button action: after the last change, or as the last fixed step took it.</summary>
    /// <param name="kind">Which of the two.</param>
    /// <param name="slot">The action's slot in the table: one it had when the evaluator was created.</param>
    /// <returns>The state, idle when the map has no such button.</returns>
    public ButtonState StateOf(InputViewKind kind, int slot) =>
        (kind == InputViewKind.FixedStep ? _fixedStates : _states)[slot];

    /// <summary>
    /// The value of an axis action after the last <see cref="EndFrame"/> or the last <see cref="BeginFixedStep"/>.
    /// </summary>
    /// <param name="kind">Which of the two.</param>
    /// <param name="slot">The action's slot in the table: one it had when the evaluator was created.</param>
    /// <returns>The value, a 1D axis's in X. Zero when the map has no such axis.</returns>
    public Vector2 ValueOf(InputViewKind kind, int slot) => (kind == InputViewKind.FixedStep ? _fixedValues : _values)[slot];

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

    /// <summary>
    /// Adds a press to each button action with <see cref="InputActionDefinition.KeyRepeat"/> that the key alone presses: the
    /// key is a binding's control, not one of its modifiers, and that binding reaches the threshold. A masked key adds none,
    /// and neither does a control of the key that the action's context doesn't see or ignores.
    /// </summary>
    /// <param name="scancode">A key that is down.</param>
    /// <param name="keycode">The keycode of its press.</param>
    public void RepeatKey(Scancode scancode, Keycode keycode)
    {
        if (!_isCounted[(int)scancode])
        {
            return;
        }

        int key = IndexOf(Pack(ControlKind.Key, (uint)scancode));
        int secondKey = IndexOf(Pack(ControlKind.Keycode, keycode.Value));
        foreach (int action in _repeating)
        {
            // The magnitude says whether the control counts. For a keycode that can be another key's doing.
            bool isKeycodeIgnored = (_pressIgnoredBy[(int)scancode] & _contextOf[action]) != 0;
            ReadOnlySpan<int> bindings = _bindingsOf[action];
            for (int i = 0; i < bindings.Length; i++)
            {
                int control = _partsOf[bindings[i]][0].Control;
                bool isRepeated = control == key || (control == secondKey && !isKeycodeIgnored);
                isRepeated &= _pressOf[(int)scancode] > _ignoredUpTo[bindings[i] * MaxParts];
                if (isRepeated && MagnitudeOf(action, bindings.Slice(i, 1)) >= _thresholds[action])
                {
                    _states[action].AddPresses(1);
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Gathers the wheel's amounts, and presses and releases the matching wheel step for every whole notch. An amount one way
    /// forgets the part of a notch gathered the other way.
    /// </summary>
    /// <param name="amounts">The amounts of one event, both finite.</param>
    /// <returns>The whole notches that it completed on each axis, negative the other way.</returns>
    public Vector2 TurnWheel(Vector2 amounts) => new(TurnWheel(AxisComponent.X, amounts.X), TurnWheel(AxisComponent.Y, amounts.Y));

    /// <summary>
    /// Ends a frame, after its last event: evaluates the axis actions, from the keys and mouse buttons as they are now and
    /// from the mouse, and keeps the frame's edges and amounts for the next fixed step.
    /// </summary>
    /// <param name="motion">The motion of the frame, added up.</param>
    /// <param name="wheel">The wheel amounts of the frame, added up.</param>
    /// <param name="position">The pointer's last position.</param>
    public void EndFrame(Vector2 motion, Vector2 wheel, Vector2 position)
    {
        SetAmounts(ControlKind.MousePosition, position);
        EvaluateAxes(motion, wheel, _values);
        _pendingMotion += motion;
        _pendingWheel += wheel;
        for (int action = 0; action < _states.Length; action++)
        {
            _pendingEdges[action].AddEdgesOf(in _states[action]);
        }
    }

    /// <summary>
    /// Starts a fixed step: it gets the pending edges and amounts, which are none after that, and the levels as they are.
    /// </summary>
    public void BeginFixedStep()
    {
        EvaluateAxes(_pendingMotion, _pendingWheel, _fixedValues);
        _pendingMotion = Vector2.Zero;
        _pendingWheel = Vector2.Zero;
        for (int action = 0; action < _states.Length; action++)
        {
            ref ButtonState state = ref _fixedStates[action];
            state = _states[action];
            state.ClearEdges();
            state.AddEdgesOf(in _pendingEdges[action]);
            _pendingEdges[action] = default;
        }
    }

    /// <summary>
    /// Starts over: masks every key and mouse button that is down, forgets the edges, what is pending and the parts of a
    /// notch, and evaluates every action for both results from what is left, without an edge.
    /// </summary>
    /// <param name="position">The pointer's position.</param>
    public void Rebase(Vector2 position)
    {
        Array.Clear(_isCounted);
        Array.Clear(_holders);
        Array.Clear(_amounts);
        Array.Clear(_ignoredBy);
        Array.Clear(_partialNotches);
        Array.Clear(_pendingEdges);
        _pendingMotion = Vector2.Zero;
        _pendingWheel = Vector2.Zero;

        // With nothing held every button reads 0. An axis can still read the position.
        Array.Clear(_states);
        Array.Clear(_fixedStates);
        SetAmounts(ControlKind.MousePosition, position);
        EvaluateAxes(Vector2.Zero, Vector2.Zero, _values);
        EvaluateAxes(Vector2.Zero, Vector2.Zero, _fixedValues);
    }

    private static ulong Pack(ControlKind kind, uint code) => ((ulong)kind << 32) | code;

    private static IEnumerable<ulong> ControlsOf(InputBinding binding) =>
        PartsOf(binding).Select(part => part.Control).Concat(binding.Modifiers).Select(Pack);

    private static Vector2 Process(ReadOnlySpan<InputProcessor> processors, Vector2 value, bool is2D) =>
        is2D ? ProcessorMath.Run(processors, value) : new(ProcessorMath.Run(processors, value.X), 0f);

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
        _pressIgnoredBy[source] = 0;
        _keycodeControls[source] = secondControl;
        _pressOf[source] = isDown ? ++_lastPress : 0;
        Hold(control, isDown, _lastPress);
        Hold(secondControl, isDown, _lastPress);
        if (!isDown && secondControl >= 0 && _holders[secondControl] > 0)
        {
            LeaveToHolders(secondControl);
        }

        EvaluateButtonsOf(control);
        EvaluateButtonsOf(secondControl);
    }

    // For the control of a keycode, which other keys still hold.
    private void LeaveToHolders(int control)
    {
        _ignoredBy[control] = ulong.MaxValue;
        _newestPress[control] = 0;
        for (int key = 0; key < InputDevices.ScancodeCount; key++)
        {
            if (_isCounted[key] && _keycodeControls[key] == control)
            {
                _ignoredBy[control] &= _pressIgnoredBy[key];
                _newestPress[control] = Math.Max(_newestPress[control], _pressOf[key]);
            }
        }
    }

    // A part keeps what it ignores while its control is the same.
    private void IgnorePressesInChangedParts(ActionEvaluator old, ReadOnlySpan<int> bindings, ReadOnlySpan<int> oldBindings)
    {
        for (int i = 0; i < bindings.Length; i++)
        {
            for (int part = 0; part < _partsOf[bindings[i]].Length; part++)
            {
                bool isSame = i < oldBindings.Length
                    && old._controls[old._partsOf[oldBindings[i]][part].Control] == _controls[_partsOf[bindings[i]][part].Control];
                _ignoredUpTo[(bindings[i] * MaxParts) + part] = isSame ? old._ignoredUpTo[(oldBindings[i] * MaxParts) + part] : _lastPress;
            }
        }
    }

    // Whatever changes, a new press counts in every context, and so does a control that nothing holds.
    private void Hold(int control, bool isDown, long press)
    {
        if (control >= 0)
        {
            _ignoredBy[control] = 0;
            _holders[control] += isDown ? 1 : -1;
            _newestPress[control] = Math.Max(_newestPress[control], press);
            _amounts[control] = _holders[control] > 0 ? 1f : 0f;
        }
    }

    private void EvaluateAxes(Vector2 motion, Vector2 wheel, Vector2[] values)
    {
        SetAmounts(ControlKind.MouseDelta, motion);
        SetAmounts(ControlKind.MouseWheel, wheel);
        foreach (int action in _axes)
        {
            values[action] = Evaluate(action, _bindingsOf[action]);
        }
    }

    private void SetAmounts(ControlKind kind, Vector2 amounts)
    {
        SetAmount(IndexOf(Pack(kind, (uint)AxisComponent.X)), amounts.X);
        SetAmount(IndexOf(Pack(kind, (uint)AxisComponent.Y)), amounts.Y);
    }

    private void SetAmount(int control, float amount)
    {
        if (control >= 0)
        {
            _amounts[control] = amount;
        }
    }

    private void EvaluateButtonsOf(int control)
    {
        if (control < 0)
        {
            return;
        }

        foreach (int action in _buttonsOf[control])
        {
            _states[action].Update(MagnitudeOf(action, _bindingsOf[action]), _thresholds[action]);
        }
    }

    private float TurnWheel(AxisComponent component, float amount)
    {
        ref float partial = ref _partialNotches[(int)component];
        float turned = MathF.Sign(partial) == -MathF.Sign(amount) ? amount : partial + amount;
        float notches = MathF.Truncate(turned + MathF.CopySign(NotchTolerance, turned));
        partial = MathF.Abs(turned) > MathF.Abs(notches) ? turned - notches : 0f;
        int control = IndexOf(Pack(InputControl.ForMouseWheelStep(component, notches < 0f)));
        if (notches != 0f && control >= 0)
        {
            Hold(control, isDown: true, ++_lastPress);
            foreach (int action in _buttonsOf[control])
            {
                float magnitude = MagnitudeOf(action, _bindingsOf[action]);
                _states[action].Pulse(magnitude, _thresholds[action], int.CreateSaturating(MathF.Abs(notches)));
            }

            Hold(control, isDown: false, _lastPress);
        }

        return notches;
    }

    private float MagnitudeOf(int button, ReadOnlySpan<int> bindings) => MathF.Abs(Evaluate(button, bindings).X);

    // The value of the binding with the largest magnitude after its own processors, through the action's processors.
    private Vector2 Evaluate(int action, ReadOnlySpan<int> bindings)
    {
        bool is2D = _is2D[action];
        Vector2 largest = Vector2.Zero;
        float largestMagnitude = 0f;
        foreach (int binding in bindings)
        {
            Vector2 value = Process(_bindingProcessorsOf[binding], ReadBinding(binding, _contextOf[action]), is2D);
            float magnitude = is2D ? ProcessorMath.Length(value) : MathF.Abs(value.X);
            if (magnitude > largestMagnitude)
            {
                largest = value;
                largestMagnitude = magnitude;
            }
        }

        return Process(_actionProcessorsOf[action], largest, is2D);
    }

    private float Read(int control, ulong context) =>
        (_visibility.SeenBy(control) & ~_ignoredBy[control] & context) != 0 ? _amounts[control] : 0f;

    private Vector2 ReadBinding(int binding, ulong context)
    {
        foreach (int modifier in _modifiersOf[binding])
        {
            if (Read(modifier, context) == 0f)
            {
                return Vector2.Zero;
            }
        }

        Vector2 value = Vector2.Zero;
        ReadOnlySpan<(CompositePart Part, int Control)> parts = _partsOf[binding];
        for (int i = 0; i < parts.Length; i++)
        {
            // Only what is held can be ignored: motion, the wheel's amounts and the position have no press.
            (CompositePart part, int control) = parts[i];
            bool isIgnored = _holders[control] > 0 && _newestPress[control] <= _ignoredUpTo[(binding * MaxParts) + i];
            float amount = isIgnored ? 0f : Read(control, context);
            value += part switch
            {
                CompositePart.Negative or CompositePart.Left => new(-amount, 0f),
                CompositePart.Up => new(0f, -amount),
                CompositePart.Down or CompositePart.Y => new(0f, amount),
                _ => new(amount, 0f), // Positive, Right and X
            };
        }

        return value;
    }
}
