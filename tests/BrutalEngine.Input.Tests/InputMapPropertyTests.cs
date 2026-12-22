using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

// Random valid maps pass InputMap.Create, and the same maps with one binding rule broken fail with that rule's message.
public sealed class InputMapPropertyTests
{
    private const string CodeRule = "expected a defined kind other than None and a code in its range";

    private static readonly Gen<AxisComponent> _component = Pick(AxisComponent.X, AxisComponent.Y);

    private static readonly Gen<InputControl> _buttonLike = Gen.OneOf(
        Pick([.. Enum.GetValues<Scancode>().Except([Scancode.Unknown])]).Select(InputControl.ForKey),
        Gen.UInt[1, uint.MaxValue].Select(code => InputControl.ForKeycode(new Keycode(code))),
        // Characters, which the full range hardly reaches. Most of these are written as the character, the rest in hex.
        Gen.UInt[0x21, 0x2FF].Select(code => InputControl.ForKeycode(new Keycode(code))),
        Gen.Int[1, 5].Select(button => InputControl.ForMouseButton((MouseButton)button)),
        Gen.Select(_component, Gen.Bool, InputControl.ForMouseWheelStep));

    private static readonly Gen<InputControl> _delta =
        Gen.OneOf(_component.Select(InputControl.ForMouseDelta), _component.Select(InputControl.ForMouseWheel));

    private static readonly Gen<InputControl> _level = _component.Select(InputControl.ForMousePosition);

    private static readonly Gen<InputControl> _axis = Gen.OneOf(_delta, _level);

    // Controls no factory makes: button-like kinds with a code out of range, and every other way to be invalid.
    private static readonly Gen<InputControl> _invalidButtonLike = Gen.OneOf(
        Gen.OneOf(Gen.UInt[0, 3], Gen.UInt[291, uint.MaxValue]).Select(code => Forged.Control(ControlKind.Key, code)),
        Gen.Const(Forged.Control(ControlKind.Keycode, 0)),
        Gen.OneOf(Gen.Const(0u), Gen.UInt[6, uint.MaxValue]).Select(code => Forged.Control(ControlKind.MouseButton, code)),
        Gen.UInt[4, uint.MaxValue].Select(code => Forged.Control(ControlKind.MouseWheelStep, code)));

    private static readonly Gen<InputControl> _invalidKind = Gen.OneOf(
        Gen.UInt[1, uint.MaxValue].Select(code => Forged.Control(ControlKind.None, code)),
        Gen.Select(Gen.Int[8, 255], Gen.UInt, (kind, code) => Forged.Control((ControlKind)kind, code)));

    private static readonly Gen<InputControl> _invalid = Gen.OneOf(
        _invalidButtonLike,
        Gen.Select(
            Pick(ControlKind.MouseDelta, ControlKind.MouseWheel, ControlKind.MousePosition),
            Gen.UInt[2, uint.MaxValue],
            Forged.Control),
        _invalidKind);

    private static readonly Gen<InputProcessor> _processor = Gen.OneOf(
        Gen.Int[0, 99].SelectMany(lower => Gen.Int[lower + 1, 100].Select(upper => InputProcessor.Deadzone(lower / 100f, upper / 100f))),
        Gen.Select(Gen.Single[-1000f, 1000f], Gen.Single[-1000f, 1000f], InputProcessor.Scale),
        Gen.Select(Gen.Bool, Gen.Bool, InputProcessor.Invert),
        Gen.Const(InputProcessor.Normalize()));

    private static readonly Gen<InputBinding> _axisComposite = Gen.OneOf(
        Composite(CompositeKind.Axis1D, _buttonLike, CompositePart.Negative, CompositePart.Positive),
        Composite(CompositeKind.Axis2D, _buttonLike, CompositePart.Up, CompositePart.Down, CompositePart.Left, CompositePart.Right));

    private static readonly Gen<InputBinding> _vector2 = Gen.OneOf(
        Composite(CompositeKind.Vector2, _delta, CompositePart.X, CompositePart.Y),
        Composite(CompositeKind.Vector2, _level, CompositePart.X, CompositePart.Y));

    private static readonly Gen<InputBinding> _composite = Gen.OneOf(_axisComposite, _vector2);

