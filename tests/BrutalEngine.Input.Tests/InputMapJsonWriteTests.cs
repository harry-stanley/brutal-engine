using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

// InputMap.ToJson and InputMap.ContentHash: the canonical form of docs/design/input.md, section 9. The fixture,
// Fixtures/input-map.json, and every expected text here are written by hand from its rules.
public sealed class InputMapJsonWriteTests
{
    // sha256sum tests/BrutalEngine.Input.Tests/Fixtures/input-map.json
    private const string FixtureSha256 = "8c0ffee65dba0dd68648c461e7c53f180ed2fdfbee95abdc7afb829dc468ad3b";

    private static readonly InputControl _wheel = InputControl.ForMouseWheel(AxisComponent.Y);

    // Each property with a default, as the kind of object it is in and its name.
    private static readonly (string Level, string Property)[] _defaults =
    [
        ("context", "actions"),
        ("context", "textEntry"),
        ("context", "blocksLowerContexts"),
        ("action", "bindings"),
        ("action", "processors"),
        ("action", "passThrough"),
        ("action", "pressThreshold"),
        ("action", "keyRepeat"),
        ("binding", "modifiers"),
        ("binding", "processors"),
    ];

    public static TheoryData<string, string> Defaults => new(_defaults);

    [Fact]
    public void Fixture_ByteForByte()
    {
        byte[] fixture = Fixture();

        byte[] written = Create(FixtureDefinition()).ToJson();

        // As text first, for a readable difference.
        Assert.Equal(Encoding.UTF8.GetString(fixture), Encoding.UTF8.GetString(written));
        Assert.Equal(fixture, written);
        Assert.Equal((byte)'}', written[^1]);
        Assert.DoesNotContain((byte)'\r', written);
        Assert.Equal(fixture, Read(fixture).ToJson());
    }

    [Theory]
    [MemberData(nameof(Defaults))]
    public void Defaults_Omitted(string level, string property)
    {
        string[] written = [.. First(AllSet(), level).EnumerateObject().Select(p => p.Name)];

        IEnumerable<string> withDefault = First(AllSet(level, property), level).EnumerateObject().Select(p => p.Name);

        Assert.Contains(property, written);
        Assert.Equal(written.Where(name => name != property), withDefault);
    }

    [Theory]
    [InlineData(0.25f, "0.25")]
    [InlineData(1f, "1")]
    // The floats on either side of the default.
    [InlineData(0.49999997f, "0.49999997")]
    [InlineData(0.50000006f, "0.50000006")]
    public void PressThreshold_Written(float threshold, string expected)
    {
        foreach (ActionKind kind in Enum.GetValues<ActionKind>())
        {
            InputMap map = WithAction(new() { Name = "a", Kind = kind, PressThreshold = threshold });

            Assert.Equal(expected, First(map, "action").GetProperty("pressThreshold").GetRawText());
        }
    }

    [Fact]
    public void Parts_InEnumOrder()
    {
        AssertParts(
            ActionKind.Axis1D,
            CompositeKind.Axis1D,
            [Part(CompositePart.Positive, Scancode.E), Part(CompositePart.Negative, Scancode.Q)],
            """composite="axis1d" negative="key:Q" positive="key:E" """);
        AssertParts(
            ActionKind.Axis2D,
            CompositeKind.Axis2D,
            [
                Part(CompositePart.Left, Scancode.A),
                Part(CompositePart.Up, Scancode.W),
                Part(CompositePart.Right, Scancode.D),
                Part(CompositePart.Down, Scancode.S),
            ],
            """composite="axis2d" up="key:W" down="key:S" left="key:A" right="key:D" """);
        AssertParts(
            ActionKind.Axis2D,
            CompositeKind.Vector2,
            [
                new(CompositePart.Y, InputControl.ForMouseDelta(AxisComponent.Y)),
                new(CompositePart.X, InputControl.ForMouseDelta(AxisComponent.X)),
            ],
            """composite="vector2" x="mouse-delta:X" y="mouse-delta:Y" """);

        static void AssertParts(ActionKind action, CompositeKind composite, CompositeControl[] parts, string expected)
        {
            InputMap map = WithBinding(action, new() { Composite = composite, Parts = parts });

            Assert.Equal(expected.TrimEnd(), Text(First(map, "binding")));
            Assert.Equal(parts, map.Definition.Contexts[0].Actions[0].Bindings[0].Parts);
        }
    }

    [Fact]
    public void Modifiers_InDefinitionOrder()
    {
        InputMap map = WithBinding(ActionKind.Button, new()
        {
            Control = InputControl.ForKey(Scancode.Space),
            Modifiers = [InputControl.ForMouseButton(MouseButton.X1), InputControl.ForKey(Scancode.Lctrl)],
        });

        IEnumerable<string?> written = First(map, "binding").GetProperty("modifiers").EnumerateArray().Select(text => text.GetString());

        Assert.Equal(["mouse:X1", "key:Lctrl"], written);
    }

