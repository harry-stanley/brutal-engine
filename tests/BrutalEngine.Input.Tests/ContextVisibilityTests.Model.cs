using System;
using System.Collections.Generic;
using System.Linq;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// Random maps, stacks and input against a model that works with the names of controls: the design note's four rules, walked
// from the top of the stack, and a set of what each context ignores.
public sealed partial class ContextVisibilityTests
{
    // The first five can be held. The keys A and B are pressed under the keycodes a and b.
    private static readonly string[] _pool =
        ["key:A", "keycode:a", "key:B", "keycode:b", "mouse:Left", "mouse-wheel:Y+", "mouse-wheel:Y", "mouse-delta:X"];

    // By the first number of a step. The last three change the stack or run a fixed step.
    private static readonly string[] _calls =
        ["A", "A", "B", "mouse:Left", "wheel=0,1", "move=2,0", "~A/a", "~A/a", "~A/a", "~A/a", "", "push", "push", "push", "pop", "pop", "step", "step"];

    // Three contexts, each with an action on about half of the controls, some of them with a modifier.
    [Fact]
    public void RandomStacks_MatchTheWalk()
    {
        (int lost, int ignored, int halves, int repeats) = (0, 0, 0, 0);
        Gen.Select(
            Gen.Int[0, 127].Array[3 * _pool.Length], Gen.Int[0, 9].Array[3], Gen.Select(Gen.Int[0, _calls.Length - 1], Gen.Int[0, 1]).Array[1, 60])
        .Sample((actions, kinds, steps) =>
        {
            ModelContext[] contexts = [.. kinds.Select((kind, i) => new ModelContext(
                $"c{i}", TextEntry: kind == 0, BlocksLower: kind == 1, ActionsOf(i, actions.AsSpan(i * _pool.Length, _pool.Length))))];
            ButtonRig rig = new(MapOf([.. contexts.Select(Definition)]));
            Model model = new(contexts);
            string[] names = [.. contexts.SelectMany(context => context.Actions).Select(action => action.Name)];
            foreach ((int index, int pick) in steps)
            {
                string call = _calls[index];
                int[] others = [.. Enumerable.Range(0, 3).Except(model.Stack)];
                if (call is "push" or "pop")
                {
                    if (call == "push" ? others.Length == 0 : model.Stack.Length == 0)
                    {
                        continue;
                    }

                    int context = call == "push" ? others[pick % others.Length] : model.Stack[^1];
                    rig.Call($"{call} c{context}");
                    model.Change(call == "push" ? [.. model.Stack, context] : model.Stack[..^1]);
                }
                else if (call == "step")
                {
                    rig.Call(call);
                    model.Step();
                }
                else
                {
                    // A control's name is a press or a release of it, whichever is next.
                    string events = call switch
                    {
                        "A" or "B" => model.IsDown(call) ? $"-{call}" : $"+{call}/{call.ToLowerInvariant()}",
                        "mouse:Left" => model.IsDown(call) ? $"-{call}" : $"+{call}",
                        _ => call,
                    };
                    rig.Frame(events);
                    model.Frame(events);
                }

                Assert.Equal(names.Select(name => (name, model.FrameReads[name])), names.Select(name => (name, rig[name])));
                Assert.Equal(names.Select(name => (name, model.FixedReads[name])), names.Select(name => (name, rig.Fixed(name))));
            }

            lost += model.Lost;
            ignored += model.Ignored;
            halves += model.Halves;
            repeats += model.HalfRepeats;
        }, iter: 800, threads: 1);

        Assert.True(
            lost > 100 && ignored > 100 && halves > 100 && repeats > 10,
            $"{lost} buttons lost to a context above, {ignored} held controls ignored, {halves} of them half a key, {repeats} repeats of the other half");
    }