    private static readonly Gen<InputBinding> _simple = Finish(Gen.OneOf(_buttonLike, _axis).Select(Simple));

    private static readonly Gen<InputActionDefinition> _action = Gen.Enum<ActionKind>().SelectMany(Action);

    private static readonly Gen<InputContextDefinition> _context =
        Gen.Select(_action.Array[0, 3], Gen.Bool, Gen.Bool, (actions, textEntry, blocksLowerContexts) => new InputContextDefinition
        {
            Name = "context",
            Actions = actions,
            TextEntry = textEntry,
            BlocksLowerContexts = blocksLowerContexts,
        });

    private static readonly Gen<InputMapDefinition> _map = _context.Array[1, 3].Select(contexts => new InputMapDefinition
    {
        Name = "player",
        Contexts = [.. contexts.Select((context, c) => context with
        {
            Name = Text($"c{c}"),
            Actions = [.. context.Actions.Select((action, a) => action with { Name = Text($"c{c}.a{a}") })],
        })],
    });

    // One generator per rule, in the order the rules run: a valid binding with that rule broken, and the end of its
    // message from after the binding's index on. No earlier rule is broken, and a later one only by two of them: a simple
    // binding without a control also breaks the control code rule, and an invalid modifier that isn't button-like the
    // modifier rule. None can leave the binding valid, so none is filtered.
    private static readonly (string Rule, Gen<Corruption> Corruption)[] _corruptions =
    [
        ("control", Gen.OneOf(
            Gen.Select(_composite, Gen.OneOf(_buttonLike, _axis), (binding, control) => new Corruption(
                binding with { Control = control },
                $": {binding.Composite} composite with a control of its own, expected controls in its parts only")),
            _simple.Select(binding => new Corruption(
                binding with { Control = default }, $": no control, expected one in a simple binding")))),
        ("part set", Gen.OneOf(
            Gen.Select(_composite, Gen.Int[0, 3], Gen.Int[0, 2], Gen.Byte, BreakPartSet),
            Gen.Select(_simple, _composite, (binding, composite) => new Corruption(
                binding with { Parts = composite.Parts }, $": {composite.Parts.Count} parts, expected none in a simple binding")))),
        ("part kind", Gen.Select(_axisComposite, Gen.Int[0, 3], _axis, (binding, item, control) => BreakPart(
            binding, item, control, $"{control.Kind} control, expected a button-like control for an {binding.Composite} part"))),
        ("vector part", Gen.OneOf(
            Gen.Select(_vector2, Gen.Int[0, 1], _buttonLike, (binding, item, control) => BreakPart(
                binding, item, control, $"{control.Kind} control, expected a delta or level control for a Vector2 part")),
            Gen.Select(_vector2, _delta, _level, (binding, delta, level) =>
            {
                InputControl first = binding.Parts[0].Control;
                InputControl other = first.IsDelta ? level : delta;
                return BreakPart(binding, 1, other,
                    $"{other.Kind} control beside part 0's {first.Kind} control, expected all delta or all level controls");
            }))),
        ("control code", Gen.OneOf(
            Gen.Select(_simple, _invalid, (binding, control) => new Corruption(
                binding with { Control = control }, $": control of kind {control.Kind} and code {control.Code}, {CodeRule}")),
            Gen.Select(_axisComposite, Gen.Int[0, 3], _invalidButtonLike, (binding, item, control) => BreakPart(
                binding, item, control, $"control of kind {control.Kind} and code {control.Code}, {CodeRule}")),
            Gen.Select(_vector2, Gen.Int[0, 1], _invalidKind, (binding, item, control) => BreakPart(
                binding, item, control, $"control of kind {control.Kind} and code {control.Code}, {CodeRule}")),
            BreakModifier(_invalid, control => $"control of kind {control.Kind} and code {control.Code}, {CodeRule}"))),
        ("modifier", BreakModifier(_axis, control => $"{control.Kind} control, expected a button-like control for a modifier")),
        ("processor kind", BreakProcessor(
            "a defined kind other than None",
            Gen.Select(Gen.OneOf(Gen.Const(0), Gen.Int[5, 255]), Gen.Single, Gen.Single, (kind, x, y) =>
                Forged.Processor((ProcessorKind)kind, x, y)))),
        ("processor arguments", Gen.OneOf(
            BreakProcessor("0 <= lower < upper <= 1", Gen.OneOf(
                Gen.Select(Gen.Int[0, 100], Gen.Int[0, 100], (a, b) =>
                    Forged.Processor(ProcessorKind.Deadzone, Math.Max(a, b) / 100f, Math.Min(a, b) / 100f)),
                Bad(ProcessorKind.Deadzone, float.NaN, -0.25f, 1.25f))),
            BreakProcessor("finite values", Bad(ProcessorKind.Scale, float.NaN, float.PositiveInfinity, float.NegativeInfinity)),
            BreakProcessor("0 or 1 for each", Bad(ProcessorKind.Invert, float.NaN, 0.5f, -1f, 2f)),
            BreakProcessor("0 for both", Bad(ProcessorKind.Normalize, float.NaN, 0.5f, -1f, 1f)))),
    ];