    [Theory]
    [InlineData(ProcessorKind.Deadzone, 0f, 1f, """kind="deadzone" lower=0 upper=1""")]
    [InlineData(ProcessorKind.Scale, 0f, 0f, """kind="scale" x=0 y=0""")]
    [InlineData(ProcessorKind.Invert, 0f, 0f, """kind="invert" x=false y=false""")]
    // -0, which equals 0 and which InputMap.Create accepts: every argument that can be, on its own.
    [InlineData(ProcessorKind.Deadzone, -0f, 0.5f, """kind="deadzone" lower=0 upper=0.5""")]
    [InlineData(ProcessorKind.Scale, -0f, 2f, """kind="scale" x=0 y=2""")]
    [InlineData(ProcessorKind.Scale, 2f, -0f, """kind="scale" x=2 y=0""")]
    [InlineData(ProcessorKind.Invert, -0f, 1f, """kind="invert" x=false y=true""")]
    [InlineData(ProcessorKind.Invert, 1f, -0f, """kind="invert" x=true y=false""")]
    [InlineData(ProcessorKind.Normalize, -0f, -0f, """kind="normalize" """)]
    public void Processors_WrittenInFull_NegativeZeroAsZero(ProcessorKind kind, float x, float y, string expected)
    {
        InputMap map = WithBinding(ActionKind.Axis1D, new() { Control = _wheel, Processors = [Forged.Processor(kind, x, y)] });

        Assert.Equal(expected.TrimEnd(), Text(First(map, "binding").GetProperty("processors")[0]));
    }

    [Theory]
    [InlineData(0.1f, "0.1")]
    [InlineData(-300f, "-300")]
    [InlineData(1f / 3f, "0.33333334")]
    [InlineData(16777216f, "16777216")]
    [InlineData(1e10f, "1E+10")]
    [InlineData(-0.00001f, "-1E-05")]
    [InlineData(float.MaxValue, "3.4028235E+38")]
    [InlineData(float.Epsilon, "1E-45")]
    public void Numbers_ShortestRoundTrip_InAnyCulture(float value, string expected)
    {
        InputMap map = WithBinding(ActionKind.Axis1D, new() { Control = _wheel, Processors = [InputProcessor.Scale(value, 1f)] });
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Assert.Equal(expected, First(map, "binding").GetProperty("processors")[0].GetProperty("x").GetRawText());
            Assert.Equal(value, Read(map.ToJson()).Definition.Contexts[0].Actions[0].Bindings[0].Processors[0].X);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData("mouse-wheel:X+", """mouse-wheel:X\u002B""")]
    [InlineData("keycode:'", """keycode:\u0027""")]
    [InlineData("keycode:\"", """keycode:\u0022""")]
    [InlineData("keycode:&", """keycode:\u0026""")]
    [InlineData("keycode:<", """keycode:\u003C""")]
    [InlineData("keycode:>", """keycode:\u003E""")]
    [InlineData("keycode:`", """keycode:\u0060""")]
    [InlineData("keycode:\\", """keycode:\\""")]
    [InlineData("keycode:é", """keycode:\u00E9""")]
    [InlineData("keycode:\U0001F600", """keycode:\uD83D\uDE00""")]
    public void ControlText_EscapedToAscii(string text, string expected)
    {
        Assert.True(InputControl.TryParse(text, out InputControl control));
        InputMap map = WithBinding(ActionKind.Button, new() { Control = control, Modifiers = [control] });

        JsonElement binding = First(map, "binding");

        Assert.Equal($"\"{expected}\"", binding.GetProperty("control").GetRawText());
        Assert.Equal($"\"{expected}\"", binding.GetProperty("modifiers")[0].GetRawText());
        Assert.Equal(control, Read(map.ToJson()).Definition.Contexts[0].Actions[0].Bindings[0].Control);
    }

    [Fact]
    public void ToJson_NewArrayEachCall()
    {
        InputMap map = Create(FixtureDefinition());

        byte[] first = map.ToJson();
        Array.Clear(first);

        Assert.Equal(Fixture(), map.ToJson());
    }

