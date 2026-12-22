using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class FixedStepTests
{
    // Taps and presses more often than chance would have them, and amounts of the wheel that aren't exact in binary.
    private static readonly string[] _events =
    [
        "+Space -Space", "+Space -Space", "+W -W", "-Space +Space", "+Space", "+W", "-Space", "-W", "~W", "~W",
        "move=1,-0.5", "move=-0.25,2", "wheel=0,0.175", "wheel=0,0.825", "wheel=0,2.5", "wheel=0,-0.1",
    ];

    private static readonly int[] _stepCounts = [0, 0, 0, 0, 1, 1, 2, 3];

    // Up to 20 frames of up to 4 events or taps, each with 0 to 3 steps, 0 most often. A rebase comes before the frame's steps,
    // between them or after them.
    [Fact]
    public void RandomFramesAndSteps_MatchModel()
    {
        InputMap map = Map(
            Button("jump", "key:Space", "key:W"), Button("menu", "key:W") with { KeyRepeat = true }, Button("next", "mouse-wheel:Y+"),
            Axis("steer", "axis1d=key:Space,key:W"), Axis("look", Look), Axis("point", "mouse-position:X"));
        string[] names = [.. map.Definition.Contexts[0].Actions.Select(action => action.Name)];
        Gen<string> genFrame = Pick(_events).Array[0, 4].Select(events => string.Join(' ', events));
        int tapsWithoutStep = 0;
        int laterSteps = 0;
        int rebasesWithEdgesPending = 0;
        int rebasesUnderAHeldKey = 0;

        Gen.Select(genFrame, Pick(_stepCounts), Gen.Int[0, 15]).Array[1, 20].Sample(frames =>
        {
            ButtonRig rig = new(map);
            Model model = new();
            Dictionary<string, (long Frames, long Steps)> presses = names[..3].ToDictionary(name => name, _ => (0L, 0L));
            (Vector2 Frames, Vector2 Steps) moved = default;
            foreach ((string frame, int steps, int rebaseAt) in frames)
            {
                rig.Frame(frame);
                model.Frame(frame);
                AssertSame();
                Add(1, 0);
                for (int i = 0; i <= steps; i++)
                {
                    if (i == rebaseAt)
                    {
                        Rebase();
                    }

                    if (i < steps)
                    {
                        Step();
                    }
                }

                _ = steps == 0 && frame.Contains("+Space -Space", StringComparison.Ordinal) ? tapsWithoutStep++ : laterSteps += steps / 2;
            }

            // One more step for what the last frames left. By then the steps have had as much as the frames, since the last
            // rebase.
            Step();
            Assert.All(presses, action => Assert.Equal(action.Value.Frames, action.Value.Steps));
            Assert.Equal(moved.Frames, moved.Steps);

            void Rebase()
            {
                _ = model.HasEdgesPending ? rebasesWithEdgesPending++ : 0;
                _ = model.HasKeyDown ? rebasesUnderAHeldKey++ : 0;
                rig.Service.Rebase();
                model.Rebase();
                AssertSame();
                presses = names[..3].ToDictionary(name => name, _ => (0L, 0L));
                moved = default;
            }

            void Step()
            {
                rig.Service.BeginFixedStep();
                model.Step();
                AssertSame();
                Add(0, 1);
            }

            void Add(int ofFrame, int ofStep)
            {
                InputService service = rig.Service;
                foreach (string name in names[..3])
                {
                    (long inFrames, long inSteps) = presses[name];
                    ButtonAction action = service.GetButton(name);
                    presses[name] = (inFrames + (ofFrame * service.Frame.GetPressCount(action)), inSteps + (ofStep * service.Fixed.GetPressCount(action)));
                }

                Axis2DAction look = service.GetAxis2D("look");
                moved = (moved.Frames + (ofFrame * service.Frame.GetValue(look)), moved.Steps + (ofStep * service.Fixed.GetValue(look)));
            }

            void AssertSame()
            {
                Assert.Equal(names.Select(name => model.Read(name, ofStep: false)), names.Select(name => rig[name]));
                Assert.Equal(names.Select(name => model.Read(name, ofStep: true)), names.Select(rig.Fixed));
                Assert.Equal((model.IsDown("Space"), model.IsDown("W")), (rig.Service.IsKeyDown(Scancode.Space), rig.Service.IsKeyDown(Scancode.W)));
            }
        }, iter: 1000, threads: 1);

        Assert.All(
            [tapsWithoutStep, laterSteps, rebasesWithEdgesPending, rebasesUnderAHeldKey],
            reached => Assert.True(reached > 100, $"reached {reached} times"));
    }

    private static Gen<T> Pick<T>(T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    // Nothing is ever pending here: every edge and every movement is kept for good, with the number of its frame and of its
    // step, which is the one that begins next. A view reads those with its number. A rebase leaves out the numbers that
    // everything so far has.
    private sealed class Model
    {
        private static readonly string[] _buttons = ["jump", "menu", "next"];
        private readonly List<(string Action, bool IsPress, int Frame, int Step)> _edges = [];
        private readonly List<(Vector2 Amount, int Frame, int Step)> _moves = [];
        private readonly HashSet<string> _down = [];
        private readonly HashSet<string> _masked = [];
        private string[] _downAtStep = [];
        private float _position;
        private float _positionAtStep;
        private float _notch;
        private int _frame;
        private int _step;

        public bool HasEdgesPending => _edges.Any(edge => edge.Step == _step + 1);

        public bool HasKeyDown => _down.Count > 0;

        public bool IsDown(string key) => _down.Contains(key) || _masked.Contains(key);

        public string Read(string action, bool ofStep)
        {
            bool IsNow(int frame, int step) => ofStep ? step == _step : frame == _frame;
            IReadOnlyCollection<string> down = ofStep ? _downAtStep : _down;
            Vector2 moved = _moves.Where(move => IsNow(move.Frame, move.Step)).Aggregate(Vector2.Zero, (sum, move) => sum + move.Amount);
            (string Action, bool IsPress, int Frame, int Step)[] edges = [.. _edges.Where(e => e.Action == action && IsNow(e.Frame, e.Step))];
            bool isPressed = IsPressed(action, down);
            return action switch
            {
                "steer" => Text((down.Contains("W") ? 1 : 0) - (down.Contains("Space") ? 1 : 0)),
                "look" => Text(moved),
                "point" => Text(ofStep ? _positionAtStep : _position),
                _ => Text(isPressed, edges.Count(e => e.IsPress), isPressed ? 1 : 0, edges.Any(e => !e.IsPress)),
            };
        }

        public void Step()
        {
            _step++;
            _downAtStep = [.. _down];
            _positionAtStep = _position;
        }

        public void Rebase()
        {
            _frame++;
            _step += 2;
            _masked.UnionWith(_down);
            _down.Clear();
            _downAtStep = [];
            _positionAtStep = _position;
            _notch = 0;
        }

        public void Frame(string events)
        {
            _frame++;
            foreach (string e in events.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] parts = e.Split('=', ',');
                string[] wasPressed = [.. _buttons.Where(button => IsPressed(button, _down))];
                if (parts[0] == "move")
                {
                    Vector2 amount = new(float.Parse(parts[1], null), float.Parse(parts[2], null));
                    _moves.Add((amount, _frame, _step + 1));
                    _position = 10 * amount.X;
                }
                else if (parts[0] == "wheel")
                {
                    Turn(float.Parse(parts[2], null));
                }
                else if (e[0] == '~')
                {
                    Array.ForEach(_down.Contains(e[1..]) ? ["menu"] : (string[])[], action => Add(action, isPress: true));
                }
                else if (e[0] == '-')
                {
                    _ = _down.Remove(e[1..]) || _masked.Remove(e[1..]);
                }
                else if (!_masked.Contains(e[1..]))
                {
                    _ = _down.Add(e[1..]);
                }

                foreach (string button in _buttons.Where(button => wasPressed.Contains(button) != IsPressed(button, _down)))
                {
                    Add(button, isPress: !wasPressed.Contains(button));
                }
            }
        }

        private static bool IsPressed(string button, IReadOnlyCollection<string> down) => button switch
        {
            "jump" => down.Contains("Space") || down.Contains("W"),
            "menu" => down.Contains("W"),
            _ => false,
        };

        // Every notch is a press and a release at once.
        private void Turn(float amount)
        {
            _notch = amount < 0 ? 0 : _notch + amount;
            for (; _notch >= 1023f / 1024; _notch = Math.Max(0, _notch - 1))
            {
                Add("next", isPress: true);
                Add("next", isPress: false);
            }
        }

        private void Add(string action, bool isPress) => _edges.Add((action, isPress, _frame, _step + 1));
    }
}