    // Random valid maps, for the tests of other classes.
    internal static Gen<InputMapDefinition> ValidMap => _map;

    [Fact]
    public void ValidMaps_Pass()
    {
        _map.Sample(
            map =>
            {
                Result<InputMap> result = InputMap.Create(map);

                Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
            },
            iter: 1000);
    }

    [Fact]
    public void SingleCorruption_FailsWithItsRule()
    {
        int[] runs = new int[_corruptions.Length];
        Gen<int> index = Gen.Int[0, 11];

        Gen.Int[0, _corruptions.Length - 1]
            .SelectMany(rule => _corruptions[rule].Corruption.Select(corruption => (Rule: rule, corruption.Binding, corruption.Error)))
            .SelectMany(broken => Gen.Select(_map, Action(KindFor(broken.Binding)), index, index, index, (map, host, c, a, b) =>
                (broken.Rule, Case: Insert(map, host, broken.Binding, broken.Error, c, a, b))))
            .Sample(
                sample =>
                {
                    Interlocked.Increment(ref runs[sample.Rule]);

                    Result<InputMap> result = InputMap.Create(sample.Case.Map);

                    Assert.True(result.IsFailure, $"The map was created, expected: {sample.Case.Error}");
                    Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
                    Assert.Equal(sample.Case.Error, result.Error.Message);
                },
                iter: 4000);

        // About 500 runs each: a rule with few would hardly be tested.
        TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", _corruptions.Select((c, i) => $"{c.Rule}: {runs[i]}")));
        Assert.All(runs, count => Assert.InRange(count, 100, 4000));
    }

    // Puts the broken binding among an action's own, and that action among a map's.
    private static (InputMapDefinition Map, string Error) Insert(
        InputMapDefinition map, InputActionDefinition host, InputBinding broken, FormattableString error, int c, int a, int b)
    {
        InputContextDefinition[] contexts = [.. map.Contexts];
        c %= contexts.Length;
        List<InputActionDefinition> actions = [.. contexts[c].Actions];
        a %= actions.Count + 1;
        List<InputBinding> bindings = [.. host.Bindings];
        b %= bindings.Count + 1;
        bindings.Insert(b, broken);
        actions.Insert(a, host with { Bindings = bindings });
        contexts[c] = contexts[c] with { Actions = actions };
        return (map with { Contexts = contexts }, Text($"input map 'player': context 'c{c}' action {a} binding {b}{error}"));
    }

    private static Corruption BreakPartSet(InputBinding binding, int item, int fault, byte value)
    {
        List<CompositeControl> parts = [.. binding.Parts];
        CompositePart[] kinds = [.. parts.Select(p => p.Part).Order()];
        item %= parts.Count;
        CompositePart part = parts[item].Part;
        FormattableString place;
        if (fault == 0)
        {
            parts.RemoveAt(item);
            place = $": no";
        }
        else if (fault == 1)
        {
            parts.Add(parts[item]);
            place = $" part {parts.Count - 1}:";
        }
        else
        {
            // The first value from the random one on that isn't one of the kind's parts.
            part = Enumerable.Range(value, 9).Select(v => (CompositePart)v).First(p => !kinds.Contains(p));
            parts[item] = parts[item] with { Part = part };
            place = $" part {item}:";
        }

        return new(binding with { Parts = parts }, $"{place} {part} part, expected each of {string.Join(", ", kinds)} once");
    }

