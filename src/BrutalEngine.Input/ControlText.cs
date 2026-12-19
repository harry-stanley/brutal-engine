using System;
using System.Globalization;
using BrutalEngine.Platform;

namespace BrutalEngine.Input;

/// <summary>Reads and writes the text form of an <see cref="InputControl"/> (docs/design/input.md, section 1, "Text form").</summary>
/// <remarks>
/// Names come from tables built once, on this type's first use, from <c>Enum.GetNames</c> and <c>Enum.GetValues</c>,
/// which both list the members in order of value, so the same index gives a member's name and value. Afterwards
/// nothing here reads the runtime's enum name cache (<c>Enum.GetName</c>, <c>Enum.IsDefined</c>), which only a weak
/// handle keeps, so <see cref="TryParse"/> allocates nothing, even after a garbage collection.
/// </remarks>
internal static class ControlText
{
    private static readonly string[] _scancodeNames = Enum.GetNames<Scancode>();
    private static readonly Scancode[] _scancodes = Enum.GetValues<Scancode>();
    private static readonly string[] _buttonNames = Enum.GetNames<MouseButton>();
    private static readonly MouseButton[] _buttons = Enum.GetValues<MouseButton>();
    private static readonly string[] _componentNames = Enum.GetNames<AxisComponent>();

    /// <summary>Reads a control from its text form, as <see cref="InputControl.TryParse"/> documents.</summary>
    /// <param name="text">The text.</param>
    /// <param name="control">The control, or <c>default</c> when this returns <see langword="false"/>.</param>
    /// <returns><see langword="true"/> when the text is one control's text form.</returns>
    internal static bool TryParse(ReadOnlySpan<char> text, out InputControl control)
    {
        int colon = text.IndexOf(':');
        ReadOnlySpan<char> name = text[(colon + 1)..];

        // Every factory-made control has a kind other than None, so default means rejected.
        control = colon < 0 ? default : text[..colon] switch
        {
            "key" => ParseKey(name),
            "mouse" => ParseButton(name),
            "mouse-delta" => TryComponent(name, out AxisComponent c) ? InputControl.ForMouseDelta(c) : default,
            "mouse-wheel" => ParseWheel(name),
            "mouse-position" => TryComponent(name, out AxisComponent c) ? InputControl.ForMousePosition(c) : default,
            _ => default,
        };
        return control.Kind != ControlKind.None;
    }

    /// <summary>Returns the text form of <paramref name="control"/>, as <see cref="InputControl.ToString"/> documents.</summary>
    /// <param name="control">The control.</param>
    /// <returns>The text form. Allocates.</returns>
    internal static string Write(InputControl control)
    {
        uint code = control.Code;
        return control.Kind switch
        {
            ControlKind.None => "none",
            ControlKind.Key => "key:" + Name(_scancodeNames, code <= ushort.MaxValue ? Array.IndexOf(_scancodes, (Scancode)code) : -1, code),
            ControlKind.MouseButton => "mouse:" + Name(_buttonNames, code, code),
            ControlKind.MouseDelta => "mouse-delta:" + Name(_componentNames, code, code),
            ControlKind.MouseWheel => "mouse-wheel:" + Name(_componentNames, code, code),
            ControlKind.MousePosition => "mouse-position:" + Name(_componentNames, code, code),
            ControlKind.MouseWheelStep when code < 4 => "mouse-wheel:" + _componentNames[code >> 1] + ((code & 1) == 0 ? "+" : "-"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{KindText(control.Kind)}:{code}"),
        };
    }

    private static InputControl ParseKey(ReadOnlySpan<char> name)
    {
        int index = IndexOf(_scancodeNames, name);
        return index >= 0 && InputControl.IsKeyScancode(_scancodes[index]) ? InputControl.ForKey(_scancodes[index]) : default;
    }

    private static InputControl ParseButton(ReadOnlySpan<char> name)
    {
        int index = IndexOf(_buttonNames, name);
        return index >= 0 && _buttons[index] != MouseButton.None ? InputControl.ForMouseButton(_buttons[index]) : default;
    }

    // X or Y for the wheel amount; X+, X-, Y+ or Y- for a wheel step.
    private static InputControl ParseWheel(ReadOnlySpan<char> name)
    {
        if (name.Length == 2 && name[1] is '+' or '-')
        {
            return TryComponent(name[..1], out AxisComponent step) ? InputControl.ForMouseWheelStep(step, name[1] == '-') : default;
        }

        return TryComponent(name, out AxisComponent component) ? InputControl.ForMouseWheel(component) : default;
    }

    private static bool TryComponent(ReadOnlySpan<char> name, out AxisComponent component)
    {
        int index = IndexOf(_componentNames, name);
        component = (AxisComponent)Math.Max(index, 0);
        return index >= 0;
    }

    // The index of the name equal to `name` ignoring case, or -1. Never a number or a comma list, unlike Enum.TryParse.
    private static int IndexOf(string[] names, ReadOnlySpan<char> name)
    {
        for (int i = 0; i < names.Length; i++)
        {
            if (name.Equals(names[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    // The name at `index`, or the code in decimal when the index is outside the table: text TryParse rejects.
    private static string Name(string[] names, long index, uint code) =>
        index >= 0 && index < names.Length ? names[index] : code.ToString(CultureInfo.InvariantCulture);

    // The prefix of a kind whose code no factory makes; "kind-<value>" for a kind with no text form.
    private static string KindText(ControlKind kind) => kind switch
    {
        ControlKind.MouseWheelStep => "mouse-wheel",
        _ => "kind-" + ((byte)kind).ToString(CultureInfo.InvariantCulture),
    };
}