    // One number for each control. Its bits are: there is an action, it passes through, it counts repeats, and the modifier,
    // which there is when the control of that number can be held. The key A is the one that repeats, so its actions count them.
    private static ModelAction[] ActionsOf(int context, ReadOnlySpan<int> numbers)
    {
        List<ModelAction> actions = [];
        for (int control = 0; control < numbers.Length; control++)
        {
            int modifier = numbers[control] >> 3;
            if ((numbers[control] & 1) != 0)
            {
                actions.Add(new(
                    $"c{context}.{control}", context, _pool[control], modifier < 5 && modifier != control ? _pool[modifier] : null,
                    PassThrough: (numbers[control] & 2) != 0, Repeats: control < 2 || (control < 6 && (numbers[control] & 4) != 0)));
            }
        }

        return [.. actions];
    }

    private static InputContextDefinition Definition(ModelContext context) => new()
    {
        Name = context.Name,
        TextEntry = context.TextEntry,
        BlocksLowerContexts = context.BlocksLower,
        Actions = [.. context.Actions.Select(action =>
            (action.IsAxis ? Axis(action.Name, action.Binding) : Button(action.Name, action.Binding)) with { PassThrough = action.PassThrough, KeyRepeat = action.Repeats })],
    };

    // The four rules of the design note, in their order.
    private static HashSet<(int Context, string Control)> Walk(ModelContext[] contexts, int[] stack)
    {
        HashSet<(int Context, string Control)> seen = [];
        HashSet<string> blocked = [];
        foreach (int context in Enumerable.Reverse(stack))
        {
            seen.UnionWith(_pool.Except(blocked).Select(control => (context, control)));
            blocked.UnionWith(contexts[context].Actions.Where(action => !action.PassThrough).Select(action => action.Control));
            blocked.UnionWith(_pool.Where(control => contexts[context].TextEntry && control.StartsWith("key", StringComparison.Ordinal)));
            blocked.UnionWith(_pool.Where(_ => contexts[context].BlocksLower));
        }

        return seen;
    }

    private sealed record ModelAction(string Name, int Context, string Control, string? Modifier, bool PassThrough, bool Repeats)
    {
        public string Binding => Modifier is null ? Control : $"{Modifier} {Control}";

        public bool IsAxis => Control is "mouse-wheel:Y" or "mouse-delta:X";
    }

    private sealed record ModelContext(string Name, bool TextEntry, bool BlocksLower, ModelAction[] Actions);

    private sealed class Model
    {
        private readonly ModelContext[] _contexts;
        private readonly ModelAction[] _actions;
        private readonly HashSet<string> _down = [];
        private readonly HashSet<string> _pressed = [];
        private readonly Dictionary<string, (int Presses, bool WasReleased)> _pendingEdges = [];
        private HashSet<(int Context, string Control)> _seen;
        private HashSet<(int Context, string Control)> _ignored = [];
        private float _pendingMotion;
        private float _pendingWheel;

        public Model(ModelContext[] contexts)
        {
            _contexts = contexts;
            _actions = [.. contexts.SelectMany(context => context.Actions)];
            _seen = Walk(contexts, Stack);
            FrameReads = _actions.ToDictionary(action => action.Name, action => action.IsAxis ? "0" : "idle");
            FixedReads = new(FrameReads);
        }

        public int[] Stack { get; private set; } = [0];

        public Dictionary<string, string> FrameReads { get; }

        public Dictionary<string, string> FixedReads { get; }

        public int Lost { get; private set; }

        public int Ignored { get; private set; }

        public int Halves { get; private set; }

        public int HalfRepeats { get; private set; }

        public bool IsDown(string input) => _down.Contains(ControlsOf(input)[0]);

        // What a context gets to see while it is held, it ignores.
        public void Change(int[] stack)
        {
            Stack = stack;
            HashSet<(int Context, string Control)> seen = Walk(_contexts, stack);
            (int Context, string Control)[] shown = [.. seen.Except(_seen).Where(entry => _down.Contains(entry.Control))];
            _ignored.UnionWith(shown);
            _seen = seen;
            Ignored += shown.Length;
            Halves += shown.Count(entry => HasOtherHalf(entry.Context, entry.Control));
        }

