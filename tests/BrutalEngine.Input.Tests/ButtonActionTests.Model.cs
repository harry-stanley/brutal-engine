using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using Actions = (string Name, string[] Bindings)[];

namespace BrutalEngine.Input.Tests;

public sealed partial class ButtonActionTests
{
    private const int Maps = 3;

    private static readonly string[] _names = ["fire", "jump", "save", "aim"];

    // Few keys, buttons and keycodes, so that bindings share controls and two keys often have one keycode.
    private static readonly string[] _controls =
        ["key:W", "key:Z", "key:Lctrl", "keycode:w", "keycode:z", "mouse:Left", "mouse:Right"];

    private static readonly Scancode[] _keys = [Scancode.W, Scancode.Z, Scancode.Lctrl];
    private static readonly MouseButton[] _buttons = [MouseButton.Left, MouseButton.Right];

    // Presses more often than releases, and the window's events least, or little would ever be held.
    private static readonly PlatformEventKind[] _kinds =
    [
        .. Enumerable.Repeat(PlatformEventKind.KeyDown, 8), .. Enumerable.Repeat(PlatformEventKind.KeyUp, 5),
        .. Enumerable.Repeat(PlatformEventKind.MouseButtonDown, 4), .. Enumerable.Repeat(PlatformEventKind.MouseButtonUp, 2),
        PlatformEventKind.WindowFocusLost, PlatformEventKind.WindowFocusGained, PlatformEventKind.WindowRestored,
    ];

    // What the samples have to come across. The rarest of these is in about 50 of the 1,000.
    private static readonly string[] _reach =
    [
        "two bindings held", "the same binding twice", "modifiers held", "a control as its own modifier", "the same modifier twice",
        "a keycode held by two keys", "a release under another keycode",
        "a release by the focus", "a release by a restore", "a release by a skip",
        "a map set under a pressed action", "a dropped action", "a map without a button", "a map set without the focus",
        "a map set with a skip pending", "a masked key released", "a masked key beside a pressed action",
        "a release by the focus, masked", "a release by a restore, masked", "a release by a skip, masked",
    ];

    // Up to 12 frames of up to 8 events. One in five comes after a skipped batch, and one in five after a new map. A binding
    // can name a control twice, which asks for no second key, and an action can have a binding twice.
    [Fact]
    public void RandomInput_MatchesModel()
    {
        Gen<string> genBinding = Pick(_controls).Array[1, 3].Select(controls => string.Join(' ', controls));
        Gen<Actions> genMap = Gen.Select(genBinding.Array[0, 3].Array[_names.Length], Gen.Int[0, 99].Array[_names.Length])
            .Select((bindings, order) => _names.Zip(bindings).OrderBy(action => order[Array.IndexOf(_names, action.First)]).ToArray());
        Gen<Event[]> genEvents = Gen.Select(
            Pick(_kinds), Pick(_keys), Pick(['w', 'z', '\0']), Pick(_buttons), Gen.Int[0, 4],
            (kind, key, keycode, button, repeat) => new Event(kind, key, keycode, button, repeat == 0)).Array[0, 8];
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
        }, iter: 1000);

        Assert.All(_reach, what => Assert.True(reached.GetValueOrDefault(what) >= 10, $"{what}: {reached.GetValueOrDefault(what)}"));
    }

    private static Gen<T> Pick<T>(T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    private readonly record struct Event(PlatformEventKind Kind, Scancode Key, char Keycode, MouseButton Button, bool IsRepeat)
    {
        public void AddTo(InputBatch batch) => _ = Kind switch
        {
            PlatformEventKind.KeyDown => batch.Down(Key, Keycode, IsRepeat),
            PlatformEventKind.KeyUp => batch.Up(Key, Keycode),
            PlatformEventKind.MouseButtonDown => batch.Down(Button),
            PlatformEventKind.MouseButtonUp => batch.Up(Button),
            _ => batch.Add(Kind),
        };
    }

    // The rules of the design note in their plainest form: what is held is a list of names, and every action of the map is
    // worked out from it again after every event.
    private sealed class Model(Actions map)
    {
        // By key or button: the controls it holds, and whether it was already down when the map was set.
        private readonly Dictionary<string, (string[] Controls, bool IsMasked)> _held = [];
        private readonly Dictionary<string, (bool IsPressed, int Presses, bool WasReleased)> _reads = [];
        private Actions _map = map;
        private bool _isFocused = true;

        public List<string> Reached { get; } = [];

        public bool IsDown(Scancode key) => _held.ContainsKey($"key:{key}");

        public string Read(string name)
        {
            (bool isPressed, int presses, bool wasReleased) = _reads.GetValueOrDefault(name);
            return $"{(isPressed ? "held" : "idle")}{(presses > 0 ? $" +{presses}" : "")}{(wasReleased ? " -" : "")}";
        }

        public void SetMap(Actions map, bool isSkipPending)
        {
            bool isPressed = _reads.Values.Any(read => read.IsPressed);
            Reach("a map set under a pressed action", isPressed);
            Reach("a map without a button", isPressed && map.Length == 0);
            Reach("a map set with a skip pending", isPressed && isSkipPending);
            Reach("a map set without the focus", !_isFocused);
            Reach("a dropped action", _reads.Any(read => read.Value.IsPressed && map.All(action => action.Name != read.Key)));
            _map = map;
            _reads.Clear();
            foreach (string source in _held.Keys.ToArray())
            {
                _held[source] = (_held[source].Controls, true);
            }
        }

        public void Frame(Event[] events, bool wasSkipped)
        {
            foreach (string name in _reads.Keys.ToArray())
            {
                _reads[name] = (_reads[name].IsPressed, 0, false);
            }

            if (wasSkipped)
            {
                _isFocused = true;
                ReleaseEverything("a release by a skip");
            }

            Array.ForEach(events, Step);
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

        private void ReleaseEverything(string cause)
        {
            Reach(cause, _reads.Values.Any(read => read.IsPressed));
            Reach($"{cause}, masked", _held.Values.Any(source => source.IsMasked));
            _held.Clear();
            Evaluate();
        }

        private void Evaluate()
        {
            string[] controls = [.. _held.Values.Where(source => !source.IsMasked).SelectMany(source => source.Controls)];
            Reach("a keycode held by two keys", controls.Distinct().Count() < controls.Length);
            Reach("a masked key beside a pressed action", _held.Values.Any(source => source.IsMasked) && _reads.Values.Any(read => read.IsPressed));
            foreach ((string name, string[] bindings) in _map)
            {
                string[] held = [.. bindings.Where(binding => binding.Split(' ').All(controls.Contains))];
                int different = held.Distinct().Count();
                Reach("two bindings held", different > 1);
                Reach("the same binding twice", different < held.Length);
                foreach (string[] parts in held.Select(binding => binding.Split(' ')))
                {
                    string[] modifiers = parts[..^1];
                    Reach("modifiers held", modifiers.Length > 0);
                    Reach("a control as its own modifier", modifiers.Contains(parts[^1]));
                    Reach("the same modifier twice", modifiers.Distinct().Count() < modifiers.Length);
                }

                bool isPressed = held.Length > 0;
                (bool wasPressed, int presses, bool wasReleased) = _reads.GetValueOrDefault(name);
                _reads[name] = (isPressed, presses + (isPressed && !wasPressed ? 1 : 0), wasReleased || (wasPressed && !isPressed));
            }
        }

        private void Reach(string what, bool isReached)
        {
            if (isReached && !Reached.Contains(what))
            {
                Reached.Add(what);
            }
        }
    }
}
