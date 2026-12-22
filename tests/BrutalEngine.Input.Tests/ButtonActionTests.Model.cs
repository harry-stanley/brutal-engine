using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class ButtonActionTests
{
    private const int Maps = 3;

    // Four buttons, a 1D axis and a 2D axis.
    private static readonly string[] _names = ["fire", "jump", "save", "aim", "steer", "move"];

    // Few keys, buttons and keycodes, so that bindings share controls and two keys often have one keycode.
    private static readonly string[] _controls =
    [
        "key:W", "key:Z", "key:Lctrl", "keycode:w", "keycode:z", "mouse:Left", "mouse:Right", "mouse-wheel:Y+", "mouse-wheel:X-",
    ];

    private static readonly string[] _mouse =
        ["mouse-delta:X", "mouse-delta:Y", "mouse-wheel:X", "mouse-wheel:Y", "mouse-position:X", "mouse-position:Y"];

    // Mostly none, or few buttons would ever be pressed. The last makes an X of 1 infinite, and that times 0 not a number.
    private static readonly string[] _processors =
    [
        .. Enumerable.Repeat("", 10), "invert=1,0", "scale=0.25,-2", "scale=0.5,1 invert=0,1", "normalize", "deadzone=0.2,0.8",
        "scale=0.7,0.7 deadzone=0.1,0.9", "scale=3e38,1 scale=3,2 scale=0,1 normalize",
    ];

    // The fourth is almost a notch, as 120 times 1/120 is, and the last two add up to such a sum: 0.99999994.
    private static readonly Vector2[] _steps =
        [new(1, 0), new(-0.5f, 0.25f), new(0.25f, -2), new(-0.9999999f, 0.9999999f), new(-0.175f, 0.175f), new(-0.825f, 0.825f)];

    private static readonly Scancode[] _keys = [Scancode.W, Scancode.Z, Scancode.Lctrl];
    private static readonly MouseButton[] _buttons = [MouseButton.Left, MouseButton.Right];

    // Presses more often than releases, and the window's events least, or little would ever be held. One press in five is a
    // repeat.
    private static readonly PlatformEventKind[] _kinds =
    [
        .. Enumerable.Repeat(PlatformEventKind.KeyDown, 8), .. Enumerable.Repeat(PlatformEventKind.KeyUp, 5),
        .. Enumerable.Repeat(PlatformEventKind.MouseButtonDown, 4), .. Enumerable.Repeat(PlatformEventKind.MouseButtonUp, 2),
        PlatformEventKind.MouseMotion, .. Enumerable.Repeat(PlatformEventKind.MouseWheel, 3),
        PlatformEventKind.WindowFocusLost, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowRestored,
    ];

    // What the samples have to come across. The rarest of these is in about 50 of the 2,000.
    private static readonly string[] _reach =
    [
        "two bindings held", "the same binding twice", "modifiers held", "a control as its own modifier", "the same modifier twice",
        "a keycode held by two keys", "a release under another keycode",
        "a release by the focus", "a release by a restore", "a release by a skip",
        "a map set under a pressed action", "a dropped action", "a map without a button", "a map set without the focus",
        "a map set with a skip pending", "a rebase under a pressed action", "a masked key released", "a masked key beside a pressed action",
        "a release by the focus, masked", "a release by a restore, masked", "a release by a skip, masked",
        "a map with axes only", "a button below its threshold", "an axis with a choice", "an axis with a tie",
        "a notch", "a notch while pressed", "a notch from a sum below 1", "a part of a notch forgotten",
        "a repeat", "a repeat of a key that isn't enough", "a repeat, masked",
    ];

    // Up to 12 frames of up to 8 events. One in five comes after a skipped batch, one in five after a new map, and one in 15
    // after a rebase. A binding can name a control twice, which asks for no second key, and an action can have a binding
    // twice. An axis takes any mix of the bindings its kind allows.
    [Fact]
    public void RandomInput_MatchesModel()
    {
        Gen<string> genControls = Pick(_controls).Array[1, 3].Select(controls => string.Join(' ', controls));
        var gen1D = Gen.OneOf(genControls, Pick(_mouse), Composite("axis1d", _controls, 2));
        var gen2D = Gen.OneOf(
            Composite("axis2d", _controls, 4), Composite("vector2", _mouse[..4], 2), Composite("vector2", _mouse[4..], 2));
        var genMap = Gen.Select(
            Bindings([""], genControls).Array[0, 3].Array[4],
            Bindings(["", "", .. _controls], gen1D).Array[1, 3],
            Bindings(["", "", .. _controls], gen2D).Array[1, 3],
            Pick(_processors).Array[_names.Length],
            Gen.Int[0, 99].Array[_names.Length],
            (buttons, steer, move, processors, order) => buttons.Select((bindings, i) => ButtonRig.Button(_names[i], bindings))
                .Append(ButtonRig.Axis("steer", steer)).Append(ButtonRig.Axis("move", move))
                .Select((action, i) => action with
                {
                    Processors = ButtonRig.Processors(processors[i]),
                    KeyRepeat = action.Kind == ActionKind.Button && order[i] % 2 == 0,
                })
                .OrderBy(action => order[Array.IndexOf(_names, action.Name)]).ToArray());
        Gen<Event[]> genEvents = Gen.Select(
            Pick(_kinds), Pick(_keys), Pick(['w', 'z', '\0']), Pick(_buttons), Gen.Int[0, 4], Pick(_steps),
            (kind, key, keycode, button, repeat, step) => new Event(kind, key, keycode, button, repeat == 0, step)).Array[0, 8];
        var genFrame = Gen.Select(genEvents, Gen.Int[0, 4], Gen.Int[0, (5 * Maps) - 1], Gen.Int[0, _names.Length]);
        Dictionary<string, int> reached = [];

        Gen.Select(genMap.Array[Maps], genFrame.Array[1, 12]).Sample((maps, frames) =>
        {
            ButtonRig rig = new(ButtonRig.Map(maps[0]));
            Model model = new(maps[0]);
            foreach ((Event[] events, int skip, int map, int count) in frames)
            {
                if (skip == 0)
                {
                    rig.Service.MarkBatchesSkipped();
                }

                // The map can lack some of the names, or all of them.
                if (map < Maps)
                {
                    rig.Service.SetMap(ButtonRig.Map(maps[map][..count]));
                    model.SetMap(maps[map][..count], isSkipPending: skip == 0);
                    AssertSame();
                }
                else if (map == Maps)
                {
                    rig.Service.Rebase();
                    model.Rebase();
                    AssertSame();
                }

                InputBatch batch = new InputBatch(64).In(_window);
                Array.ForEach(events, e => e.AddTo(batch));
                rig.Frame(batch);
                model.Frame(events, skip == 0);
                AssertSame();
            }

            lock (reached)
            {
                model.Reached.ForEach(what => reached[what] = reached.GetValueOrDefault(what) + 1);
            }

            void AssertSame()
            {
                Assert.Equal(_names.Select(model.Read), _names.Select(name => rig[name]));
                Assert.Equal(_keys.Where(model.IsDown), _keys.Where(rig.Service.IsKeyDown));
            }
        }, iter: 2000);

        Assert.All(_reach, what => Assert.True(reached.GetValueOrDefault(what) >= 10, $"{what}: {reached.GetValueOrDefault(what)}"));

        static Gen<string> Composite(string kind, string[] controls, int parts) =>
            Pick(controls).Array[parts].Select(picked => $"{kind}={string.Join(',', picked)}");

        static Gen<string> Bindings(string[] modifiers, Gen<string> controls) =>
            Gen.Select(Pick(modifiers), controls, Pick(_processors), (m, c, p) => $"{m} {c} {p}");
    }

    private static Gen<T> Pick<T>(T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    private readonly record struct Event(
        PlatformEventKind Kind, Scancode Key, char Keycode, MouseButton Button, bool IsRepeat, Vector2 Step)
    {
        public void AddTo(InputBatch batch) => _ = Kind switch
        {
            PlatformEventKind.KeyDown => batch.Down(Key, Keycode, IsRepeat),
            PlatformEventKind.KeyUp => batch.Up(Key, Keycode),
            PlatformEventKind.MouseButtonDown => batch.Down(Button),
            PlatformEventKind.MouseButtonUp => batch.Up(Button),
            PlatformEventKind.MouseMotion => batch.Motion(Step.X, Step.Y, Step.Y, Step.X),
            PlatformEventKind.MouseWheel => batch.Wheel(Step.X, Step.Y),
            _ => batch.Add(Kind),
        };
    }

    // The rules of the design note in their plainest form: what is held is a list of names, and every action of the map is
    // worked out from it again after every event. A scalar is a 2D value whose Y is 0.
    private sealed class Model(InputActionDefinition[] map)
    {
        // By key or button: the controls it holds, and whether it was already down when the map was set.
        private readonly Dictionary<string, (string[] Controls, bool IsMasked)> _held = [];
        private readonly Dictionary<string, (bool IsPressed, int Presses, float Magnitude, bool WasReleased)> _reads = [];
        private readonly Dictionary<string, Vector2> _values = [];
        private readonly Dictionary<string, float> _notches = []; // by wheel step: the part of a notch gathered
        private InputActionDefinition[] _map = map;
        private bool _isFocused = true;
        private Vector2 _motion;
        private Vector2 _wheel;
        private Vector2 _position;

        public List<string> Reached { get; } = [];

        public bool IsDown(Scancode key) => _held.ContainsKey($"key:{key}");

        public string Read(string name)
        {
            Vector2 value = _values.GetValueOrDefault(name);
            (bool isPressed, int presses, float magnitude, bool wasReleased) = _reads.GetValueOrDefault(name);
            return name switch
            {
                "steer" => ButtonRig.Text(value.X),
                "move" => ButtonRig.Text(value),
                _ => ButtonRig.Text(isPressed, presses, magnitude, wasReleased),
            };
        }

        public void SetMap(InputActionDefinition[] map, bool isSkipPending)
        {
            bool isPressed = _reads.Values.Any(read => read.IsPressed);
            Reach("a map set under a pressed action", isPressed);
            Reach("a map without a button", isPressed && map.Length == 0);
            Reach("a map set with a skip pending", isPressed && isSkipPending);
            Reach("a map set without the focus", !_isFocused);
            Reach("a map with axes only", map.Length > 0 && map.All(action => action.Kind != ActionKind.Button));
            Reach("a dropped action", _reads.Any(read => read.Value.IsPressed && map.All(action => action.Name != read.Key)));
            _map = map;
            Rebase();
        }

        public void Rebase()
        {
            Reach("a rebase under a pressed action", _reads.Values.Any(read => read.IsPressed));
            _reads.Clear();
            _values.Clear();
            _notches.Clear();
            foreach (string source in _held.Keys.ToArray())
            {
                _held[source] = (_held[source].Controls, true);
            }

            _motion = _wheel = Vector2.Zero;
            EvaluateAxes();
        }

        public void Frame(Event[] events, bool wasSkipped)
        {
            foreach (string name in _reads.Keys.ToArray())
            {
                _reads[name] = (_reads[name].IsPressed, 0, _reads[name].Magnitude, false);
            }

            _motion = _wheel = Vector2.Zero;

            if (wasSkipped)
            {
                _isFocused = true;
                ReleaseEverything("a release by a skip");
            }

            Array.ForEach(events, Step);
            EvaluateAxes();
        }

        private void EvaluateAxes()
        {
            foreach (InputActionDefinition axis in _map.Where(action => action.Kind != ActionKind.Button))
            {
                _values[axis.Name] = ValueOf(axis);
            }
        }

        private void Step(Event e)
        {
            string key = $"key:{e.Key}";
            string button = $"mouse:{e.Button}";
            switch (e.Kind)
            {
                case PlatformEventKind.KeyDown when _isFocused && !e.IsRepeat:
                    _ = _held.TryAdd(key, (e.Keycode == '\0' ? [key] : [key, $"keycode:{e.Keycode}"], false));
                    break;
                case PlatformEventKind.KeyDown when _isFocused && _held.TryGetValue(key, out (string[] Controls, bool IsMasked) down):
                    Reach("a repeat, masked", down.IsMasked);
                    Array.ForEach(_map, action => Repeat(action, down.IsMasked ? [] : down.Controls));
                    break;
                case PlatformEventKind.KeyUp when _held.Remove(key, out (string[] Controls, bool IsMasked) up):
                    Reach("a release under another keycode", !up.IsMasked && up.Controls.Length == 2 && up.Controls[1][^1] != e.Keycode);
                    Reach("a masked key released", up.IsMasked);
                    break;
                case PlatformEventKind.MouseButtonDown when _isFocused:
                    _ = _held.TryAdd(button, ([button], false));
                    break;
                case PlatformEventKind.MouseButtonUp:
                    _ = _held.Remove(button);
                    break;
                case PlatformEventKind.MouseMotion when _isFocused:
                    _motion += e.Step;
                    _position = new(e.Step.Y, e.Step.X);
                    break;
                case PlatformEventKind.MouseWheel when _isFocused:
                    _wheel += e.Step;
                    Turn("mouse-wheel:X+", "mouse-wheel:X-", e.Step.X);
                    Turn("mouse-wheel:X-", "mouse-wheel:X+", -e.Step.X);
                    Turn("mouse-wheel:Y+", "mouse-wheel:Y-", e.Step.Y);
                    Turn("mouse-wheel:Y-", "mouse-wheel:Y+", -e.Step.Y);
                    break;
                case PlatformEventKind.WindowFocusLost or PlatformEventKind.WindowFocusGained:
                    _isFocused = e.Kind == PlatformEventKind.WindowFocusGained;
                    ReleaseEverything("a release by the focus");
                    break;
                case PlatformEventKind.WindowRestored:
                    ReleaseEverything("a release by a restore");
                    break;
                default:
                    break;
            }

            Evaluate();
        }

        // Each notch is a control that goes down and up again.
        private void Turn(string step, string opposite, float amount)
        {
            if (amount <= 0)
            {
                return;
            }

            Reach("a part of a notch forgotten", _notches.GetValueOrDefault(opposite) > 0);
            _notches[opposite] = 0;
            _notches[step] = _notches.GetValueOrDefault(step) + amount;
            for (; _notches[step] >= 1023f / 1024; _notches[step] = Math.Max(0, _notches[step] - 1))
            {
                string[] uses = [.. _map.Where(action => action.Bindings.Any(b => b.Control.ToString() == step)).Select(action => action.Name)];
                Reach("a notch while pressed", uses.Any(name => _reads.GetValueOrDefault(name).IsPressed));
                int presses = _reads.Values.Sum(read => read.Presses);
                _held[step] = ([step], false);
                Evaluate();
                bool isCounted = _reads.Values.Sum(read => read.Presses) > presses;
                Reach("a notch", isCounted);
                Reach("a notch from a sum below 1", isCounted && _notches[step] < 1);
                _ = _held.Remove(step);
                Evaluate();
            }
        }

        // One more press when a binding with the key as its control would press the action by itself.
        private void Repeat(InputActionDefinition action, string[] controls)
        {
            InputBinding[] bindings = action.KeyRepeat ? [.. action.Bindings.Where(b => controls.Contains(b.Control.ToString()))] : [];
            bool isPressing = bindings.Any(b => ValueOf(action with { Bindings = [b] }).Length() >= action.PressThreshold);
            Reach("a repeat", isPressing);
            Reach("a repeat of a key that isn't enough", bindings.Length > 0 && !isPressing);
            if (isPressing)
            {
                (bool isPressed, int presses, float magnitude, bool wasReleased) = _reads[action.Name];
                _reads[action.Name] = (isPressed, presses + 1, magnitude, wasReleased);
            }
        }

        private void ReleaseEverything(string cause)
        {
            Reach(cause, _reads.Values.Any(read => read.IsPressed));
            Reach($"{cause}, masked", _held.Values.Any(source => source.IsMasked));
            _held.Clear();
            Evaluate();
        }

        private void Evaluate()
        {
            string[] controls = [.. HeldControls];
            Reach("a keycode held by two keys", controls.Distinct().Count() < controls.Length);
            Reach("a masked key beside a pressed action", _held.Values.Any(source => source.IsMasked) && _reads.Values.Any(read => read.IsPressed));
            foreach (InputActionDefinition action in _map.Where(action => action.Kind == ActionKind.Button))
            {
                string[][] held = [.. action.Bindings
                    .Select(binding => (string[])[.. binding.Modifiers.Append(binding.Control).Select(control => control.ToString())])
                    .Where(parts => parts.All(controls.Contains))];
                int different = held.Select(parts => string.Join(' ', parts)).Distinct().Count();
                Reach("two bindings held", different > 1);
                Reach("the same binding twice", different < held.Length);
                foreach (string[] parts in held)
                {
                    string[] modifiers = parts[..^1];
                    Reach("modifiers held", modifiers.Length > 0);
                    Reach("a control as its own modifier", modifiers.Contains(parts[^1]));
                    Reach("the same modifier twice", modifiers.Distinct().Count() < modifiers.Length);
                }

                float magnitude = ValueOf(action).Length();
                bool isPressed = magnitude >= action.PressThreshold;
                Reach("a button below its threshold", magnitude > 0 && !isPressed);
                (bool wasPressed, int presses, _, bool wasReleased) = _reads.GetValueOrDefault(action.Name);
                _reads[action.Name] =
                    (isPressed, presses + (isPressed && !wasPressed ? 1 : 0), magnitude, wasReleased || (wasPressed && !isPressed));
            }
        }

        private IEnumerable<string> HeldControls => _held.Values.Where(source => !source.IsMasked).SelectMany(source => source.Controls);

        private Vector2 ValueOf(InputActionDefinition action)
        {
            Vector2[] values = [.. action.Bindings
                .Where(binding => binding.Modifiers.All(modifier => HeldControls.Contains(modifier.ToString())))
                .Select(binding => Process(binding.Processors, Read(binding)))
                .Where(value => value != Vector2.Zero)];
            Reach("an axis with a choice", action.Kind != ActionKind.Button && values.Distinct().Count() > 1);
            Reach("an axis with a tie", action.Kind != ActionKind.Button && values.Distinct().DistinctBy(v => v.Length()).Count() < values.Distinct().Count());
            return Process(action.Processors, values.DefaultIfEmpty().MaxBy(value => value.Length())); // the first of several
        }

        private Vector2 Read(InputBinding binding)
        {
            float[] parts = [.. binding.Parts.OrderBy(part => part.Part).Select(part => Read(part.Control))];
            return binding.Composite switch
            {
                CompositeKind.None => new(Read(binding.Control), 0),
                CompositeKind.Axis1D => new(parts[1] - parts[0], 0),
                CompositeKind.Axis2D => new(parts[3] - parts[2], parts[1] - parts[0]),
                _ => new(parts[0], parts[1]),
            };
        }

        private float Read(InputControl control) => control.Kind switch
        {
            ControlKind.MouseDelta => _motion[(int)control.Code],
            ControlKind.MouseWheel => _wheel[(int)control.Code],
            ControlKind.MousePosition => _position[(int)control.Code],
            _ => HeldControls.Contains(control.ToString()) ? 1 : 0,
        };

        private static Vector2 Process(IEnumerable<InputProcessor> processors, Vector2 value) =>
            processors.Aggregate(value, (v, p) =>
            {
                Vector2 next = p.Kind switch
                {
                    ProcessorKind.Deadzone => v.Length() <= p.X ? Vector2.Zero : v / v.Length() * Math.Min(1, (v.Length() - p.X) / (p.Y - p.X)),
                    ProcessorKind.Scale => v * new Vector2(p.X, p.Y),
                    ProcessorKind.Invert => v * new Vector2(1 - (2 * p.X), 1 - (2 * p.Y)),
                    _ => v.Length() > 1 ? v / v.Length() : v,
                };
                return new(float.IsNaN(next.X) ? 0 : next.X, float.IsNaN(next.Y) ? 0 : next.Y);
            });

        private void Reach(string what, bool isReached)
        {
            if (isReached && !Reached.Contains(what))
            {
                Reached.Add(what);
            }
        }
    }
}
