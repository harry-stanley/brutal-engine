using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class InputControlTests
{
    // The factories, by the names the theories use. Arguments are passed as numbers so undefined values reach them.
    private const string Key = "key";
    private const string KeycodeFactory = "keycode";
    private const string Button = "mouse-button";
    private const string Delta = "mouse-delta";
    private const string Wheel = "mouse-wheel";
    private const string WheelStep = "mouse-wheel-step";
    private const string Position = "mouse-position";

    [Theory]
    // Key: the scancode's value, from the first member, across the gaps between member ranges, to the last member.
    [InlineData(Key, 4u, false, ControlKind.Key, 4u)] // A
    [InlineData(Key, 44u, false, ControlKind.Key, 44u)] // Space
    [InlineData(Key, 224u, false, ControlKind.Key, 224u)] // Lctrl
    [InlineData(Key, 290u, false, ControlKind.Key, 290u)] // Endcall, the last member
    // Keycode: the value, a character and a non-character key.
    [InlineData(KeycodeFactory, 97u, false, ControlKind.Keycode, 97u)]
    [InlineData(KeycodeFactory, 0x4000003Au, false, ControlKind.Keycode, 0x4000003Au)]
    // MouseButton: 1-5.
    [InlineData(Button, 1u, false, ControlKind.MouseButton, 1u)]
    [InlineData(Button, 2u, false, ControlKind.MouseButton, 2u)]
    [InlineData(Button, 3u, false, ControlKind.MouseButton, 3u)]
    [InlineData(Button, 4u, false, ControlKind.MouseButton, 4u)]
    [InlineData(Button, 5u, false, ControlKind.MouseButton, 5u)]
    // The axis controls: the component.
    [InlineData(Delta, 0u, false, ControlKind.MouseDelta, 0u)]
    [InlineData(Delta, 1u, false, ControlKind.MouseDelta, 1u)]
    [InlineData(Wheel, 0u, false, ControlKind.MouseWheel, 0u)]
    [InlineData(Wheel, 1u, false, ControlKind.MouseWheel, 1u)]
    [InlineData(Position, 0u, false, ControlKind.MousePosition, 0u)]
    [InlineData(Position, 1u, false, ControlKind.MousePosition, 1u)]
    // MouseWheelStep: 0 X+, 1 X-, 2 Y+, 3 Y-.
    [InlineData(WheelStep, 0u, false, ControlKind.MouseWheelStep, 0u)]
    [InlineData(WheelStep, 0u, true, ControlKind.MouseWheelStep, 1u)]
    [InlineData(WheelStep, 1u, false, ControlKind.MouseWheelStep, 2u)]
    [InlineData(WheelStep, 1u, true, ControlKind.MouseWheelStep, 3u)]
    public void Factories_KindAndCode(string factory, uint argument, bool negative, ControlKind kind, uint code)
    {
        InputControl control = Create(factory, argument, negative);

        Assert.Equal(kind, control.Kind);
        Assert.Equal(code, control.Code);
    }

    [Theory]
    [InlineData(ControlKind.None, false, false)]
    [InlineData(ControlKind.Key, true, false)]
    [InlineData(ControlKind.Keycode, true, false)]
    [InlineData(ControlKind.MouseButton, true, false)]
    [InlineData(ControlKind.MouseDelta, false, true)]
    [InlineData(ControlKind.MouseWheel, false, true)]
    [InlineData(ControlKind.MouseWheelStep, true, false)]
    [InlineData(ControlKind.MousePosition, false, false)]
    public void Flags_PerKind(ControlKind kind, bool buttonLike, bool delta)
    {
        InputControl control = OfKind(kind);

        Assert.Equal(kind, control.Kind);
        Assert.Equal(buttonLike, control.IsButtonLike);
        Assert.Equal(delta, control.IsDelta);
    }

    [Fact]
    public void Flags_TableCoversEveryKind()
    {
        // Flags_PerKind lists every member; a kind added without a row fails here.
        Assert.Equal(8, Enum.GetValues<ControlKind>().Length);
    }

    [Fact]
    public void Default_IsUnbound()
    {
        InputControl control = default;

        Assert.Equal(ControlKind.None, control.Kind);
        Assert.Equal(0u, control.Code);
    }

    [Theory]
    [InlineData(0u)] // Unknown
    [InlineData(1u)]
    [InlineData(3u)] // just below A
    [InlineData(130u)] // just above Volumedown, the end of the first range
    [InlineData(132u)] // just below KpComma
    [InlineData(165u)]
    [InlineData(175u)]
    [InlineData(222u)]
    [InlineData(223u)]
    [InlineData(232u)]
    [InlineData(256u)]
    [InlineData(291u)] // just above Endcall, the last member
    [InlineData(0x8000u)]
    [InlineData(65535u)]
    public void ForKey_UnknownOrUndefined_Throws(uint value)
    {
        ArgumentOutOfRangeException e =
            Assert.Throws<ArgumentOutOfRangeException>(() => InputControl.ForKey((Scancode)value));

        Assert.Equal("scancode", e.ParamName);
    }

    [Fact]
    public void ForKey_AcceptsExactlyTheDefinedScancodes()
    {
        // The factory checks members by value ranges; Enum.IsDefined is the reference. Every ushort value.
        for (int value = 0; value <= ushort.MaxValue; value++)
        {
            var scancode = (Scancode)value;
            bool expected = scancode != Scancode.Unknown && Enum.IsDefined(scancode);

            Assert.True(expected == InputControl.IsKeyScancode(scancode), $"Scancode value {value}");
        }
    }

    [Fact]
    public void ForKeycode_Zero_Throws()
    {
        ArgumentOutOfRangeException e =
            Assert.Throws<ArgumentOutOfRangeException>(() => InputControl.ForKeycode(default));

        Assert.Equal("keycode", e.ParamName);
    }

    [Theory]
    [InlineData((byte)0)] // None
    [InlineData((byte)6)] // just above X2
    [InlineData((byte)255)]
    public void ForMouseButton_NoneOrUndefined_Throws(byte value)
    {
        ArgumentOutOfRangeException e =
            Assert.Throws<ArgumentOutOfRangeException>(() => InputControl.ForMouseButton((MouseButton)value));

        Assert.Equal("button", e.ParamName);
    }

    [Theory]
    [InlineData(Delta, 2u, false)]
    [InlineData(Delta, 255u, false)]
    [InlineData(Wheel, 2u, false)]
    [InlineData(Wheel, 255u, false)]
    [InlineData(WheelStep, 2u, false)]
    [InlineData(WheelStep, 2u, true)]
    [InlineData(WheelStep, 255u, true)]
    [InlineData(Position, 2u, false)]
    [InlineData(Position, 255u, false)]
    public void AxisFactories_UndefinedComponent_Throws(string factory, uint component, bool negative)
    {
        ArgumentOutOfRangeException e =
            Assert.Throws<ArgumentOutOfRangeException>(() => Create(factory, component, negative));

        Assert.Equal("component", e.ParamName);
    }

    [Theory]
    [InlineData(Key, 4u, false)] // A, the first member
    [InlineData(Key, 129u, false)] // the last of each member range, and the first of the next
    [InlineData(Key, 133u, false)]
    [InlineData(Key, 164u, false)]
    [InlineData(Key, 176u, false)]
    [InlineData(Key, 221u, false)]
    [InlineData(Key, 231u, false)]
    [InlineData(Key, 257u, false)]
    [InlineData(Key, 290u, false)] // Endcall, the last member
    [InlineData(KeycodeFactory, 1u, false)]
    [InlineData(KeycodeFactory, uint.MaxValue, false)]
    [InlineData(Button, 1u, false)] // Left
    [InlineData(Button, 5u, false)] // X2
    [InlineData(Delta, 0u, false)]
    [InlineData(Delta, 1u, false)]
    [InlineData(Wheel, 0u, false)]
    [InlineData(Wheel, 1u, false)]
    [InlineData(WheelStep, 0u, true)]
    [InlineData(WheelStep, 1u, false)]
    [InlineData(Position, 0u, false)]
    [InlineData(Position, 1u, false)]
    public void Factories_RangeEdges_Accepted(string factory, uint argument, bool negative)
    {
        InputControl control = Create(factory, argument, negative);

        Assert.NotEqual(ControlKind.None, control.Kind);
    }

    [Fact]
    public void Equality_KindAndCode()
    {
        // Pairs that share a code across kinds (0 and 1 for the axis controls, 1 for a key code and the left button)
        // and a kind across codes.
        InputControl[] controls =
        [
            default,
            InputControl.ForKey(Scancode.A),
            InputControl.ForKey(Scancode.B),
            InputControl.ForKeycode(new Keycode(1)),
            InputControl.ForKeycode(new Keycode(4)),
            InputControl.ForMouseButton(MouseButton.Left),
            InputControl.ForMouseButton(MouseButton.X1),
            InputControl.ForMouseDelta(AxisComponent.X),
            InputControl.ForMouseDelta(AxisComponent.Y),
            InputControl.ForMouseWheel(AxisComponent.X),
            InputControl.ForMouseWheel(AxisComponent.Y),
            InputControl.ForMouseWheelStep(AxisComponent.X, false),
            InputControl.ForMouseWheelStep(AxisComponent.X, true),
            InputControl.ForMousePosition(AxisComponent.X),
            InputControl.ForMousePosition(AxisComponent.Y),
        ];

        for (int i = 0; i < controls.Length; i++)
        {
            for (int j = 0; j < controls.Length; j++)
            {
                InputControl a = controls[i];
                InputControl b = controls[j];
                bool expected = i == j;

                Assert.True(expected == a.Equals(b), $"{i} Equals {j}");
                Assert.True(expected == (a == b), $"{i} == {j}");
                Assert.True(expected != (a != b), $"{i} != {j}");
            }
        }
    }

    [Fact]
    public void Equality_SameKindAndCode_EqualWithSameHashCode()
    {
        var a = InputControl.ForMouseWheelStep(AxisComponent.Y, true);
        var b = InputControl.ForMouseWheelStep(AxisComponent.Y, true);

        Assert.True(a.Equals(b));
        Assert.True(a == b);
        Assert.True(a.Equals((object)b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.Equal(default(InputControl), default);
    }

    [Fact]
    public void Construction_OnlyThroughTheFactories()
    {
        Assert.Empty(typeof(InputControl).GetConstructors(BindingFlags.Instance | BindingFlags.Public));
    }

    [Fact]
    public void Layout_SizeAndFields()
    {
        FieldInfo[] fields = typeof(InputControl).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        string[] actual = [.. fields.Select(f => f.FieldType.Name + " " + f.Name).Order(StringComparer.Ordinal)];

        Assert.Equal(["ControlKind _kind", "UInt32 _code"], actual);
        Assert.Equal(8, Unsafe.SizeOf<InputControl>());
    }

    [Fact]
    public void Members_DoNotAllocate()
    {
        object boxed = InputControl.ForKey(Scancode.Space);
        _ = Exercise(boxed, 1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps (Enum.IsDefined's).
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(boxed, 1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.NotEqual(0, checksum);
    }

    // Calls every factory and every member except ToString, folding each result into the checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(object boxed, int rounds)
    {
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            var component = (AxisComponent)(i & 1);
            checksum += Fold(InputControl.ForKey((Scancode)(4 + (i % 100))));
            checksum += Fold(InputControl.ForKeycode(new Keycode((uint)i + 1)));
            checksum += Fold(InputControl.ForMouseButton((MouseButton)(1 + (i % 5))));
            checksum += Fold(InputControl.ForMouseDelta(component));
            checksum += Fold(InputControl.ForMouseWheel(component));
            checksum += Fold(InputControl.ForMouseWheelStep(component, (i & 2) != 0));
            checksum += Fold(InputControl.ForMousePosition(component));
            checksum += Fold(default);

            var key = InputControl.ForKey(Scancode.Space);
            checksum += key.GetHashCode();
            checksum += key.Equals(boxed) ? 1 : 0;
            checksum += key == InputControl.ForMouseDelta(component) ? 1 : 0;
            checksum += key != InputControl.ForMouseDelta(component) ? 1 : 0;
        }

        return checksum;
    }

    private static long Fold(InputControl control)
    {
        long value = (long)control.Kind + control.Code;
        value += control.IsButtonLike ? 3 : 0;
        value += control.IsDelta ? 5 : 0;
        return value + (control.Equals(control) ? 1 : 0);
    }

    private static InputControl OfKind(ControlKind kind) => kind switch
    {
        ControlKind.None => default,
        ControlKind.Key => InputControl.ForKey(Scancode.W),
        ControlKind.Keycode => InputControl.ForKeycode(new Keycode(105)),
        ControlKind.MouseButton => InputControl.ForMouseButton(MouseButton.Right),
        ControlKind.MouseDelta => InputControl.ForMouseDelta(AxisComponent.Y),
        ControlKind.MouseWheel => InputControl.ForMouseWheel(AxisComponent.Y),
        ControlKind.MouseWheelStep => InputControl.ForMouseWheelStep(AxisComponent.Y, true),
        ControlKind.MousePosition => InputControl.ForMousePosition(AxisComponent.Y),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static InputControl Create(string factory, uint argument, bool negative) => factory switch
    {
        Key => InputControl.ForKey((Scancode)argument),
        KeycodeFactory => InputControl.ForKeycode(new Keycode(argument)),
        Button => InputControl.ForMouseButton((MouseButton)argument),
        Delta => InputControl.ForMouseDelta((AxisComponent)argument),
        Wheel => InputControl.ForMouseWheel((AxisComponent)argument),
        WheelStep => InputControl.ForMouseWheelStep((AxisComponent)argument, negative),
        Position => InputControl.ForMousePosition((AxisComponent)argument),
        _ => throw new ArgumentOutOfRangeException(nameof(factory)),
    };
}