    private static Corruption BreakPart(InputBinding binding, int item, InputControl control, FormattableString error)
    {
        CompositeControl[] parts = [.. binding.Parts];
        item %= parts.Length;
        parts[item] = parts[item] with { Control = control };
        return new(binding with { Parts = parts }, $" part {item}: {error}");
    }

    private static Gen<Corruption> BreakModifier(Gen<InputControl> bad, Func<InputControl, FormattableString> error) =>
        Gen.Select(Gen.OneOf(_simple, _composite), Gen.Int[0, 3], bad, (binding, item, control) =>
        {
            List<InputControl> modifiers = [.. binding.Modifiers.Take(3)];
            item %= modifiers.Count + 1;
            modifiers.Insert(item, control);
            return new Corruption(binding with { Modifiers = modifiers }, $" modifier {item}: {error(control)}");
        });

    private static Gen<Corruption> BreakProcessor(string expected, Gen<InputProcessor> bad) =>
        Gen.Select(Gen.OneOf(_simple, _composite), Gen.Int[0, 7], bad, (binding, item, processor) =>
        {
            List<InputProcessor> processors = [.. binding.Processors.Take(7)];
            item %= processors.Count + 1;
            processors.Insert(item, processor);
            string found = Enum.IsDefined(processor.Kind) && processor.Kind != ProcessorKind.None
                ? Text($"{processor.Kind} arguments {processor.X} and {processor.Y}")
                : Text($"processor of kind {processor.Kind}");
            return new Corruption(binding with { Processors = processors }, $" processor {item}: {found}, expected {expected}");
        });

    // A processor with a bad value as one argument and 0, which every kind takes for one of them, as the other.
    private static Gen<InputProcessor> Bad(ProcessorKind kind, params float[] values) =>
        Gen.Select(Pick(values), Gen.Bool, (value, first) => Forged.Processor(kind, first ? value : 0f, first ? 0f : value));

    private static ActionKind KindFor(InputBinding binding) =>
        binding.Composite is CompositeKind.None or CompositeKind.Axis1D ? ActionKind.Axis1D : ActionKind.Axis2D;

    private static Gen<InputActionDefinition> Action(ActionKind kind)
    {
        Gen<InputBinding> binding = kind switch
        {
            ActionKind.Button => Finish(_buttonLike.Select(Simple)),
            ActionKind.Axis1D => Gen.OneOf(_simple, _axisComposite.Where(b => b.Composite == CompositeKind.Axis1D)),
            _ => Gen.OneOf(_vector2, _axisComposite.Where(b => b.Composite == CompositeKind.Axis2D)),
        };
        return Gen.Select(binding.Array[0, 4], _processor.Array[0, 8], Gen.Int[1, 100], Gen.Bool, Gen.Bool,
            (bindings, processors, threshold, passThrough, keyRepeat) => new InputActionDefinition
            {
                Name = "broken",
                Kind = kind,
                Bindings = bindings,
                Processors = processors,
                PassThrough = passThrough,
                PressThreshold = threshold / 100f,
                KeyRepeat = keyRepeat && kind == ActionKind.Button,
            });
    }

    // A composite with the given parts in any order.
    private static Gen<InputBinding> Composite(CompositeKind kind, Gen<InputControl> control, params CompositePart[] parts) =>
        Finish(Gen.Select(Gen.Shuffle(parts), control.Array[parts.Length], (order, controls) => new InputBinding
        {
            Composite = kind,
            Parts = [.. order.Zip(controls, (part, c) => new CompositeControl(part, c))],
        }));

    private static InputBinding Simple(InputControl control) => new() { Control = control };

    // Adds the modifiers and processors.
    private static Gen<InputBinding> Finish(Gen<InputBinding> binding) =>
        Gen.Select(binding, _buttonLike.Array[0, 4], _processor.Array[0, 8], (b, modifiers, processors) =>
            b with { Modifiers = modifiers, Processors = processors });

    private static Gen<T> Pick<T>(params T[] values) => Gen.Int[0, values.Length - 1].Select(i => values[i]);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private readonly record struct Corruption(InputBinding Binding, FormattableString Error);
}
