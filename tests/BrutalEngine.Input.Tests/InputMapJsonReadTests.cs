using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;

namespace BrutalEngine.Input.Tests;

// InputMap.FromJson: the format of docs/design/input.md, section 9. Expected messages, lines and columns are written by
// hand from its documentation. Columns count bytes from 1.
public sealed class InputMapJsonReadTests
{
    private const int MaxBytes = 1024 * 1024;

    private const string Malformed = "malformed JSON, or nested deeper than 32 levels";

    private const string Shape = "an unknown or repeated property, or a value of the wrong type";

    // Where InBinding, InProcessor and InAction put what they are given.
    private const string ActionPath = "contexts[0].actions[1]";
    private const string BindingPath = ActionPath + ".bindings[0]";
    private const string ProcessorPath = BindingPath + ".processors[0]";

    private const string ControlRule = "expected a control such as key:Space";

    // Every property of the format, each part and argument with a value of its own, and nothing in declaration order.
    private const string EveryKind = """
        {
          "contexts": [
            {
              "actions": [
                {
                  "name": "jump", "kind": "button", "passThrough": true, "pressThreshold": 0.25,
                  "bindings": [ { "control": "key:Space" }, { "modifiers": [ "key:Lctrl", "mouse:X1" ], "control": "keycode:j" } ]
                },
                {
                  "processors": [ { "kind": "invert", "x": true, "y": false }, { "y": 3, "kind": "scale", "x": -2.5 } ],
                  "bindings": [
                    { "positive": "key:E", "composite": "axis1d", "negative": "key:Q" },
                    {
                      "control": "mouse-wheel:Y",
                      "processors": [ { "kind": "deadzone", "upper": 0.75, "lower": 0.1 }, { "kind": "invert", "x": false, "y": true } ]
                    }
                  ],
                  "kind": "axis1d", "name": "zoom"
                },
                {
                  "name": "move", "kind": "axis2d", "processors": [ { "kind": "normalize" } ],
                  "bindings": [
                    { "composite": "axis2d", "right": "key:D", "left": "key:A", "down": "key:S", "up": "key:W" },
                    { "composite": "vector2", "y": "mouse-delta:Y", "x": "mouse-delta:X", "modifiers": [ "mouse:Right" ] }
                  ]
                }
              ],
              "name": "gameplay"
            },
            { "name": "chat", "textEntry": true, "actions": [ { "name": "send", "kind": "button", "keyRepeat": true } ] },
            { "name": "pause", "blocksLowerContexts": true }
          ],
          "name": "player",
          "version": 1
        }
        """;

    private static readonly string[] _parts = ["negative", "positive", "up", "down", "left", "right", "x", "y"];