    [Fact]
    public void ToJson_OverTheReadLimit_WrittenButNotReadBack()
    {
        // About 18 KB for each action.
        InputBinding binding = new() { Control = _wheel, Processors = [.. Enumerable.Repeat(InputProcessor.Deadzone(0f, 1f), 8)] };
        InputActionDefinition[] actions =
        [
            .. Enumerable.Range(0, 64).Select(i => new InputActionDefinition
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"a{i}"),
                Kind = ActionKind.Axis1D,
                Bindings = [.. Enumerable.Repeat(binding, 16)],
            }),
        ];

        byte[] json = Create(new() { Name = "player", Contexts = [new() { Name = "c", Actions = actions }] }).ToJson();

        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"input map JSON: {json.Length} bytes, expected at most 1048576"),
            InputMap.FromJson(json).Error.Message);
    }

    [Fact]
    public void ContentHash_MatchesLiteral()
    {
        Assert.Equal(FixtureSha256, Hash(Create(FixtureDefinition())));
        Assert.Equal(FixtureSha256, Hash(Read(Fixture())));
    }

    [Fact]
    public void ContentHash_ChangesWithContent()
    {
        // One map with everything set, the same with one property at its default each time, and another name.
        InputMap all = AllSet();
        InputMap[] maps =
        [
            all,
            .. _defaults.Select(property => AllSet(property.Level, property.Property)),
            Create(all.Definition with { Name = "player2" }),
        ];

        Assert.Equal(maps.Length, maps.Select(Hash).Distinct().Count());
    }

    [Fact]
    public void ContentHash_EqualContent_Same()
    {
        InputMap map = Axis(InputProcessor.Scale(0f, 1f), Part(CompositePart.Negative, Scancode.Q), Part(CompositePart.Positive, Scancode.E));
        InputMap other = Axis(InputProcessor.Scale(-0f, 1f), Part(CompositePart.Positive, Scancode.E), Part(CompositePart.Negative, Scancode.Q));

        Assert.Equal(Hash(map), Hash(other));

        static InputMap Axis(InputProcessor processor, params CompositeControl[] parts) =>
            WithBinding(ActionKind.Axis1D, new() { Composite = CompositeKind.Axis1D, Parts = parts, Processors = [processor] });
    }

    [Fact]
    public void ContentHash_OtherLayout_Same()
    {
        // The fixture on one line: no string in it has white space.
        string minified = string.Concat(Encoding.UTF8.GetString(Fixture()).Where(c => !char.IsWhiteSpace(c)));

        InputMap read = Read(Encoding.UTF8.GetBytes(minified));

        Assert.Equal(Fixture(), read.ToJson());
        Assert.Equal(FixtureSha256, Hash(read));
    }

    [Fact]
    public void RandomMaps_RoundTripCanonical() =>
        InputMapPropertyTests.ValidMap.Sample(
            definition =>
            {
                InputMap map = Create(definition);
                byte[] json = map.ToJson();

                InputMap read = Read(json);

                InputMapJsonReadTests.AssertSame(PartsInOrder(definition), read.Definition);
                Assert.Equal(json, read.ToJson());
                Assert.Equal(Hash(map), Hash(read));
            },
            iter: 1000);

    // The map of the fixture. Of the two flags of a context, and of an action, one object sets each on its own and one
    // sets both, so swapping them and writing them in the other order both show.
    private static InputMapDefinition FixtureDefinition() => new()
    {
        Name = "player",
        Contexts =
        [
            new()
            {
                Name = "gameplay",
                Actions =
                [
                    new()
                    {
                        Name = "jump",
                        Kind = ActionKind.Button,
                        PassThrough = true,
                        Bindings =
                        [
                            new() { Control = InputControl.ForKey(Scancode.Space) },
                            new()
                            {
                                Control = InputControl.ForKeycode(new Keycode('j')),
                                Modifiers = [InputControl.ForKeycode(new Keycode(0x4000003A)), InputControl.ForMouseButton(MouseButton.X1)],
                            },
                            new() { Control = InputControl.ForMouseWheelStep(AxisComponent.Y, negative: false) },
                        ],
                    },
                    new()
                    {
                        Name = "zoom",
                        Kind = ActionKind.Axis1D,
                        PressThreshold = 0.25f,
                        Processors = [InputProcessor.Invert(true, false), InputProcessor.Scale(-2.5f, 3f)],
                        Bindings =
                        [
                            new()
                            {
                                Composite = CompositeKind.Axis1D,
                                Parts = [Part(CompositePart.Negative, Scancode.Q), Part(CompositePart.Positive, Scancode.E)],
                            },
                            new()
                            {
                                Control = _wheel,
                                Modifiers = [InputControl.ForMouseWheelStep(AxisComponent.X, negative: true)],
                                Processors = [InputProcessor.Deadzone(0.1f, 0.75f), InputProcessor.Invert(false, true)],
                            },
                        ],
                    },
                    new()
                    {
                        Name = "move",
                        Kind = ActionKind.Axis2D,
                        Bindings =
                        [
                            new()
                            {
                                Composite = CompositeKind.Axis2D,
                                Parts =
                                [
                                    Part(CompositePart.Up, Scancode.W),
                                    Part(CompositePart.Down, Scancode.S),
                                    Part(CompositePart.Left, Scancode.A),
                                    Part(CompositePart.Right, Scancode.D),
                                ],
                                Modifiers = [InputControl.ForKey(Scancode.Lshift)],
                                Processors = [InputProcessor.Normalize()],
                            },
                            Vector2(InputControl.ForMouseDelta),
                            Vector2(InputControl.ForMousePosition),
                        ],
                    },
                ],
            },
            new()
            {
                Name = "chat",
                TextEntry = true,
                Actions =
                [
                    new() { Name = "send", Kind = ActionKind.Button, PassThrough = true, PressThreshold = 1f, KeyRepeat = true },
                    new() { Name = "erase", Kind = ActionKind.Button, KeyRepeat = true },
                ],
            },
            new() { Name = "pause", BlocksLowerContexts = true },
            new() { Name = "console", TextEntry = true, BlocksLowerContexts = true },
        ],
    };

    // A map with every property set to something other than its default, but for the one given.
    private static InputMap AllSet(string level = "", string property = "")
    {
        InputBinding binding = new()
        {
            Control = InputControl.ForKey(Scancode.A),
            Modifiers = AtDefault("binding", "modifiers") ? [] : [InputControl.ForKey(Scancode.Lctrl)],
            Processors = AtDefault("binding", "processors") ? [] : [InputProcessor.Normalize()],
        };
        InputActionDefinition action = new()
        {
            Name = "a",
            Kind = ActionKind.Button,
            Bindings = AtDefault("action", "bindings") ? [] : [binding],
            Processors = AtDefault("action", "processors") ? [] : [InputProcessor.Normalize()],
            PassThrough = !AtDefault("action", "passThrough"),
            PressThreshold = AtDefault("action", "pressThreshold") ? 0.5f : 0.25f,
            KeyRepeat = !AtDefault("action", "keyRepeat"),
        };
        InputContextDefinition context = new()
        {
            Name = "c",
            Actions = AtDefault("context", "actions") ? [] : [action],
            TextEntry = !AtDefault("context", "textEntry"),
            BlocksLowerContexts = !AtDefault("context", "blocksLowerContexts"),
        };
        return Create(new() { Name = "player", Contexts = [context] });

        bool AtDefault(string l, string p) => l == level && p == property;
    }

    private static InputMap WithAction(InputActionDefinition action) =>
        Create(new() { Name = "player", Contexts = [new() { Name = "c", Actions = [action] }] });

    private static InputMap WithBinding(ActionKind kind, InputBinding binding) =>
        WithAction(new() { Name = "a", Kind = kind, Bindings = [binding] });

    private static CompositeControl Part(CompositePart part, Scancode key) => new(part, InputControl.ForKey(key));

    private static InputBinding Vector2(Func<AxisComponent, InputControl> control) => new()
    {
        Composite = CompositeKind.Vector2,
        Parts = [new(CompositePart.X, control(AxisComponent.X)), new(CompositePart.Y, control(AxisComponent.Y))],
    };

    // The definition as a map read from its canonical form has it.
    private static InputMapDefinition PartsInOrder(InputMapDefinition map) => map with
    {
        Contexts = [.. map.Contexts.Select(context => context with
        {
            Actions = [.. context.Actions.Select(action => action with
            {
                Bindings = [.. action.Bindings.Select(binding => binding with { Parts = [.. binding.Parts.OrderBy(part => part.Part)] })],
            })],
        })],
    };

    private static InputMap Create(InputMapDefinition definition) => Success(InputMap.Create(definition));

    private static InputMap Read(byte[] json) => Success(InputMap.FromJson(json));

    private static InputMap Success(Result<InputMap> result)
    {
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static byte[] Fixture()
    {
        using Stream stream = typeof(InputMapJsonWriteTests).Assembly.GetManifestResourceStream("Fixtures/input-map.json")!;
        using MemoryStream bytes = new();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    private static string Hash(InputMap map) => Convert.ToHexStringLower(map.ContentHash);

    // The first context, action or binding of the map's JSON.
    private static JsonElement First(InputMap map, string level)
    {
        JsonElement context = JsonElement.Parse(map.ToJson()).GetProperty("contexts")[0];
        return level switch
        {
            "context" => context,
            "action" => context.GetProperty("actions")[0],
            _ => context.GetProperty("actions")[0].GetProperty("bindings")[0],
        };
    }

    // An object's properties in order, each value as the JSON has it: name=value name=value.
    private static string Text(JsonElement json) =>
        string.Join(' ', json.EnumerateObject().Select(property => $"{property.Name}={property.Value.GetRawText()}"));
}
