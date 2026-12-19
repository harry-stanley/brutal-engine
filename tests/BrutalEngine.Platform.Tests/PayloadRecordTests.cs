using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using Xunit;

namespace BrutalEngine.Platform.Tests;

public sealed class PayloadRecordTests
{
    [Fact]
    public void KeyEventData_ToString_ForScancodeKey_DoesNotThrow()
    {
        KeyEventData key = new(Scancode.F1, Keycode.FromScancode(Scancode.F1), KeyModifiers.Shift, IsRepeat: true);

        Assert.Equal(
            "KeyEventData { Scancode = F1, Keycode = Keycode { Value = 1073741882 }, Modifiers = Shift, IsRepeat = True }",
            key.ToString());
    }

    [Fact]
    public void KeyEventData_Equality_ComparesEveryField()
    {
        KeyEventData key = new(Scancode.A, new Keycode(97), KeyModifiers.LeftControl, IsRepeat: false);

        Assert.Equal(key, key with { });
        Assert.NotEqual(key, key with { Scancode = Scancode.B });
        Assert.NotEqual(key, key with { Keycode = new Keycode(98) });
        Assert.NotEqual(key, key with { Modifiers = KeyModifiers.None });
        Assert.NotEqual(key, key with { IsRepeat = true });
    }

    [Fact]
    public void MouseRecords_ToString_UseInvariantCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(
                "MouseMotionData { X = 10.5, Y = 20, DeltaX = -1.5, DeltaY = 0, Buttons = Left, Right }",
                new MouseMotionData(10.5f, 20f, -1.5f, 0f, MouseButtons.Left | MouseButtons.Right).ToString());
            Assert.Equal(
                "MouseButtonData { Button = Left, Clicks = 2, X = 10.5, Y = -20 }",
                new MouseButtonData(MouseButton.Left, 2, 10.5f, -20f).ToString());
            Assert.Equal(
                "MouseWheelData { X = 0, Y = -1.5, MouseX = 10.5, MouseY = 20 }",
                new MouseWheelData(0f, -1.5f, 10.5f, 20f).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void GamepadRecords_ToString_UseInvariantCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberGroupSeparator = "_";
        culture.NumberFormat.NaNSymbol = "nan!";
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            Assert.Equal(
                "GamepadDeviceData { Gamepad = GamepadId { Value = 4294967295 } }",
                new GamepadDeviceData(new GamepadId(uint.MaxValue)).ToString());
            Assert.Equal(
                "GamepadButtonData { Gamepad = GamepadId { Value = 1234567 }, Button = DpadLeft }",
                new GamepadButtonData(new GamepadId(1234567), GamepadButton.DpadLeft).ToString());
            Assert.Equal(
                "GamepadAxisData { Gamepad = GamepadId { Value = 3 }, Axis = LeftY, Value = -0.5 }",
                new GamepadAxisData(new GamepadId(3), GamepadAxis.LeftY, -0.5f).ToString());
            Assert.Equal(
                "GamepadAxisData { Gamepad = GamepadId { Value = 0 }, Axis = 255, Value = NaN }",
                new GamepadAxisData(default, (GamepadAxis)255, float.NaN).ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void GamepadRecords_Equality_ComparesEveryField()
    {
        GamepadDeviceData device = new(new GamepadId(1));
        GamepadButtonData button = new(new GamepadId(1), GamepadButton.East);
        GamepadAxisData axis = new(new GamepadId(1), GamepadAxis.RightX, 0.25f);

        Assert.Equal(device, device with { });
        Assert.NotEqual(device, device with { Gamepad = new GamepadId(2) });
        Assert.Equal(button, button with { });
        Assert.NotEqual(button, button with { Gamepad = new GamepadId(2) });
        Assert.NotEqual(button, button with { Button = GamepadButton.South });
        Assert.Equal(axis, axis with { });
        Assert.NotEqual(axis, axis with { Gamepad = new GamepadId(2) });
        Assert.NotEqual(axis, axis with { Axis = GamepadAxis.RightY });
        Assert.NotEqual(axis, axis with { Value = -0.25f });

        // As float.Equals compares: NaN equals NaN (float == says it doesn't), and 0 equals -0.
        Assert.Equal(axis with { Value = float.NaN }, axis with { Value = float.NaN });
        Assert.True(axis with { Value = float.NaN } == axis with { Value = float.NaN });
        Assert.Equal(axis with { Value = 0f }, axis with { Value = -0f });
    }

    [Fact]
    public void GamepadRecords_MembersOtherThanToString_DoNotAllocate()
    {
        object boxedDevice = new GamepadDeviceData(new GamepadId(1));
        object boxedButton = new GamepadButtonData(new GamepadId(1), GamepadButton.North);
        object boxedAxis = new GamepadAxisData(new GamepadId(1), GamepadAxis.LeftTrigger, 0.5f);
        _ = ExerciseGamepadRecords(1, boxedDevice, boxedButton, boxedAxis);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        double checksum = ExerciseGamepadRecords(1000, boxedDevice, boxedButton, boxedAxis);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    [Fact]
    public void Constructors_StoreEveryField()
    {
        TextEventData text = new(Offset: 3, Length: 5);
        MouseMotionData motion = new(1f, 2f, 3f, 4f, MouseButtons.X2);
        MouseButtonData button = new(MouseButton.X1, 3, 5f, 6f);
        MouseWheelData wheel = new(7f, 8f, 9f, 10f);
        GamepadDeviceData device = new(new GamepadId(11));
        GamepadButtonData button2 = new(new GamepadId(12), GamepadButton.Misc6);
        GamepadAxisData axis = new(new GamepadId(13), GamepadAxis.RightTrigger, 14f);

        Assert.Equal((3, 5), (text.Offset, text.Length));
        Assert.Equal((1f, 2f, 3f, 4f, MouseButtons.X2), (motion.X, motion.Y, motion.DeltaX, motion.DeltaY, motion.Buttons));
        Assert.Equal((MouseButton.X1, (byte)3, 5f, 6f), (button.Button, button.Clicks, button.X, button.Y));
        Assert.Equal((7f, 8f, 9f, 10f), (wheel.X, wheel.Y, wheel.MouseX, wheel.MouseY));
        Assert.Equal(new GamepadId(11), device.Gamepad);
        Assert.Equal((new GamepadId(12), GamepadButton.Misc6), (button2.Gamepad, button2.Button));
        Assert.Equal((new GamepadId(13), GamepadAxis.RightTrigger, 14f), (axis.Gamepad, axis.Axis, axis.Value));
    }

    // Every member of the three gamepad records except ToString, which their docs name as the one that allocates.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static double ExerciseGamepadRecords(int iterations, object boxedDevice, object boxedButton, object boxedAxis)
    {
        double checksum = 0;
        for (uint i = 0; i < iterations; i++)
        {
            GamepadDeviceData device = new(new GamepadId(i + 1));
            GamepadButtonData button = new(new GamepadId(i + 1), (GamepadButton)(i % 26));
            GamepadAxisData axis = new(new GamepadId(i + 1), (GamepadAxis)(i % 6), i * 0.5f);
            device.Deconstruct(out GamepadId deviceId);
            button.Deconstruct(out GamepadId buttonId, out GamepadButton which);
            axis.Deconstruct(out GamepadId axisId, out GamepadAxis axisWhich, out float value);

            checksum += deviceId.Value + buttonId.Value + axisId.Value + (int)which + (int)axisWhich + value;
            checksum += device.GetHashCode() + button.GetHashCode() + axis.GetHashCode();
            checksum += device == (device with { }) && !(device != (device with { })) ? 1 : 0;
            checksum += button == (button with { Button = which }) && button != (button with { Gamepad = default }) ? 1 : 0;
            checksum += axis == (axis with { Value = value }) && axis != (axis with { Axis = (GamepadAxis)7 }) ? 1 : 0;
            checksum += device.Equals(boxedDevice) || button.Equals(boxedButton) || axis.Equals(boxedAxis) ? 1 : 0;
            checksum += device.Equals(device) && button.Equals(button) && axis.Equals(axis) ? 1 : 0;
        }

        return checksum;
    }
}
