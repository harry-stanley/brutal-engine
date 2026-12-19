using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed class ControlTextTests
{
    // Text the allocation row parses: every prefix's success path and a failure per rule.
    private static readonly string[] _accepted =
    [
        "key:Lctrl", "key:endcall", "mouse:X2", "mouse-delta:Y", "mouse-wheel:x", "mouse-wheel:Y-", "mouse-position:X",
        "keycode:i", "keycode:I", "keycode:\u00E9", "keycode:\uD83D\uDE00", "keycode:0x4000003A", "keycode:0x0000004a",
    ];

    private static readonly string[] _rejected =
    [
        "", "none", "KEY:A", "key:", "key:Unknown", "key:4", "key:A,B", "key: A", "mouse:None", "mouse-wheel:Y*",
        "mouse-wheel:Z", "mouse-delta:Y+", "KEYCODE:a", "keycode:", "keycode:ab", "keycode: ", "keycode:\uD800",
        "keycode:\0", "keycode:0x4000003", "keycode:0x4000003G", "keycode:0x00000000", "keycode:\u200B",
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
    public void RoundTrip_Keycodes()
    {
        // Every range with its own rule: ASCII (letters, white space and controls), the rest of the scalar values, the
        // surrogates and the values past Unicode (non-character keys, the bit-30 keys among them).
        var values = Gen.OneOf(
            Gen.UInt[1, 0x7F], Gen.UInt[0x80, 0xD7FF], Gen.UInt[0xD800, 0xDFFF], Gen.UInt[0xE000, 0x10FFFF],
            Gen.UInt[0x110000, uint.MaxValue]);

        values.Sample(value =>
        {
            var control = InputControl.ForKeycode(new Keycode(value));
            string text = control.ToString();

            Assert.Equal(ExpectedKeycodeText(value), text);
            Assert.True(InputControl.TryParse(text, out InputControl parsed));
            Assert.Equal(control, parsed);
        });
    }

    [Theory]
    [InlineData(0x61u, "keycode:a")]
    [InlineData(0x21u, "keycode:!")]
    [InlineData(0x7Eu, "keycode:~")]
    // The separator as the key: the text splits at its first colon.
    [InlineData(0x3Au, "keycode::")]
    // The neighbours of A-Z are written as characters; A-Z themselves in hex, since the character form folds them.
    [InlineData(0x40u, "keycode:@")]
    [InlineData(0x5Bu, "keycode:[")]
    [InlineData(0x41u, "keycode:0x00000041")]
    [InlineData(0x49u, "keycode:0x00000049")]
    [InlineData(0x5Au, "keycode:0x0000005A")]
    // White space and controls in hex: Space, Tab, Return, Escape, Backspace, Delete, NEL, no-break and ideographic
    // spaces, the line separator.
    [InlineData(0x20u, "keycode:0x00000020")]
    [InlineData(0x09u, "keycode:0x00000009")]
    [InlineData(0x0Du, "keycode:0x0000000D")]
    [InlineData(0x1Bu, "keycode:0x0000001B")]
    [InlineData(0x08u, "keycode:0x00000008")]
    [InlineData(0x7Fu, "keycode:0x0000007F")]
    [InlineData(0x85u, "keycode:0x00000085")]
    [InlineData(0xA0u, "keycode:0x000000A0")]
    [InlineData(0x3000u, "keycode:0x00003000")]
    [InlineData(0x2028u, "keycode:0x00002028")]
    // Format characters (Cf), invisible too, in hex: zero-width space, soft hyphen, the byte order mark.
    [InlineData(0x200Bu, "keycode:0x0000200B")]
    [InlineData(0xADu, "keycode:0x000000AD")]
    [InlineData(0xFEFFu, "keycode:0x0000FEFF")]
    // Other scalars as themselves, no folding outside ASCII; a surrogate pair is one character.
    [InlineData(0xE9u, "keycode:\\u00E9")]
    [InlineData(0xC9u, "keycode:\\u00C9")]
    [InlineData(0x1F600u, "keycode:\\uD83D\\uDE00")]
    [InlineData(0x10FFFFu, "keycode:\\uDBFF\\uDFFF")]
    // Non-characters in hex.
    [InlineData(0xD800u, "keycode:0x0000D800")]
    [InlineData(0xDFFFu, "keycode:0x0000DFFF")]
    [InlineData(0x110000u, "keycode:0x00110000")]
    [InlineData(0x4000003Au, "keycode:0x4000003A")]
    [InlineData(0xFFFFFFFFu, "keycode:0xFFFFFFFF")]
    public void Keycode_ToString_CharacterOrHex(uint value, string escaped)
    {
        string text = Regex.Unescape(escaped);
        var control = InputControl.ForKeycode(new Keycode(value));

        Assert.Equal(text, control.ToString());
        Assert.True(InputControl.TryParse(text, out InputControl parsed));
        Assert.Equal(control, parsed);
    }

    [Theory]
    // ASCII upper-case letters fold to lower case in the character form.
    [InlineData("keycode:I", 0x69u, "keycode:i")]
    [InlineData("keycode:A", 0x61u, "keycode:a")]
    [InlineData("keycode:Z", 0x7Au, "keycode:z")]
    [InlineData("keycode:i", 0x69u, "keycode:i")]
    [InlineData("keycode:0", 0x30u, "keycode:0")]
    [InlineData("keycode:x", 0x78u, "keycode:x")]
    [InlineData("keycode::", 0x3Au, "keycode::")]
    // Their neighbours and every other scalar keep their value.
    [InlineData("keycode:@", 0x40u, "keycode:@")]
    [InlineData("keycode:[", 0x5Bu, "keycode:[")]
    [InlineData("keycode:\\u00E9", 0xE9u, "keycode:\\u00E9")]
    [InlineData("keycode:\\u00C9", 0xC9u, "keycode:\\u00C9")]
    [InlineData("keycode:\\u0130", 0x130u, "keycode:\\u0130")]
    [InlineData("keycode:\\uD83D\\uDE00", 0x1F600u, "keycode:\\uD83D\\uDE00")]
    // The hex form takes either case of digits and never folds; a character key is written back as its character.
    [InlineData("keycode:0x00000049", 0x49u, "keycode:0x00000049")]
    [InlineData("keycode:0x00000069", 0x69u, "keycode:i")]
    [InlineData("keycode:0x4000003a", 0x4000003Au, "keycode:0x4000003A")]
    [InlineData("keycode:0x00000020", 0x20u, "keycode:0x00000020")]
    [InlineData("keycode:0x00000001", 0x1u, "keycode:0x00000001")]
    [InlineData("keycode:0xffffffff", 0xFFFFFFFFu, "keycode:0xFFFFFFFF")]
    public void Keycode_AsciiUpperFolds_OthersKept(string escaped, uint value, string written)
    {
        Assert.True(InputControl.TryParse(Regex.Unescape(escaped), out InputControl control));

        Assert.Equal(InputControl.ForKeycode(new Keycode(value)), control);
        Assert.Equal(Regex.Unescape(written), control.ToString());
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
    // Keycode: an upper-case prefix, no character, two characters, a lone or reversed surrogate.
    [InlineData("KEYCODE:a")]
    [InlineData("Keycode:a")]
    [InlineData("keycode")]
    [InlineData("keycode:")]
    [InlineData("keycode:ab")]
    [InlineData("keycode:aa")]
    [InlineData("keycode:\\u00E9!")]
    [InlineData("keycode:\\uD83D\\uDE00a")]
    [InlineData("keycode:\\uD800")]
    [InlineData("keycode:\\uDC00")]
    [InlineData("keycode:\\uD800a")]
    [InlineData("keycode:\\uDE00\\uD83D")]
    // Keycode: scalars only the hex form names: NUL (not a character), white space, controls and format characters.
    [InlineData("keycode:\\u0000")]
    [InlineData("keycode: ")]
    [InlineData("keycode:\\u0009")]
    [InlineData("keycode:\\u000D")]
    [InlineData("keycode:\\u001B")]
    [InlineData("keycode:\\u007F")]
    [InlineData("keycode:\\u0085")]
    [InlineData("keycode:\\u00A0")]
    [InlineData("keycode:\\u3000")]
    [InlineData("keycode:\\u200B")]
    [InlineData("keycode:\\u00AD")]
    [InlineData("keycode:\\uFEFF")]
    [InlineData(" keycode:a")]
    [InlineData("keycode:a ")]
    [InlineData("keycode: a")]
    // Keycode hex form: 7 or 9 digits, a non-hex digit, zero, an upper-case X, signs, white space, separators.
    [InlineData("keycode:0x")]
    [InlineData("keycode:0x4000003")]
    [InlineData("keycode:0x4000003A0")]
    [InlineData("keycode:0x000000049")]
    [InlineData("keycode:0x0000000049")]
    [InlineData("keycode:0x4000003G")]
    [InlineData("keycode:0x00000000")]
    [InlineData("keycode:0X4000003A")]
    [InlineData("keycode:0x+000003A")]
    [InlineData("keycode:0x-000003A")]
    [InlineData("keycode:0x 000003A")]
    [InlineData("keycode:0x4000003A ")]
    [InlineData("keycode:0x4000_03A")]
    [InlineData("keycode:0x\\uFF10000003A")]
    [InlineData("keycode:4000003A")]
    [InlineData("keycode:0x0x40003A")]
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
    [InlineData(ControlKind.Keycode, 0u, "keycode:0x00000000")]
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

    // The design note's keycode text: the character for a character key, except ASCII upper-case letters (the character
    // form folds them), white space, controls and format characters; 0x and 8 upper-case hex digits otherwise.
    private static string ExpectedKeycodeText(uint value)
    {
        bool asCharacter = Rune.TryCreate(value, out Rune rune) && value != 0 && value is not (>= 0x41 and <= 0x5A)
            && !Rune.IsWhiteSpace(rune) && !Rune.IsControl(rune) && Rune.GetUnicodeCategory(rune) != UnicodeCategory.Format;
        return asCharacter ? "keycode:" + rune : "keycode:0x" + value.ToString("X8", CultureInfo.InvariantCulture);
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
