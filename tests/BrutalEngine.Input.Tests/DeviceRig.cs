using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// An <see cref="InputDevices"/> whose reported changes are kept as text, in order: <c>+W:119</c> for the W key down under
/// keycode 119, <c>-Left</c> for the left mouse button up. At each report it checks that the reports so far, on their
/// own, give exactly the state that the devices have at that moment.
/// </summary>
internal sealed class DeviceRig(WindowId window = default)
{
    private readonly SortedDictionary<Scancode, Keycode> _keys = [];
    private MouseButtons _buttons;

    public InputDevices Devices { get; } = new(window);

    /// <summary>The changes of the last frame.</summary>
    public List<string> Changes { get; } = [];

    /// <summary>The mouse and the sums as they were at each of <see cref="Changes"/>.</summary>
    public List<(MouseSnapshot Mouse, Vector2 Motion, Vector2 Wheel)> MouseAtChanges { get; } = [];

    public MouseButtons Buttons => Devices.Mouse.Buttons;

    /// <summary>The held keys, read one by one from the devices, in scancode order.</summary>
    public IEnumerable<Scancode> KeysDown =>
        Enumerable.Range(0, ushort.MaxValue + 1).Select(i => (Scancode)i).Where(Devices.IsKeyDown);

    public void Frame(InputBatch batch)
    {
        Changes.Clear();
        MouseAtChanges.Clear();
        Listener listener = new(this);
        Devices.Apply(batch.Events, ref listener);
        AssertStateIsWhatWasReported();
    }

    private void Note(string change)
    {
        Changes.Add(change);
        MouseAtChanges.Add((Devices.Mouse, Devices.Motion, Devices.Wheel));
    }

    private void AssertStateIsWhatWasReported()
    {
        for (int i = 0; i <= InputDevices.ScancodeCount; i++)
        {
            bool isDown = _keys.TryGetValue((Scancode)i, out Keycode keycode);
            if (isDown != Devices.IsKeyDown((Scancode)i) || keycode != Devices.KeycodeOf((Scancode)i))
            {
                Assert.Fail($"Scancode {i}: reported down {isDown} under {keycode}, but the devices differ.");
            }
        }

        Assert.Equal(_buttons, Buttons);
    }

    private readonly struct Listener(DeviceRig rig) : IControlListener
    {
        public void KeyChanged(Scancode scancode, Keycode keycode, bool isDown)
        {
            rig.Note($"{(isDown ? '+' : '-')}{scancode}:{keycode.Value}");
            Assert.True(isDown ? rig._keys.TryAdd(scancode, keycode) : rig._keys.Remove(scancode));
            rig.AssertStateIsWhatWasReported();
        }

        public void ButtonChanged(MouseButton button, bool isDown)
        {
            rig.Note($"{(isDown ? '+' : '-')}{button}");
            MouseButtons flag = Enum.Parse<MouseButtons>(button.ToString());
            Assert.NotEqual(isDown, rig._buttons.HasFlag(flag));
            rig._buttons ^= flag;
            rig.AssertStateIsWhatWasReported();
        }
    }
}