    [Fact]
    public void EveryKind_ReadsToDefinition()
    {
        // No object sets two flags, so a reader that swaps them fails.
        InputMapDefinition expected = new()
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
                            PressThreshold = 0.25f,
                            Bindings =
                            [
                                new() { Control = InputControl.ForKey(Scancode.Space) },
                                new()
                                {
                                    Control = InputControl.ForKeycode(new Keycode('j')),
                                    Modifiers = [InputControl.ForKey(Scancode.Lctrl), InputControl.ForMouseButton(MouseButton.X1)],
                                },
                            ],
                        },
                        new()
                        {
                            Name = "zoom",
                            Kind = ActionKind.Axis1D,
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
                                    Control = InputControl.ForMouseWheel(AxisComponent.Y),
                                    Processors = [InputProcessor.Deadzone(0.1f, 0.75f), InputProcessor.Invert(false, true)],
                                },
                            ],
                        },
                        new()
                        {
                            Name = "move",
                            Kind = ActionKind.Axis2D,
                            Processors = [InputProcessor.Normalize()],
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
                                },
                                new()
                                {
                                    Composite = CompositeKind.Vector2,
                                    Parts =
                                    [
                                        new(CompositePart.X, InputControl.ForMouseDelta(AxisComponent.X)),
                                        new(CompositePart.Y, InputControl.ForMouseDelta(AxisComponent.Y)),
                                    ],
                                    Modifiers = [InputControl.ForMouseButton(MouseButton.Right)],
                                },
                            ],
                        },
                    ],
                },
                new()
                {
                    Name = "chat",
                    TextEntry = true,
                    Actions = [new() { Name = "send", Kind = ActionKind.Button, KeyRepeat = true }],
                },
                new() { Name = "pause", BlocksLowerContexts = true },
            ],
        };

        InputMap map = AssertRead(EveryKind);

        AssertSame(expected, map.Definition);
        Assert.Equal(4, map.ActionCount);
    }

    [Theory]
    [InlineData("contexts")]
    [InlineData("actions")]
    [InlineData("action processors")]
    [InlineData("bindings")]
    [InlineData("parts")]
    [InlineData("modifiers")]
    [InlineData("binding processors")]
    public void Lists_AreReadOnly(string list)
    {
        InputMapDefinition map = AssertRead(EveryKind).Definition;
        IReadOnlyList<InputActionDefinition> actions = map.Contexts[0].Actions;

        switch (list)
        {
            case "contexts":
                AssertReadOnly(map.Contexts);
                break;
            case "actions":
                AssertReadOnly(actions);
                break;
            case "action processors":
                AssertReadOnly(actions[1].Processors);
                break;
            case "bindings":
                AssertReadOnly(actions[1].Bindings);
                break;
            case "parts":
                AssertReadOnly(actions[1].Bindings[0].Parts);
                break;
            case "modifiers":
                AssertReadOnly(actions[0].Bindings[1].Modifiers);
                break;
            default:
                AssertReadOnly(actions[1].Bindings[1].Processors);
                break;
        }
    }

    [Theory]
    [InlineData("1", null)]
    [InlineData("2", "version 2 is newer than 1, the newest this engine reads")]
    [InlineData("2147483647", "version 2147483647 is newer than 1, the newest this engine reads")]
    [InlineData("0", "version: expected 1")]
    [InlineData("-1", "version: expected 1")]
    [InlineData("1.5", "version: expected 1")]
    [InlineData("1.0", "version: expected 1")]
    [InlineData("1e0", "version: expected 1")]
    [InlineData("2147483648", "version: expected 1")]
    [InlineData("\"1\"", "version: expected 1")]
    [InlineData("\"\\ud800\"", "version: expected 1")]
    [InlineData("true", "version: expected 1")]
    [InlineData("null", "version: expected 1")]
    [InlineData("{}", "version: expected 1")]
    [InlineData("missing", "version: missing, expected 1")]
    public void Version_Rules(string version, string? error)
    {
        // Every version but 1 comes with a property this version doesn't know and one of a wrong type, which aren't reached.
        string others = error is null ? "" : """, "layers": [], "contexts": 5""";
        string json = version == "missing"
            ? $$"""{"name": "player"{{others}}}"""
            : $$"""{"name": "player", "contexts": [{"name": "empty"}]{{others.Replace("contexts", "devices")}}, "version": {{version}}}""";

        if (error is null)
        {
            Assert.Equal("player", AssertRead(json).Name);
        }
        else
        {
            AssertRefused(json, error, error.StartsWith("version ", StringComparison.Ordinal) ? ErrorKind.Unsupported : ErrorKind.InvalidData);
        }
    }

    [Fact]
    public void Size_Limit()
    {
        AssertRead(EveryKind + new string(' ', MaxBytes - EveryKind.Length));

        // Not JSON at all past the limit, so this message says that nothing was parsed.
        AssertRefused(new string('x', MaxBytes), $"{Malformed} (line 1, column 1)");
        AssertRefused(new string('x', MaxBytes + 1), "1048577 bytes, expected at most 1048576");
    }

    // The JSON, the last text of it that is read (an unknown name with its colon, or the value of a repeated one) and the
    // path. Each object has a valid neighbour before it.
    [Theory]
    [InlineData("""{"version": 1, "name": "player", "colour": 1}""", "\"colour\":", "colour")]
    [InlineData("""{"version": 1, "Name": "player"}""", "\"Name\":", "Name")]
    [InlineData("""{"version": 1, "contexts": [{"name": "a"}, {"modal": true}]}""", "\"modal\":", "contexts[1].modal")]
    [InlineData("""{"version": 1, "contexts": [{"actions": [{}, {"hold": 1}]}]}""", "\"hold\":", "contexts[0].actions[1].hold")]
    [InlineData(
        """{"version": 1, "contexts": [{"actions": [{"bindings": [{}, {"upp": "key:W"}]}]}]}""",
        "\"upp\":",
        "contexts[0].actions[0].bindings[1].upp")]
    [InlineData(
        """{"version": 1, "contexts": [{"actions": [{"bindings": [{"processors": [{}, {"z": 1}]}]}]}]}""",
        "\"z\":",
        "contexts[0].actions[0].bindings[0].processors[1].z")]
    [InlineData(
        """{"version": 1, "contexts": [{"actions": [{"processors": [{"kind": "scale", "factor": 1}]}]}]}""",
        "\"factor\":",
        "contexts[0].actions[0].processors[0].factor")]
    // A repeated property, the first of them written with an escape the second time.
    [InlineData("""{"version": 1, "contexts": [{"name": "a", "n\u0061me": "b"}]}""", "\"b\"", "contexts[0].name")]
    [InlineData("""{"version": 1, "contexts": [{"actions": [{"keyRepeat": true, "keyRepeat": false}]}]}""", "false", "contexts[0].actions[0].keyRepeat")]
    // Names a message doesn't quote as they are.
    [InlineData("""{"version": 1, "a\nb": 1}""", "\"a\\nb\":", "['a\\u000Ab']")]
    [InlineData("""{"version": 1, "$type": 1}""", "\"$type\":", "['$type']")]
    [InlineData("""{"version": 1, "": 1}""", "\"\":", "")]
    public void UnknownProperty_EachLevel(string json, string last, string path)
    {
        int column = json.LastIndexOf(last, StringComparison.Ordinal) + last.Length + 1;

        AssertRefused(json, $"{(path.Length == 0 ? "" : path + ": ")}{Shape} (line 1, column {column})");
    }

    [Fact]
    public void UnknownProperty_LongName_IsCut()
    {
        string name = new('a', 255);

        AssertRefused(
            $$"""{"version": 1, "{{name}}bc": 1}""", $"{name}b...: {Shape} (line 1, column 276)");

        // The cut falls inside a surrogate pair, 4 bytes in UTF-8.
        AssertRefused(
            $$"""{"version": 1, "{{name}}{{"\U0001F600"}}": 1}""", $"{name}\\uD83D...: {Shape} (line 1, column 278)");
    }

    [Theory]
    [InlineData("[]", "")]
    [InlineData("5", "")]
    [InlineData("\"map\"", "")]
    [InlineData("""{"version": 1, "version": 1}""", "version")]
    [InlineData("""{"version": 1, "\ud800": 1}""", "")]
    [InlineData("""{"version": 1, "name": 5}""", "name")]
    [InlineData("""{"version": 1, "name": null}""", "name")]
    [InlineData("""{"version": 1, "name": "\ud800"}""", "name")]
    [InlineData("""{"version": 1, "contexts": {}}""", "contexts")]
    [InlineData("""{"version": 1, "contexts": null}""", "contexts")]
    [InlineData("""{"version": 1, "contexts": [{"name": null}]}""", "contexts[0].name")]
    [InlineData("""{"version": 1, "contexts": [{"actions": null}]}""", "contexts[0].actions")]
    [InlineData("""{"version": 1, "contexts": [{"textEntry": null}]}""", "contexts[0].textEntry")]
    [InlineData("""{"version": 1, "contexts": [{"textEntry": 1}]}""", "contexts[0].textEntry")]
    [InlineData("""{"version": 1, "contexts": [{"blocksLowerContexts": "true"}]}""", "contexts[0].blocksLowerContexts")]
    [InlineData("""{"version": 1, "contexts": [{"actions": [{"pressThreshold": "0.5"}]}]}""", "contexts[0].actions[0].pressThreshold")]
    public void WrongType_Rejected(string json, string path) => AssertShapeRefused(json, path);

    [Theory]
    [InlineData("name")]
    [InlineData("kind")]
    [InlineData("bindings")]
    [InlineData("processors")]
    [InlineData("passThrough")]
    [InlineData("pressThreshold")]
    [InlineData("keyRepeat")]
    public void ActionProperty_NullOrWrongType_Rejected(string property)
    {
        AssertShapeRefused(InAction($$"""{"{{property}}": null}"""), $"{ActionPath}.{property}");
        AssertShapeRefused(InAction($$"""{"{{property}}": {} }"""), $"{ActionPath}.{property}");
    }

    [Fact]
    public void BindingProperty_NullOrWrongType_Rejected()
    {
        foreach (string property in (string[])["control", "composite", "modifiers", "processors", .. _parts])
        {
            AssertShapeRefused(InBinding($$"""{"{{property}}": null}"""), $"{BindingPath}.{property}");
            AssertShapeRefused(InBinding($$"""{"{{property}}": 1}"""), $"{BindingPath}.{property}");
        }

        AssertShapeRefused(InBinding("""{"modifiers": ["key:A", 1]}"""), BindingPath + ".modifiers[1]");
        AssertShapeRefused(InProcessor("""{"kind": null}"""), ProcessorPath + ".kind");
    }

    [Theory]
    [InlineData("""{"version": 1, "name": "player", "contexts": [{"name": "a"}, null]}""", "contexts[1]")]
    [InlineData("""{"version": 1, "name": "player", "contexts": [{"name": "a", "actions": [null]}]}""", "contexts[0].actions[0]")]
    [InlineData(
        """{"version": 1, "name": "player", "contexts": [{"name": "a", "actions": [{"name": "b", "kind": "button", "bindings": [null]}]}]}""",
        "contexts[0].actions[0].bindings[0]")]
    [InlineData(
        """{"version": 1, "name": "player", "contexts": [{"name": "a", "actions": [{"name": "b", "kind": "button", "processors": [null]}]}]}""",
        "contexts[0].actions[0].processors[0]")]
    public void NullItem_Rejected(string json, string path) => AssertRefused(json, path + ": unexpected null");

    [Theory]
    [InlineData("null", "null, expected an object")]
    [InlineData("""{"version": 1}""", "name: missing")]
    [InlineData("""{"version": 1, "name": "player", "contexts": [{}]}""", "contexts[0].name: missing")]
    public void Missing_Rejected(string json, string error) => AssertRefused(json, error);

    [Theory]
    [InlineData("""{"kind": "button"}""", ".name: missing")]
    [InlineData("""{"name": "a"}""", ".kind: missing, expected button, axis1d or axis2d")]
    [InlineData("""{"name": "a", "kind": "Button"}""", ".kind: 'Button', expected button, axis1d or axis2d")]
    [InlineData("""{"name": "a", "kind": ""}""", ".kind: '', expected button, axis1d or axis2d")]
    [InlineData("""{"name": "a", "kind": "axis3d\n"}""", ".kind: 'axis3d\\u000A', expected button, axis1d or axis2d")]
    public void UnknownNames_Rejected(string action, string error) => AssertRefused(InAction(action), ActionPath + error);

    [Theory]
    [InlineData("""{"composite": "Axis1D"}""", ".composite: 'Axis1D', expected axis1d, axis2d or vector2")]
    [InlineData("""{"composite": "none"}""", ".composite: 'none', expected axis1d, axis2d or vector2")]
    [InlineData("""{"composite": "a\tb"}""", ".composite: 'a\\u0009b', expected axis1d, axis2d or vector2")]
    [InlineData("""{"control": "key:Nope"}""", ".control: 'key:Nope', " + ControlRule)]
    [InlineData("""{"control": "none"}""", ".control: 'none', " + ControlRule)]
    [InlineData("""{"control": ""}""", ".control: '', " + ControlRule)]
    [InlineData("""{"control": "key:A\n"}""", ".control: 'key:A\\u000A', " + ControlRule)]
    [InlineData("""{"control": "key:A", "modifiers": ["key:B", "Lctrl"]}""", ".modifiers[1]: 'Lctrl', " + ControlRule)]
    [InlineData("""{"control": "key:A", "modifiers": [null]}""", ".modifiers[0]: unexpected null")]
    [InlineData("""{"control": "key:A", "processors": [{"kind": "normalize"}, null]}""", ".processors[1]: unexpected null")]
    // Neither, and a part without either, both, and an empty control is still one.
    [InlineData("{}", ": neither control nor composite, expected one of them")]
    [InlineData("""{"up": "key:W"}""", ": neither control nor composite, expected one of them")]
    [InlineData("""{"control": "key:A", "composite": "axis2d"}""", ": both control and composite, expected one of them")]
    [InlineData("""{"control": "", "composite": "axis2d"}""", ": both control and composite, expected one of them")]
    public void BindingShape_Rejected(string binding, string error) => AssertRefused(InBinding(binding), BindingPath + error);

    [Fact]
    public void Parts_EachNamedByItsPath()
    {
        foreach (string part in _parts)
        {
            AssertRefused(
                InBinding($$"""{"control": "key:A", "{{part}}": "key:B"}"""),
                $"{BindingPath}.{part}: a composite's part, expected none in a simple binding");
            AssertRefused(
                InBinding($$"""{"composite": "axis2d", "{{part}}": "key:"}"""), $"{BindingPath}.{part}: 'key:', {ControlRule}");
        }
    }

    [Theory]
    [InlineData("{}", ".kind: missing, expected deadzone, scale, invert or normalize")]
    [InlineData("""{"kind": "custom"}""", ".kind: 'custom', expected deadzone, scale, invert or normalize")]
    [InlineData("""{"kind": "Scale", "x": 1, "y": 1}""", ".kind: 'Scale', expected deadzone, scale, invert or normalize")]
    [InlineData("""{"kind": "a\tb"}""", ".kind: 'a\\u0009b', expected deadzone, scale, invert or normalize")]
    // An argument that is missing, or null.
    [InlineData("""{"kind": "deadzone", "upper": 1}""", ".lower: expected a number")]
    [InlineData("""{"kind": "deadzone", "lower": 0}""", ".upper: expected a number")]
    [InlineData("""{"kind": "scale", "y": 1}""", ".x: expected a number")]
    [InlineData("""{"kind": "scale", "x": 1, "y": null}""", ".y: expected a number")]
    [InlineData("""{"kind": "invert", "y": true}""", ".x: expected true or false")]
    [InlineData("""{"kind": "invert", "x": true, "y": null}""", ".y: expected true or false")]
    // One of another type.
    [InlineData("""{"kind": "deadzone", "lower": "0", "upper": 1}""", ".lower: expected a number")]
    [InlineData("""{"kind": "scale", "x": true, "y": 1}""", ".x: expected a number")]
    [InlineData("""{"kind": "scale", "x": 1, "y": "\ud800"}""", ".y: expected a number")]
    [InlineData("""{"kind": "invert", "x": 1, "y": false}""", ".x: expected true or false")]
    // One of another kind, null included.
    [InlineData("""{"kind": "deadzone", "lower": 0, "upper": 1, "x": 1}""", ".x: not an argument of this kind of processor")]
    [InlineData("""{"kind": "deadzone", "lower": 0, "upper": 1, "y": null}""", ".y: not an argument of this kind of processor")]
    [InlineData("""{"kind": "scale", "x": 1, "y": 1, "lower": 0}""", ".lower: not an argument of this kind of processor")]
    [InlineData("""{"kind": "invert", "x": true, "y": true, "upper": 1}""", ".upper: not an argument of this kind of processor")]
    [InlineData("""{"kind": "normalize", "x": 0}""", ".x: not an argument of this kind of processor")]
    [InlineData("""{"kind": "normalize", "lower": 0}""", ".lower: not an argument of this kind of processor")]
    public void ProcessorShape_Rejected(string processor, string error) =>
        AssertRefused(InProcessor(processor), ProcessorPath + error);

    [Theory]
    [InlineData("0.1", 0.1f)]
    [InlineData("-3e2", -300f)]
    [InlineData("16777217", 16777216f)] // halfway between two floats: the even one
    [InlineData("0.50000002980232238769531250000001", 0.50000006f)] // just past halfway: 0.5 when rounded to a double first
    [InlineData("3.4028235e38", float.MaxValue)]
    [InlineData("1e-60", 0f)]
    [InlineData("0e99999999999999999999", 0f)]
    [InlineData("3.5e38", float.PositiveInfinity)]
    [InlineData("1e400", float.PositiveInfinity)]
    [InlineData("-1e99999999999999999999", float.NegativeInfinity)]
    public void Numbers_NearestFloat_OutOfRangeRefusedByCreate(string number, float expected)
    {
        string scale = InProcessor($$"""{"kind": "scale", "x": {{number}}, "y": 1}""");
        string threshold = InAction($$"""{"name": "move", "kind": "button", "pressThreshold": {{number}}}""");
        string text = FormattableString.Invariant($"{expected}");

        if (float.IsFinite(expected))
        {
            Assert.Equal(expected, Assert.Single(AssertRead(scale).Definition.Contexts[0].Actions[1].Bindings[0].Processors).X);
        }
        else
        {
            AssertError(scale, $"input map 'player': context 'gameplay' action 1 binding 0 processor 0: Scale arguments {text} and 1, expected finite values");
        }

        if (expected is > 0f and <= 1f)
        {
            Assert.Equal(expected, AssertRead(threshold).Definition.Contexts[0].Actions[1].PressThreshold);
        }
        else
        {
            AssertError(threshold, $"input map 'player': context 'gameplay' action 1: PressThreshold {text}, expected above 0 and at most 1");
        }
    }

    [Fact]
    public void CreateFailure_Surfaces()
    {
        InputMapDefinition definition = new()
        {
            Name = "player",
            Contexts = [new() { Name = "gameplay", Actions = [new() { Name = "jump", Kind = ActionKind.Button }, new() { Name = "jump", Kind = ActionKind.Button }] }],
        };

        Result<InputMap> result = Read(InAction("""{"name": "jump", "kind": "button"}"""));

        Assert.True(result.IsFailure);
        Assert.Equal(InputMap.Create(definition).Error, result.Error);
        Assert.Equal(
            "input map 'player': context 'gameplay' action 1: name 'jump' is already used by context 'gameplay' action 0",
            result.Error.Message);
    }

    [Theory]
    [InlineData("""{"version": 1, "name": "player"}""", "input map 'player': 0 contexts, expected 1 to 64")]
    [InlineData("""{"version": 1, "name": "", "contexts": [{"name": "a"}]}""", "input map '': name '' doesn't match [a-z0-9][a-z0-9._-]{0,63}")]
    public void MapLeftToCreate_FailsWithItsRule(string json, string error) => AssertError(json, error);

    [Theory]
    [InlineData("""{"composite": "axis2d", "up": "key:W", "x": "key:A"}""", " part 1: X part, expected each of Up, Down, Left, Right once")]
    [InlineData("""{"composite": "vector2"}""", ": no X part, expected each of X, Y once")]
    [InlineData(
        """{"composite": "vector2", "x": "mouse-delta:X", "y": "mouse-delta:Y", "processors": [{"kind": "deadzone", "lower": 0.75, "upper": 0.5}]}""",
        " processor 0: Deadzone arguments 0.75 and 0.5, expected 0 <= lower < upper <= 1")]
    public void BindingLeftToCreate_FailsWithItsRule(string binding, string error) =>
        AssertError(
            InAction($$"""{"name": "move", "kind": "axis2d", "bindings": [{{binding}}]}"""),
            "input map 'player': context 'gameplay' action 1 binding 0" + error);

    [Theory]
    // The JSON of the whole map before its names and kinds, those before Create's rules, and each in document order.
    [InlineData("""{"name": "Bad", "kind": "bad"}, {"name": 5}""", "contexts[0].actions[2].name: " + Shape)]
    [InlineData("""{"name": "Bad", "kind": "button"}, {"name": "a", "kind": "bad"}""", "contexts[0].actions[2].kind: 'bad'")]
    [InlineData("""{"name": "a", "kind": "bad1"}, {"name": "b", "kind": "bad2"}""", "contexts[0].actions[1].kind: 'bad1'")]
    public void Failures_CheckedInOrder(string actions, string error)
    {
        string message = Read(InAction(actions)).Error.Message;

        Assert.StartsWith("input map JSON: " + error, message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "", 1, 1)]
    [InlineData("  \n ", "", 2, 2)]
    [InlineData("\uFEFF{}", "", 1, 1)]
    [InlineData("""{"version": 1,}""", "", 1, 15)]
    [InlineData("""{"version": 1} x""", "", 1, 16)]
    [InlineData("""{"version": 1 // one""", "", 1, 15)]
    // é is two bytes, so x is the 9th byte of its line and the 8th character.
    [InlineData("{\n  \"version\": 1,\n  \"é\": x\n}", "é: ", 3, 9)]
    // Before the version is judged: a newer map that isn't JSON further on.
    [InlineData("""{"version": 2, "contexts": [}""", "contexts: ", 1, 29)]
    public void Malformed_InvalidDataWithPosition(string json, string path, int line, int column) =>
        AssertRefused(json, $"{path}{Malformed} (line {line}, column {column})");

    [Fact]
    public void Nesting_Limit()
    {
        // The root object and 31 arrays, then one more. A newer map, so that the nesting itself isn't unknown.
        AssertRefused(
            $$"""{"version": 2, "a": {{new string('[', 31)}}{{new string(']', 31)}}}""",
            "version 2 is newer than 1, the newest this engine reads",
            ErrorKind.Unsupported);
        AssertRefused(
            $$"""{"version": 2, "a": {{new string('[', 32)}}{{new string(']', 32)}}}""", $"a: {Malformed} (line 1, column 52)");
    }

    [Fact]
    public void RandomMutations_NeverThrow()
    {
        const int Runs = 10_000;
        const ulong Seed = 751;
        byte[] valid = Encoding.UTF8.GetBytes(EveryKind);
        byte[][] inserts = [.. ((string[])
        [
            "\\ud800", "\\udc00", "\\u000a", "\"", "null", "{", "}", "[", "]", ",", ":", "\"kind\": ", "\"x\": 1, ", "e999", "-", "9", "true",
        ]).Select(Encoding.UTF8.GetBytes)];
        Gen<(int Edit, int At, int Length, byte Value)[]> edits =
            Gen.Select(Gen.Int[0, 2], Gen.Int[0, valid.Length - 1], Gen.Int[1, 12], Gen.Byte).Array[1, 3];
        Dictionary<string, int> outcomes = new() { ["read"] = 0, ["Malformed"] = 0, ["Shape"] = 0, ["mapping"] = 0, ["Create"] = 0 };

        // One PCG stream of a fixed seed for each run, so every run of the test sees the same inputs.
        for (uint stream = 0; stream < Runs; stream++)
        {
            List<byte> json = [.. valid];
            foreach ((int edit, int at, int length, byte value) in edits.Generate(new PCG(stream, Seed), null, out _))
            {
                int index = Math.Min(at, json.Count - 1);
                switch (edit)
                {
                    case 0:
                        json[index] = value;
                        break;
                    case 1:
                        json.InsertRange(index, inserts[value % inserts.Length]);
                        break;
                    default:
                        json.RemoveRange(index, Math.Min(length, json.Count - index));
                        break;
                }
            }

            Result<InputMap> result = InputMap.FromJson(json.ToArray());

            string message = result.IsSuccess ? "" : result.Error.Message;
            outcomes[result.IsSuccess ? "read"
                : message.Contains(Malformed, StringComparison.Ordinal) ? "Malformed"
                : message.Contains(Shape, StringComparison.Ordinal) ? "Shape"
                : message.StartsWith("input map JSON: ", StringComparison.Ordinal) ? "mapping" : "Create"]++;
            Assert.True(result.IsSuccess || result.Error.Kind is ErrorKind.InvalidData or ErrorKind.Unsupported, message);
            Assert.True(message.Length < 1000 && !message.Any(char.IsControl), message);
        }

        // Every stage was reached: Create, the rarest, by about 20 runs.
        Assert.All(outcomes, outcome => Assert.True(outcome.Value >= 10, $"{outcome.Key}: {outcome.Value} runs"));
    }

    [Fact]
    public void UsesSourceGeneratedContextOnly()
    {
        // Every JsonSerializer method the library calls takes source-generated metadata. The overloads that take only
        // JsonSerializerOptions find a type's metadata by reflection.
        Assembly library = typeof(InputMap).Assembly;
        using FileStream stream = File.OpenRead(library.Location);
        using PEReader file = new(stream);
        MetadataReader metadata = file.GetMetadataReader();
        MethodBase[] calls =
        [
            .. from handle in metadata.MemberReferences
               let parent = metadata.GetMemberReference(handle).Parent
               where parent.Kind == HandleKind.TypeReference
                   && metadata.GetString(metadata.GetTypeReference((TypeReferenceHandle)parent).Name) == nameof(JsonSerializer)
               select library.ManifestModule.ResolveMethod(MetadataTokens.GetToken(handle)),
        ];

        // Not empty, or the scan found nothing and proves nothing.
        Assert.NotEmpty(calls);
        Assert.All(calls, call => Assert.Contains(
            call.GetParameters(),
            parameter => parameter.ParameterType.IsAssignableTo(typeof(JsonTypeInfo))
                || parameter.ParameterType.IsAssignableTo(typeof(JsonSerializerContext))));
        Assert.DoesNotContain(
            metadata.TypeReferences,
            handle => metadata.GetString(metadata.GetTypeReference(handle).Name) == nameof(DefaultJsonTypeInfoResolver));
    }

    private static CompositeControl Part(CompositePart part, Scancode key) => new(part, InputControl.ForKey(key));

    // A valid map with the given action, or actions, after a first one.
    private static string InAction(string action) => $$"""
        {"version": 1, "name": "player", "contexts": [{"name": "gameplay", "actions": [{"name": "jump", "kind": "button"}, {{action}}]}]}
        """;

    private static string InBinding(string binding) =>
        InAction($$"""{"name": "move", "kind": "axis1d", "bindings": [{{binding}}]}""");

    private static string InProcessor(string processor) =>
        InBinding($$"""{"control": "mouse-delta:X", "processors": [{{processor}}]}""");

    private static Result<InputMap> Read(string json) => InputMap.FromJson(Encoding.UTF8.GetBytes(json));

    private static InputMap AssertRead(string json)
    {
        Result<InputMap> result = Read(json);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static void AssertRefused(string json, string error, ErrorKind kind = ErrorKind.InvalidData) =>
        AssertError(json, "input map JSON: " + error, kind);

    private static void AssertError(string json, string message, ErrorKind kind = ErrorKind.InvalidData)
    {
        Result<InputMap> result = Read(json);
        Assert.True(result.IsFailure, $"The map was read, expected: {message}");
        Assert.Equal(message, result.Error.Message);
        Assert.Equal(kind, result.Error.Kind);
    }

    // A shape error on the one line of the JSON, at any column: UnknownProperty_EachLevel has the exact ones.
    private static void AssertShapeRefused(string json, string path)
    {
        Result<InputMap> result = Read(json);
        Assert.True(result.IsFailure, $"The map was read, expected {Shape} at '{path}'.");
        Assert.StartsWith($"input map JSON: {(path.Length == 0 ? "" : path + ": ")}{Shape} (line 1, column ", result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
    }

    // Writes the second item over the first through IList<T>. An array would take it, though it reports that it's read-only.
    internal static void AssertReadOnly<T>(IReadOnlyList<T> list)
    {
        (T first, T second) = (list[0], list[1]);
        Assert.NotEqual(first, second);

        Assert.Throws<NotSupportedException>(() => ((IList<T>)list)[0] = second);

        Assert.Equal(first, list[0]);
    }

    // Record equality with the lists taken out, and then the lists item by item.
    internal static void AssertSame(InputMapDefinition expected, InputMapDefinition actual)
    {
        Assert.Equal(expected with { Contexts = [] }, actual with { Contexts = [] });
        AssertItems(expected.Contexts, actual.Contexts, (context, read) =>
        {
            Assert.Equal(context with { Actions = [] }, read with { Actions = [] });
            AssertItems(context.Actions, read.Actions, (action, readAction) =>
            {
                Assert.Equal(action with { Bindings = [], Processors = [] }, readAction with { Bindings = [], Processors = [] });
                Assert.Equal(action.Processors, readAction.Processors);
                AssertItems(action.Bindings, readAction.Bindings, (binding, readBinding) =>
                {
                    Assert.Equal(
                        binding with { Parts = [], Modifiers = [], Processors = [] },
                        readBinding with { Parts = [], Modifiers = [], Processors = [] });
                    Assert.Equal(binding.Parts, readBinding.Parts);
                    Assert.Equal(binding.Modifiers, readBinding.Modifiers);
                    Assert.Equal(binding.Processors, readBinding.Processors);
                });
            });
        });
    }

    private static void AssertItems<T>(IReadOnlyList<T> expected, IReadOnlyList<T> actual, Action<T, T> assert)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            assert(expected[i], actual[i]);
        }
    }
}