        // One event at most: a press of a key is that of its scancode and of its keycode.
        public void Frame(string input)
        {
            HashSet<string> heldBefore = [.. _actions.Where(IsHeld).Select(action => action.Name)];
            string[] controls = input.Length > 0 && input[0] is '+' or '-' or '~' ? ControlsOf(input[1..]) : [];
            if (input.StartsWith('+'))
            {
                _down.UnionWith(controls);
            }
            else if (input.StartsWith('-'))
            {
                _down.ExceptWith(controls);
                _ignored = [.. _ignored.Where(entry => !controls.Contains(entry.Control))];
            }

            (float motion, float wheel) = (input == "move=2,0" ? 2f : 0f, input == "wheel=0,1" ? 1f : 0f);
            _pendingMotion += motion;
            _pendingWheel += wheel;
            foreach (ModelAction action in _actions)
            {
                FrameReads[action.Name] = action.IsAxis ? Text(Amount(action, motion, wheel)) : FrameOf(action, heldBefore.Contains(action.Name));
            }

            string FrameOf(ModelAction action, bool wasHeld)
            {
                bool isHeld = IsHeld(action);
                bool isRepeated = input.StartsWith('~') && action.Repeats && isHeld && controls.Contains(action.Control);
                bool isNotch = wheel != 0f && action.Control == "mouse-wheel:Y+" && Amount(action, 1f, 1f) != 0f;
                bool isLost = _pressed.Contains(action.Name) && !wasHeld;
                int presses = (isHeld && !wasHeld) || isRepeated || isNotch ? 1 : 0;
                bool wasReleased = isLost || (wasHeld && !isHeld) || isNotch;
                Lost += isLost ? 1 : 0;
                HalfRepeats += isRepeated && HasOtherHalf(action.Context, action.Control, isIgnored: true) ? 1 : 0;
                _ = isHeld ? _pressed.Add(action.Name) : _pressed.Remove(action.Name);
                (int pendingPresses, bool isReleasePending) = _pendingEdges.GetValueOrDefault(action.Name);
                _pendingEdges[action.Name] = (pendingPresses + presses, isReleasePending || wasReleased);
                return Text(isHeld, presses, isHeld ? 1f : 0f, wasReleased);
            }
        }

        public void Step()
        {
            foreach (ModelAction action in _actions)
            {
                bool isPressed = _pressed.Contains(action.Name);
                (int presses, bool wasReleased) = _pendingEdges.GetValueOrDefault(action.Name);
                FixedReads[action.Name] = action.IsAxis
                    ? Text(Amount(action, _pendingMotion, _pendingWheel))
                    : Text(isPressed, presses, isPressed ? 1f : 0f, wasReleased);
            }

            _pendingEdges.Clear();
            (_pendingMotion, _pendingWheel) = (0f, 0f);
        }

        private static string[] ControlsOf(string input) =>
            input[0] is 'A' or 'B' ? [$"key:{input[0]}", $"keycode:{char.ToLowerInvariant(input[0])}"] : [input];

        // Whether the key's other control is one that the context sees and ignores, or sees and doesn't ignore.
        private bool HasOtherHalf(int context, string control, bool isIgnored = false)
        {
            string? other = control switch { "key:A" => "keycode:a", "keycode:a" => "key:A", "key:B" => "keycode:b", "keycode:b" => "key:B", _ => null };
            return other is not null && _seen.Contains((context, other)) && _ignored.Contains((context, other)) == isIgnored;
        }

        private bool Counts(int context, string control) =>
            _down.Contains(control) && _seen.Contains((context, control)) && !_ignored.Contains((context, control));

        private bool HasModifier(ModelAction action) => action.Modifier is not { } modifier || Counts(action.Context, modifier);

        private bool IsHeld(ModelAction action) => Counts(action.Context, action.Control) && HasModifier(action);

        private float Amount(ModelAction action, float motion, float wheel) =>
            _seen.Contains((action.Context, action.Control)) && HasModifier(action) ? (action.Control == "mouse-delta:X" ? motion : wheel) : 0f;
    }
}
