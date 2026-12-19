using System;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ControlTextTests
{
    // Text the allocation row parses: every prefix's success path and a failure per rule.
    private static readonly string[] _accepted =
    [
        "key:Lctrl", "key:endcall", "mouse:X2", "mouse-delta:Y", "mouse-wheel:x", "mouse-wheel:Y-", "mouse-position:X",
    ];

    private static readonly string[] _rejected =
    [
        "", "none", "KEY:A", "key:", "key:Unknown", "key:4", "key:A,B", "key: A", "mouse:None", "mouse-wheel:Y*",
        "mouse-wheel:Z", "mouse-delta:Y+",
    ];

    // Every control the factories make, other than keycodes (RoundTrip_Keycodes), with the text it writes. Scancode and
    // MouseButton names come from Platform's enums; the axis and wheel texts are the design note's table.
    public static TheoryData<ControlKind, uint, string> FactoryControls()
    {
        TheoryData<ControlKind, uint, string> data = [];
        foreach (Scancode scancode in Enum.GetValues<Scancode>())
        {
            if (scancode != Scancode.Unknown)
            {
                data.Add(ControlKind.Key, (uint)scancode, "key:" + Enum.GetName(scancode));
            }
        }

        foreach (MouseButton button in Enum.GetValues<MouseButton>())
        {
            if (button != MouseButton.None)
            {
                data.Add(ControlKind.MouseButton, (uint)button, "mouse:" + Enum.GetName(button));
            }
        }

        data.Add(ControlKind.MouseDelta, 0, "mouse-delta:X");
        data.Add(ControlKind.MouseDelta, 1, "mouse-delta:Y");
        data.Add(ControlKind.MouseWheel, 0, "mouse-wheel:X");
        data.Add(ControlKind.MouseWheel, 1, "mouse-wheel:Y");
        data.Add(ControlKind.MousePosition, 0, "mouse-position:X");
        data.Add(ControlKind.MousePosition, 1, "mouse-position:Y");
        data.Add(ControlKind.MouseWheelStep, 0, "mouse-wheel:X+");
        data.Add(ControlKind.MouseWheelStep, 1, "mouse-wheel:X-");
        data.Add(ControlKind.MouseWheelStep, 2, "mouse-wheel:Y+");
        data.Add(ControlKind.MouseWheelStep, 3, "mouse-wheel:Y-");
        return data;
    }

    [Theory]
    [MemberData(nameof(FactoryControls))]
    public void RoundTrip_EveryFactoryControl(ControlKind kind, uint code, string text)
    {
        InputControl control = Make(kind, code);

        Assert.Equal(text, control.ToString());
        Assert.True(InputControl.TryParse(text, out InputControl parsed));
        Assert.Equal(control, parsed);
    }

    [Fact]
    public void RoundTrip_FactoryControlsCoverEveryMember()
    {
        // 246 scancodes (all but Unknown), 5 buttons, 3 axis kinds x 2 components, 4 wheel steps.
        Assert.Equal(246 + 5 + 6 + 4, FactoryControls().Count);
    }

    [Theory]
    [InlineData("key:lctrl", ControlKind.Key, 224u, "key:Lctrl")]
    [InlineData("key:LCTRL", ControlKind.Key, 224u, "key:Lctrl")]
    [InlineData("key:kpCOMMA", ControlKind.Key, 133u, "key:KpComma")]
    [InlineData("key:a", ControlKind.Key, 4u, "key:A")]
    [InlineData("key:n1", ControlKind.Key, 30u, "key:N1")]
    [InlineData("key:ENDCALL", ControlKind.Key, 290u, "key:Endcall")]
    [InlineData("mouse:left", ControlKind.MouseButton, 1u, "mouse:Left")]
    [InlineData("mouse:x1", ControlKind.MouseButton, 4u, "mouse:X1")]
    [InlineData("mouse-delta:x", ControlKind.MouseDelta, 0u, "mouse-delta:X")]
    [InlineData("mouse-wheel:y", ControlKind.MouseWheel, 1u, "mouse-wheel:Y")]
    [InlineData("mouse-position:y", ControlKind.MousePosition, 1u, "mouse-position:Y")]
    [InlineData("mouse-wheel:x+", ControlKind.MouseWheelStep, 0u, "mouse-wheel:X+")]
    [InlineData("mouse-wheel:y-", ControlKind.MouseWheelStep, 3u, "mouse-wheel:Y-")]
    public void Names_AnyCase_Read_DeclaredCase_Written(string text, ControlKind kind, uint code, string written)
    {
        Assert.True(InputControl.TryParse(text, out InputControl control));

        Assert.Equal(Make(kind, code), control);
        Assert.Equal(written, control.ToString());
    }

    [Theory]
    // Empty, no prefix, unknown prefixes and the text of default(InputControl).
    [InlineData("")]
    [InlineData("none")]
    [InlineData(":A")]
    [InlineData("foo:A")]
    [InlineData("keys:A")]
    [InlineData("mouse-button:Left")]
    // Prefixes match in lower case only.
    [InlineData("KEY:A")]
    [InlineData("Key:A")]
    [InlineData("MOUSE:Left")]
    [InlineData("Mouse-Delta:X")]
    [InlineData("MOUSE-WHEEL:Y+")]
    [InlineData("mouse-POSITION:X")]
    // A missing name.
    [InlineData("key")]
    [InlineData("key:")]
    [InlineData("mouse:")]
    [InlineData("mouse-delta:")]
    [InlineData("mouse-wheel:")]
    [InlineData("mouse-position:")]
    // The Unknown and None members.
    [InlineData("key:Unknown")]
    [InlineData("key:unknown")]
    [InlineData("mouse:None")]
    [InlineData("mouse:none")]
    // Numbers, which Enum.TryParse would accept.
    [InlineData("key:4")]
    [InlineData("key:0")]
    [InlineData("key:0x4")]
    [InlineData("mouse:1")]
    [InlineData("mouse-delta:0")]
    [InlineData("mouse-wheel:1")]
    [InlineData("mouse-wheel:0+")]
    // Comma lists, which Enum.TryParse would accept.
    [InlineData("key:A,B")]
    [InlineData("key:A, B")]
    [InlineData("mouse:Left,Right")]
    [InlineData("mouse-delta:X,Y")]
    // Surrounding and inner white space.
    [InlineData(" key:A")]
    [InlineData("key:A ")]
    [InlineData("key: A")]
    [InlineData("key :A")]
    [InlineData("key:\\u0009A")]
    [InlineData("key:L ctrl")]
    [InlineData("mouse-wheel:Y +")]
    [InlineData("mouse-wheel: Y+")]
    [InlineData("mouse-delta:X\\u00A0")]
    // Names no enum declares, and wheel forms that aren't X/Y with + or -.
    [InlineData("mouse:X3")]
    [InlineData("key:A:B")]
    [InlineData("key::A")]
    [InlineData("key:A\\u0000")]
    [InlineData("mouse-wheel:Z")]
    [InlineData("mouse-wheel:Y*")]
    [InlineData("mouse-wheel:Z+")]
    [InlineData("mouse-wheel:Y+-")]
    [InlineData("mouse-wheel:+")]
    [InlineData("mouse-wheel:YY")]
    [InlineData("mouse-delta:Y+")]
    [InlineData("mouse-position:X-")]
    public void TryParse_Rejects(string escaped)
    {
        // Control and non-ASCII characters are written as \uXXXX in the data, so test names stay printable.
        string text = Regex.Unescape(escaped);

        Assert.False(InputControl.TryParse(text, out InputControl control));
        Assert.Equal(default, control);
    }

    [Fact]
    public void Default_WritesNone_NoneRejected()
    {
        Assert.Equal("none", default(InputControl).ToString());
        Assert.False(InputControl.TryParse("none", out InputControl control));
        Assert.Equal(default, control);
    }

    [Theory]
    [InlineData(ControlKind.None, 5u, "none")]
    [InlineData(ControlKind.Key, 0u, "key:Unknown")]
    [InlineData(ControlKind.Key, 3u, "key:3")]
    [InlineData(ControlKind.Key, 65540u, "key:65540")] // 65540 is 4 (A) in the scancode's 16 bits
    [InlineData(ControlKind.MouseButton, 0u, "mouse:None")]
    [InlineData(ControlKind.MouseButton, 6u, "mouse:6")]
    [InlineData(ControlKind.MouseDelta, 2u, "mouse-delta:2")]
    [InlineData(ControlKind.MouseWheel, 2u, "mouse-wheel:2")]
    [InlineData(ControlKind.MousePosition, 2u, "mouse-position:2")]
    [InlineData(ControlKind.MouseWheelStep, 4u, "mouse-wheel:4")]
    [InlineData((ControlKind)99, 1u, "kind-99:1")]
    public void ToString_NonFactoryValue_WritesRejectedText(ControlKind kind, uint code, string written)
    {
        InputControl control = Forge(kind, code);

        Assert.Equal(written, control.ToString());
        Assert.False(InputControl.TryParse(written, out _));
    }

    [Fact]
    public void TryParse_DoesNotAllocate()
    {
        _ = Exercise(1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps (Enum's names).
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long accepted = Exercise(100);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(100 * _accepted.Length, accepted);
    }

    // Parses every accepted and rejected text, counting the accepted ones and folding each control into a checksum.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Exercise(int rounds)
    {
        long count = 0;
        long checksum = 0;
        for (int i = 0; i < rounds; i++)
        {
            foreach (string text in _accepted)
            {
                count += InputControl.TryParse(text, out InputControl control) ? 1 : 0;
                checksum += control.Code + (long)control.Kind;
            }

            foreach (string text in _rejected)
            {
                count += InputControl.TryParse(text, out InputControl control) ? 1 : 0;
                checksum += control.Code + (long)control.Kind;
            }
        }

        return checksum > 0 ? count : -1;
    }

    private static InputControl Make(ControlKind kind, uint code) => kind switch
    {
        ControlKind.Key => InputControl.ForKey((Scancode)code),
        ControlKind.Keycode => InputControl.ForKeycode(new Keycode(code)),
        ControlKind.MouseButton => InputControl.ForMouseButton((MouseButton)code),
        ControlKind.MouseDelta => InputControl.ForMouseDelta((AxisComponent)code),
        ControlKind.MouseWheel => InputControl.ForMouseWheel((AxisComponent)code),
        ControlKind.MouseWheelStep => InputControl.ForMouseWheelStep((AxisComponent)(code >> 1), (code & 1) != 0),
        ControlKind.MousePosition => InputControl.ForMousePosition((AxisComponent)code),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // A control no factory makes. InputControl declares its code first (offset 0) and its kind second (offset 4), and
    // InputControlTests.Layout_SizeAndFields pins its 8 bytes; every supported target is little-endian.
    private static InputControl Forge(ControlKind kind, uint code)
    {
        ulong raw = code | ((ulong)kind << 32);
        return Unsafe.As<ulong, InputControl>(ref raw);
    }
}
