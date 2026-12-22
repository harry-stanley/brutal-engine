using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class InputDevicesTests
{
    // Few keys, so that presses, repeats and releases meet: neighbours in a word of the bit set, both sides of the edge
    // between two words, the last key, and three that aren't tracked. The buttons include four without a member.
    private static readonly Scancode[] _someKeys =
        [Scancode.A, Scancode.B, (Scancode)63, (Scancode)64, (Scancode)511, Scancode.Unknown, (Scancode)512, (Scancode)516];

    private static readonly MouseButton[] _someButtons =
        [.. Enum.GetValues<MouseButton>(), (MouseButton)6, (MouseButton)9, (MouseButton)33];

    // Input kinds more often than window kinds, or little would ever be held.
    private static readonly PlatformEventKind[] _someKinds =
    [
        .. Enumerable.Repeat(PlatformEventKind.KeyDown, 6), .. Enumerable.Repeat(PlatformEventKind.KeyUp, 3),
        .. Enumerable.Repeat(PlatformEventKind.MouseButtonDown, 4), .. Enumerable.Repeat(PlatformEventKind.MouseButtonUp, 2),
        PlatformEventKind.MouseMotion, PlatformEventKind.MouseWheel, Entered, Left, FocusLost, FocusGained, FocusGained,
        Restored, PlatformEventKind.WindowMinimized,
    ];

    // Up to 12 frames of up to 12 events, each after 0 to 2 skipped batches, mostly 0.
    [Fact]
    public void RandomBatches_MatchModel()
    {
        Gen<float> genAmount = Gen.Int[-8, 9].Select(i => i == 9 ? float.NaN : i / 4f);
        var genInput = Gen.Select(
            Pick(_someKinds), Gen.Int[0, 5], Pick(_someKeys), Gen.UInt[1, 3], Pick(_someButtons), genAmount, genAmount,
            Gen.Int[0, 4], (kind, window, key, keycode, button, x, y, repeat) =>
                new Input(kind, window switch { 0 => _tool, 1 => default, _ => _game }, key, keycode, button, x, y, repeat == 0));
        Gen<(Input[] Inputs, int Skips)> genFrame =
            Gen.Select(genInput.Array[0, 12], Gen.Int[-8, 2], (inputs, skips) => (inputs, Math.Max(skips, 0)));

        Gen.Select(Gen.Bool, genFrame.Array[1, 12]).Sample((anyWindow, frames) =>
        {
            WindowId window = anyWindow ? default : _game;
            DeviceRig rig = new(window);
            Model model = new(window);
            foreach ((Input[] inputs, int skips) in frames)
            {
                InputBatch batch = new(64);
                for (int i = 0; i < skips; i++)
                {
                    rig.Devices.MarkSkipped();
                }

                Array.ForEach(inputs, input => input.AddTo(batch));
                rig.Frame(batch);
                model.Frame(inputs, skips > 0);

                Assert.Equal(model.Changes, rig.Changes);
                Assert.Equal(model.Others, rig.Others);
                Assert.Equal(model.Keys.Keys.Order(), _someKeys.Where(rig.Devices.IsKeyDown).Order());
                Assert.All(_someKeys, key =>
                    Assert.Equal(model.Keys.GetValueOrDefault(key), rig.Devices.KeycodeOf(key).Value));
                Assert.Equal(model.Buttons.Sum(button => 1 << ((int)button - 1)), (int)rig.Buttons);
                Assert.Equal(model.Position, rig.Devices.Mouse.Position);
                Assert.Equal(model.IsInWindow, rig.Devices.Mouse.IsInWindow);
                Assert.Equal(model.Motion, rig.Devices.Motion);
                Assert.Equal(model.Wheel, rig.Devices.Wheel);
            }
        });
    }

    private static Gen<T> Pick<T>(T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    // One event in plain values. Window kinds can't be for no window: theirs become the input window's.
    private readonly record struct Input(
        PlatformEventKind Kind, WindowId Window, Scancode Key, uint Keycode, MouseButton Button, float X, float Y, bool IsRepeat)
    {
        public void AddTo(InputBatch batch)
        {
            _ = batch.In(Window);
            _ = Kind switch
            {
                PlatformEventKind.KeyDown => batch.Down(Key, Keycode, IsRepeat),
                PlatformEventKind.KeyUp => batch.Up(Key, Keycode),
                PlatformEventKind.MouseButtonDown => batch.Down(Button, X, Y),
                PlatformEventKind.MouseButtonUp => batch.Up(Button, X, Y),
                PlatformEventKind.MouseMotion => batch.Motion(X, Y, Y + 1, X + 1),
                PlatformEventKind.MouseWheel => batch.Wheel(X, Y),
                _ => batch.In(Window == default ? _game : Window).Add(Kind),
            };
        }
    }

    // The rules of the design note, written for clarity: sorted collections of what is held, and text for each change.
    private sealed class Model(WindowId window)
    {
        private bool _isFocused = true;

        public SortedDictionary<Scancode, uint> Keys { get; } = [];

        public SortedSet<MouseButton> Buttons { get; } = [];

        public List<string> Changes { get; } = [];

        public List<string> Others { get; } = [];

        public Vector2 Position { get; private set; }

        public bool IsInWindow { get; private set; }

        public Vector2 Motion { get; private set; }

        public Vector2 Wheel { get; private set; }

        public void Frame(Input[] inputs, bool wasSkipped)
        {
            Changes.Clear();
            Others.Clear();
            (Motion, Wheel) = (default, default);
            if (wasSkipped)
            {
                _isFocused = true;
                ReleaseEverything();
            }

            Array.ForEach(inputs, Step);
        }

        private void Step(Input e)
        {
            bool isOurs = e.Window != _tool || window == default;
            bool isNew = isOurs && _isFocused;
            bool isNumber = !float.IsNaN(e.X) && !float.IsNaN(e.Y);
            if (e.Kind == PlatformEventKind.KeyDown && isNew && !e.IsRepeat && (int)e.Key is > 0 and <= 511 && Keys.TryAdd(e.Key, e.Keycode))
            {
                Changes.Add($"+{e.Key}:{e.Keycode}");
            }
            else if (e.Kind == PlatformEventKind.KeyDown && isNew && e.IsRepeat && Keys.TryGetValue(e.Key, out uint pressed))
            {
                Others.Add($"{Before}~{e.Key}:{pressed}");
            }
            else if (e.Kind == PlatformEventKind.KeyUp && Keys.Remove(e.Key, out uint keycode))
            {
                Changes.Add($"-{e.Key}:{keycode}");
            }
            else if (e.Kind == PlatformEventKind.MouseButtonDown && isNew && Enum.IsDefined(e.Button) && e.Button != MouseButton.None && Buttons.Add(e.Button))
            {
                Changes.Add($"+{e.Button}");
            }
            else if (e.Kind == PlatformEventKind.MouseButtonUp && Buttons.Remove(e.Button))
            {
                Changes.Add($"-{e.Button}");
            }
            else if (e.Kind == PlatformEventKind.MouseMotion && isNew && isNumber)
            {
                (Motion, Position) = (new(Motion.X + e.X, Motion.Y + e.Y), new(e.Y + 1, e.X + 1));
            }
            else if (e.Kind == PlatformEventKind.MouseWheel && isNew && isNumber)
            {
                Wheel = new(Wheel.X + e.X, Wheel.Y + e.Y);
                Others.Add($"{Before}wheel {ButtonRig.Text(new Vector2(e.X, e.Y))}");
            }
            else if (e.Kind is Entered or Left && isOurs)
            {
                IsInWindow = e.Kind == Entered;
            }
            else if (e.Kind is FocusLost or FocusGained or Restored && isOurs)
            {
                _isFocused = e.Kind == FocusGained || (e.Kind == Restored && _isFocused);
                ReleaseEverything();
            }
        }

        private string Before => Changes.Count > 0 ? $"{Changes.Count}: " : "";

        private void ReleaseEverything()
        {
            Changes.AddRange(Keys.Select(key => $"-{key.Key}:{key.Value}"));
            Changes.AddRange(Buttons.Select(button => $"-{button}"));
            Keys.Clear();
            Buttons.Clear();
        }
    }
}
