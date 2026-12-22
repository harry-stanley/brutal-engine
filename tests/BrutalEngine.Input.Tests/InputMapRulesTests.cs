using System;
using System.Collections.Generic;
using System.Globalization;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

// The rules of InputMap.Create, one table per rule. Each fixture puts the name or action under test after a valid
// context and a valid action, so a check that stops after the first element fails.
public sealed class InputMapRulesTests
{
    private const string Grammar = "[a-z0-9][a-z0-9._-]{0,63}";

    // Where ActionFixture puts the action under test.
    private const string ActionPlace = "input map 'player': context 'gameplay' action 1";

    private static readonly InputControl _key = InputControl.ForKey(Scancode.Space);
    private static readonly InputControl _ctrl = InputControl.ForKey(Scancode.Lctrl);

    // Which action kinds take a simple binding, by its control's kind. A new ControlKind has no verdict until it gets a
    // row here, and SimpleBinding_ByActionKind fails for it. An unbound control (None) isn't button-like; an Axis1D
    // takes every simple binding, whatever its control.
    private static readonly Dictionary<ControlKind, Verdicts> _simpleVerdicts = new()
    {
        [ControlKind.None] = new(Button: false, Axis1D: true, Axis2D: false),
        [ControlKind.Key] = new(Button: true, Axis1D: true, Axis2D: false),
        [ControlKind.Keycode] = new(Button: true, Axis1D: true, Axis2D: false),
        [ControlKind.MouseButton] = new(Button: true, Axis1D: true, Axis2D: false),
        [ControlKind.MouseDelta] = new(Button: false, Axis1D: true, Axis2D: false),
        [ControlKind.MouseWheel] = new(Button: false, Axis1D: true, Axis2D: false),
        [ControlKind.MouseWheelStep] = new(Button: true, Axis1D: true, Axis2D: false),
        [ControlKind.MousePosition] = new(Button: false, Axis1D: true, Axis2D: false),
    };

    // The same for composites, by their kind; None is a simple binding of a key.
    private static readonly Dictionary<CompositeKind, Verdicts> _compositeVerdicts = new()
    {
        [CompositeKind.None] = new(Button: true, Axis1D: true, Axis2D: false),
        [CompositeKind.Axis1D] = new(Button: false, Axis1D: true, Axis2D: false),
        [CompositeKind.Axis2D] = new(Button: false, Axis1D: false, Axis2D: true),
        [CompositeKind.Vector2] = new(Button: false, Axis1D: false, Axis2D: true),
    };

    private static readonly string[] _targets = ["map", "context", "action"];

    private static readonly string[] _acceptedNames =
    [
        "a",
        "z",
        "0",
        "9",
        new string('a', 64),
        "a." + new string('b', 62),
        "a.b",
        "a_b",
        "a-b",
        "a.",
        "a_",
        "a-",
        "0jump",
        "jump2",
        "ui.menu_open-2",
    ];

    private static readonly string[] _rejectedNames =
    [
        "",
        new string('a', 65),
        "a" + new string('.', 64),
        "Jump",
        "jUmp",
        "juMP",
        ".a",
        "_a",
        "-a",
        "a b",
        " a",
        "a ",
        "é",
        "aé",
        "aı",
        "a/b",
        "/a",
        "a:b",
        "a`b",
        "a{b",
        "a@b",
        "a[b",
        "a+b",
        "a\tb",
        "a\0",
    ];

    public static TheoryData<string, string> Accepted => Cross(_acceptedNames);

    public static TheoryData<string, string> Rejected => Cross(_rejectedNames);

    public static TheoryData<ControlKind, ActionKind> ControlsByAction => ByAction<ControlKind>();

    public static TheoryData<CompositeKind, ActionKind> CompositesByAction => ByAction<CompositeKind>();

    // A fixture per row of a rule's message, built by Fixture. Later rules add their rows here.
    public static TheoryData<string, string> FailureMessages => new()
    {
        { "map name", $"input map 'Player': name 'Player' doesn't match {Grammar}" },
        { "context name", $"input map 'player': context 'Menu': name 'Menu' doesn't match {Grammar}" },
        { "action name", $"input map 'player': context 'gameplay' action 3: name 'Jump' doesn't match {Grammar}" },
        { "no contexts", "input map 'player': 0 contexts, expected 1 to 64" },
        { "65 contexts", "input map 'player': 65 contexts, expected 1 to 64" },
        { "4097 actions", "input map 'player': 4097 actions, expected at most 4096" },
        { "duplicate context", "input map 'player': context 3 'gameplay': name 'gameplay' is already used by context 1" },
        {
            "duplicate action across contexts",
            "input map 'player': context 'menu' action 0: name 'jump' is already used by context 'gameplay' action 1"
        },
        {
            "duplicate action in a context",
            "input map 'player': context 'gameplay' action 2: name 'jump' is already used by context 'gameplay' action 1"
        },
        { "17 bindings", $"{ActionPlace}: 17 bindings, expected at most 16" },
        { "5 modifiers", $"{ActionPlace} binding 2: 5 modifiers, expected at most 4" },
        { "9 action processors", $"{ActionPlace}: 9 processors, expected at most 8" },
        { "9 binding processors", $"{ActionPlace} binding 2: 9 processors, expected at most 8" },
        { "threshold 0", $"{ActionPlace}: PressThreshold 0, expected above 0 and at most 1" },
        { "KeyRepeat on Axis1D", $"{ActionPlace}: KeyRepeat set on kind Axis1D, expected only on Button" },
        {
            "MouseWheel on Button",
            $"{ActionPlace} binding 2: MouseWheel control, expected a button-like control for a Button action"
        },
        { "Vector2 on Button", $"{ActionPlace} binding 2: Vector2 composite, expected a simple binding for a Button action" },
        {
            "Vector2 on Axis1D",
            $"{ActionPlace} binding 2: Vector2 composite, expected a simple binding or an Axis1D composite for an Axis1D action"
        },
        {
            "Axis1D on Axis2D",
            $"{ActionPlace} binding 2: Axis1D composite, expected an Axis2D or Vector2 composite for an Axis2D action"
        },
        {
            "simple binding on Axis2D",
            $"{ActionPlace} binding 2: simple binding, expected an Axis2D or Vector2 composite for an Axis2D action"
        },
    };

    // Fixtures that break two rules: the one that runs first is reported.
    public static TheoryData<string, string> FirstFailures => new()
    {
        { "map name, 65 contexts", $"input map 'Player': name 'Player' doesn't match {Grammar}" },
        { "0 contexts, bad map name", $"input map '-player': name '-player' doesn't match {Grammar}" },
        { "65 contexts, 4097 actions", "input map 'player': 65 contexts, expected 1 to 64" },
        { "4097 actions, bad context name", "input map 'player': 4097 actions, expected at most 4096" },
        { "context 0 action, context 1 name", $"input map 'player': context 'gameplay' action 1: name 'Fire' doesn't match {Grammar}" },
        { "context name, its action", $"input map 'player': context 'Menu': name 'Menu' doesn't match {Grammar}" },
        { "action name, then its duplicate", $"input map 'player': context 'gameplay' action 1: name 'Jump' doesn't match {Grammar}" },
        { "duplicate context, its bad action", "input map 'player': context 1 'gameplay': name 'gameplay' is already used by context 0" },
        { "bad action name, 17 bindings", $"{ActionPlace}: name 'Jump' doesn't match {Grammar}" },
        { "duplicate action name, 17 bindings", $"{ActionPlace}: name 'fire' is already used by context 'gameplay' action 0" },
        { "17 bindings, 5 modifiers", $"{ActionPlace}: 17 bindings, expected at most 16" },
        { "5 modifiers, 9 action processors", $"{ActionPlace} binding 1: 5 modifiers, expected at most 4" },
        { "9 action processors, 9 binding processors", $"{ActionPlace}: 9 processors, expected at most 8" },
        { "9 binding processors, threshold 0", $"{ActionPlace} binding 1: 9 processors, expected at most 8" },
        { "threshold 0, KeyRepeat on Axis1D", $"{ActionPlace}: PressThreshold 0, expected above 0 and at most 1" },
        { "KeyRepeat on Axis1D, Vector2 on Axis1D", $"{ActionPlace}: KeyRepeat set on kind Axis1D, expected only on Button" },
        { "binding 0 processors, binding 1 modifiers", $"{ActionPlace} binding 1: 5 modifiers, expected at most 4" },
        { "binding 0 kind, binding 1 processors", $"{ActionPlace} binding 1: 9 processors, expected at most 8" },
        { "bindings 1 and 2, 5 and 6 modifiers", $"{ActionPlace} binding 1: 5 modifiers, expected at most 4" },
        { "action 1 threshold, action 2 name", $"{ActionPlace}: PressThreshold 0, expected above 0 and at most 1" },
        { "context 1 threshold, context 2 name", $"{ActionPlace}: PressThreshold 0, expected above 0 and at most 1" },
        { "bindings 1 and 2, 9 and 10 processors", $"{ActionPlace} binding 1: 9 processors, expected at most 8" },
        {
            "bindings 1 and 2, Vector2 and Axis1D on Button",
            $"{ActionPlace} binding 1: Vector2 composite, expected a simple binding for a Button action"
        },
        { "KeyRepeat on kind 3", $"{ActionPlace}: KeyRepeat set on kind 3, expected only on Button" },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void Name_Accepted(string target, string name)
    {
        Result<InputMap> result = InputMap.Create(NameFixture(target, name));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
    }

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Name_Rejected(string target, string name)
    {
        Result<InputMap> result = InputMap.Create(NameFixture(target, name));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        string location = target switch
        {
            "map" => $"input map '{name}': ",
            "context" => $"input map 'game': context '{name}': ",
            _ => "input map 'game': context 'second' action 1: ",
        };
        Assert.Equal($"{location}name '{name}' doesn't match {Grammar}", result.Error.Message);
    }

    [Theory]
    [MemberData(nameof(FailureMessages))]
    public void Failure_MessageNamesLocationAndRule(string fixture, string expected)
    {
        Result<InputMap> result = InputMap.Create(Fixture(fixture));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(expected, result.Error.Message);
        Assert.Equal(0, result.Error.NativeCode);
    }

    [Theory]
    [MemberData(nameof(FirstFailures))]
    public void Failure_SeveralBroken_FirstInOrderReported(string fixture, string expected)
    {
        Result<InputMap> result = InputMap.Create(Fixture(fixture));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(expected, result.Error.Message);
    }

    [Theory]
    [InlineData("duplicate action across contexts")]
    [InlineData("duplicate action in a context")]
    [InlineData("duplicate action, first context and action")]
    public void DuplicateActionNames_AcrossAndWithinContexts_Fail(string fixture)
    {
        Result<InputMap> result = InputMap.Create(Fixture(fixture));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Contains("name 'jump' is already used by context ", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateActionNames_FirstContextAndAction_NamesBoth()
    {
        Result<InputMap> result = InputMap.Create(Fixture("duplicate action, first context and action"));

        Assert.Equal(
            "input map 'player': context 'menu' action 1: name 'jump' is already used by context 'gameplay' action 0",
            result.Error.Message);
    }

    [Theory]
    [InlineData("duplicate context")]
    [InlineData("duplicate first context")]
    public void DuplicateContextNames_Fail(string fixture)
    {
        Result<InputMap> result = InputMap.Create(Fixture(fixture));

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Contains("name 'gameplay' is already used by context ", result.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DuplicateContextNames_FirstContext_NamesIt()
    {
        Result<InputMap> result = InputMap.Create(Fixture("duplicate first context"));

        Assert.Equal(
            "input map 'player': context 2 'gameplay': name 'gameplay' is already used by context 0",
            result.Error.Message);
    }

    [Fact]
    public void Names_SameAcrossMapContextAndAction_Pass()
    {
        // Action names are unique among actions and context names among contexts; the map, a context and an action
        // may share a name.
        InputMapDefinition definition = new()
        {
            Name = "menu",
            Contexts =
            [
                Context("gameplay", "jump"),
                Context("menu", "menu", "gameplay"),
            ],
        };

        Result<InputMap> result = InputMap.Create(definition);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(63, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    [InlineData(66, false)]
    public void ContextCount_Limits(int count, bool valid)
    {
        InputMapDefinition definition = new() { Name = "player", Contexts = Contexts(count, actionsPerContext: 1) };

        Result<InputMap> result = InputMap.Create(definition);

        Assert.Equal(valid, result.IsSuccess);
        if (valid)
        {
            Assert.Equal(count, result.Value.ActionCount);
            Assert.Equal(count, result.Value.Definition.Contexts.Count);
        }
        else
        {
            Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
            Assert.Equal(
                string.Create(CultureInfo.InvariantCulture, $"input map 'player': {count} contexts, expected 1 to 64"),
                result.Error.Message);
        }
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(4095, true)]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    [InlineData(8192, false)]
    public void ActionCount_Limits(int count, bool valid)
    {
        // The actions are spread over three contexts, each with fewer than 4,096, so only the map's total can fail.
        InputMapDefinition definition = new() { Name = "player", Contexts = SpreadActions(count) };

        Result<InputMap> result = InputMap.Create(definition);

        Assert.Equal(valid, result.IsSuccess);
        if (valid)
        {
            Assert.Equal(count, result.Value.ActionCount);
        }
        else
        {
            Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
            Assert.Equal(
                string.Create(CultureInfo.InvariantCulture, $"input map 'player': {count} actions, expected at most 4096"),
                result.Error.Message);
        }
    }

    [Fact]
    public void ActionCount_OneContext_LimitIsTheSame()
    {
        InputMapDefinition accepted = new() { Name = "player", Contexts = Contexts(1, actionsPerContext: 4096) };
        InputMapDefinition rejected = new() { Name = "player", Contexts = Contexts(1, actionsPerContext: 4097) };

        Assert.Equal(4096, InputMap.Create(accepted).Value.ActionCount);
        Assert.Equal("input map 'player': 4097 actions, expected at most 4096", InputMap.Create(rejected).Error.Message);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(15, true)]
    [InlineData(16, true)]
    [InlineData(17, false)]
    [InlineData(32, false)]
    public void BindingCount_Limits(int count, bool valid)
    {
        Result<InputMap> result = InputMap.Create(ActionFixture(Action(ActionKind.Button, Repeat(Simple(_key), count))));

        AssertResult(result, valid, $"{ActionPlace}: {count} bindings, expected at most 16");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(8, false)]
    public void ModifierCount_Limits(int count, bool valid)
    {
        InputActionDefinition action = Action(ActionKind.Button, Simple(_key), WithModifiers(count));

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        AssertResult(result, valid, $"{ActionPlace} binding 1: {count} modifiers, expected at most 4");
    }

    [Theory]
    [InlineData("action", 0, true)]
    [InlineData("action", 1, true)]
    [InlineData("action", 7, true)]
    [InlineData("action", 8, true)]
    [InlineData("action", 9, false)]
    [InlineData("action", 16, false)]
    [InlineData("binding", 0, true)]
    [InlineData("binding", 1, true)]
    [InlineData("binding", 7, true)]
    [InlineData("binding", 8, true)]
    [InlineData("binding", 9, false)]
    [InlineData("binding", 16, false)]
    public void ProcessorCount_Limits(string list, int count, bool valid)
    {
        bool onAction = list == "action";
        InputActionDefinition action = onAction
            ? Action(ActionKind.Button, Simple(_key)) with { Processors = Processors(count) }
            : Action(ActionKind.Button, Simple(_key), WithProcessors(count));

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        string place = onAction ? ActionPlace : $"{ActionPlace} binding 1";
        AssertResult(result, valid, $"{place}: {count} processors, expected at most 8");
    }

    [Fact]
    public void ListLimits_EveryListFull_Pass()
    {
        // Each limit is one list's, not a total over the action, the context or the map.
        InputBinding binding = Simple(_key) with { Modifiers = Repeat(_ctrl, 4), Processors = Processors(8) };
        InputActionDefinition action = Action(ActionKind.Button, Repeat(binding, 16)) with { Processors = Processors(8) };

        AssertCreated(InputMap.Create(Gameplay(action, action with { Name = "other" })));
    }

    [Theory]
    [InlineData(1f, true, "1")]
    [InlineData(float.Epsilon, true, "1E-45")]
    [InlineData(0.5f, true, "0.5")]
    [InlineData(0.99999994f, true, "0.99999994")]
    [InlineData(0f, false, "0")]
    [InlineData(-0f, false, "-0")]
    [InlineData(-float.Epsilon, false, "-1E-45")]
    [InlineData(-0.1f, false, "-0.1")]
    [InlineData(1.0000001f, false, "1.0000001")]
    [InlineData(2f, false, "2")]
    [InlineData(float.NaN, false, "NaN")]
    [InlineData(float.PositiveInfinity, false, "Infinity")]
    [InlineData(float.NegativeInfinity, false, "-Infinity")]
    public void PressThreshold_Limits(float threshold, bool valid, string text)
    {
        InputActionDefinition action = Action(ActionKind.Button, Simple(_key)) with { PressThreshold = threshold };

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        AssertResult(result, valid, $"{ActionPlace}: PressThreshold {text}, expected above 0 and at most 1");
    }

    [Fact]
    public void PressThreshold_Default_Passes()
    {
        InputMap map = InputMap.Create(ActionFixture(Action(ActionKind.Button, Simple(_key)))).Value;

        Assert.Equal(0.5f, map.Definition.Contexts[1].Actions[1].PressThreshold);
    }

    [Theory]
    [InlineData(ActionKind.Axis1D)]
    [InlineData(ActionKind.Axis2D)]
    public void PressThreshold_OtherKinds_CheckedToo(ActionKind kind)
    {
        InputActionDefinition valid = Action(kind, Valid(kind)) with { PressThreshold = 1f };
        InputActionDefinition broken = valid with { PressThreshold = 0f };

        AssertCreated(InputMap.Create(ActionFixture(valid)));
        AssertResult(
            InputMap.Create(ActionFixture(broken)), false, $"{ActionPlace}: PressThreshold 0, expected above 0 and at most 1");
    }

    [Fact]
    public void PressThreshold_OtherCulture_MessageIsInvariant()
    {
        InputMapDefinition definition = ActionFixture(Action(ActionKind.Button) with { PressThreshold = -0.1f });
        CultureInfo original = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            Result<InputMap> result = InputMap.Create(definition);

            AssertResult(result, false, $"{ActionPlace}: PressThreshold -0.1, expected above 0 and at most 1");
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [InlineData(ActionKind.Button, true)]
    [InlineData(ActionKind.Axis1D, false)]
    [InlineData(ActionKind.Axis2D, false)]
    public void KeyRepeat_ButtonOnly(ActionKind kind, bool valid)
    {
        InputActionDefinition without = Action(kind, Valid(kind));
        InputActionDefinition with = without with { KeyRepeat = true };

        AssertCreated(InputMap.Create(ActionFixture(without)));
        AssertResult(
            InputMap.Create(ActionFixture(with)), valid, $"{ActionPlace}: KeyRepeat set on kind {kind}, expected only on Button");
    }

    [Theory]
    [MemberData(nameof(ControlsByAction))]
    public void SimpleBinding_ByActionKind(ControlKind control, ActionKind kind)
    {
        Assert.True(_simpleVerdicts.TryGetValue(control, out Verdicts verdicts), $"ControlKind.{control} has no verdict.");
        InputActionDefinition action = Action(kind, Valid(kind), Simple(OfKind(control)));

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        string rule = kind == ActionKind.Button
            ? $"{control} control, expected a button-like control for a Button action"
            : "simple binding, expected an Axis2D or Vector2 composite for an Axis2D action";
        AssertResult(result, verdicts.For(kind), $"{ActionPlace} binding 1: {rule}");
    }

    [Theory]
    [MemberData(nameof(CompositesByAction))]
    public void Composite_ByActionKind(CompositeKind composite, ActionKind kind)
    {
        Assert.True(_compositeVerdicts.TryGetValue(composite, out Verdicts verdicts), $"CompositeKind.{composite} has no verdict.");
        InputActionDefinition action = Action(kind, Valid(kind), Composite(composite));

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        AssertResult(result, verdicts.For(kind), $"{ActionPlace} binding 1: {CompositeRule(composite, kind)}");
    }

    [Theory]
    [InlineData(ActionKind.Button, 4)]
    [InlineData(ActionKind.Button, 255)]
    [InlineData(ActionKind.Axis1D, 4)]
    [InlineData(ActionKind.Axis1D, 255)]
    [InlineData(ActionKind.Axis2D, 4)]
    [InlineData(ActionKind.Axis2D, 255)]
    public void Composite_UndefinedKind_NoActionTakesIt(ActionKind kind, byte value)
    {
        var composite = (CompositeKind)value;
        InputActionDefinition action = Action(kind, Valid(kind), new InputBinding { Composite = composite });

        Result<InputMap> result = InputMap.Create(ActionFixture(action));

        AssertResult(result, false, $"{ActionPlace} binding 1: {CompositeRule(composite, kind)}");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(255, false)]
    public void ActionKind_Undefined_FailsWithAndWithoutBindings(byte value, bool valid)
    {
        var kind = (ActionKind)value;

        AssertResult(InputMap.Create(ActionFixture(Action(kind))), valid, $"{ActionPlace}: undefined action kind {value}");
        AssertResult(
            InputMap.Create(ActionFixture(Action(kind, Valid(kind)))), valid, $"{ActionPlace}: undefined action kind {value}");
    }

    [Theory]
    [InlineData("modifiers", 0)]
    [InlineData("modifiers", 15)]
    [InlineData("processors", 0)]
    [InlineData("processors", 15)]
    [InlineData("control kind", 0)]
    [InlineData("control kind", 15)]
    [InlineData("composite kind", 0)]
    [InlineData("composite kind", 15)]
    public void Failure_NamesBindingIndex(string rule, int index)
    {
        // Sixteen bindings, so 0 is the first and 15 the last; every other one is valid.
        (InputBinding broken, string expected) = rule switch
        {
            "modifiers" => (WithModifiers(5), "5 modifiers, expected at most 4"),
            "processors" => (WithProcessors(9), "9 processors, expected at most 8"),
            "control kind" => (
                Simple(OfKind(ControlKind.MouseDelta)),
                "MouseDelta control, expected a button-like control for a Button action"),
            _ => (Composite(CompositeKind.Axis1D), "Axis1D composite, expected a simple binding for a Button action"),
        };
        InputBinding[] bindings = Repeat(Simple(_key), 16);
        bindings[index] = broken;

        Result<InputMap> result = InputMap.Create(ActionFixture(Action(ActionKind.Button, bindings)));

        AssertResult(result, false, $"{ActionPlace} binding {index}: {expected}");
    }

    private static void AssertCreated(Result<InputMap> result) =>
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);

    private static void AssertResult(Result<InputMap> result, bool valid, FormattableString message)
    {
        if (valid)
        {
            AssertCreated(result);
            return;
        }

        string expected = message.ToString(CultureInfo.InvariantCulture);
        Assert.True(result.IsFailure, $"The map was created, expected: {expected}");
        Assert.Equal(ErrorKind.InvalidData, result.Error.Kind);
        Assert.Equal(expected, result.Error.Message);
    }

    // The rule a composite of the given kind breaks on an action kind that doesn't take it.
    private static string CompositeRule(CompositeKind composite, ActionKind kind)
    {
        string found = composite == CompositeKind.None ? "simple binding" : $"{composite} composite";
        string taken = kind switch
        {
            ActionKind.Button => "a simple binding for a Button action",
            ActionKind.Axis1D => "a simple binding or an Axis1D composite for an Axis1D action",
            _ => "an Axis2D or Vector2 composite for an Axis2D action",
        };
        return $"{found}, expected {taken}";
    }

    // Every member of an enum with every action kind.
    private static TheoryData<T, ActionKind> ByAction<T>()
        where T : struct, Enum
    {
        TheoryData<T, ActionKind> data = [];
        foreach (T value in Enum.GetValues<T>())
        {
            foreach (ActionKind kind in Enum.GetValues<ActionKind>())
            {
                data.Add(value, kind);
            }
        }

        return data;
    }

    private static TheoryData<string, string> Cross(string[] names)
    {
        TheoryData<string, string> data = [];
        foreach (string target in _targets)
        {
            foreach (string name in names)
            {
                data.Add(target, name);
            }
        }

        return data;
    }

    // A valid map with the name under test as the map's, as the second context's or as the second context's second
    // action.
    private static InputMapDefinition NameFixture(string target, string name)
    {
        string mapName = target == "map" ? name : "game";
        string contextName = target == "context" ? name : "second";
        string actionName = target == "action" ? name : "second-action";
        return new()
        {
            Name = mapName,
            Contexts =
            [
                Context("first", "first-action", "other-action"),
                Context(contextName, "third-action", actionName),
            ],
        };
    }

    private static InputMapDefinition Fixture(string fixture) => fixture switch
    {
        "map name" => Map("Player", Context("gameplay", "jump")),
        "context name" => Map("player", Context("gameplay", "jump"), Context("Menu", "back")),
        "action name" => Map("player", Context("menu", "back"), Context("gameplay", "fire", "move", "aim", "Jump")),
        "no contexts" => Map("player"),
        "65 contexts" => new() { Name = "player", Contexts = Contexts(65, actionsPerContext: 1) },
        "4097 actions" => new() { Name = "player", Contexts = SpreadActions(4097) },
        "duplicate context" => Map("player", Context("menu"), Context("gameplay"), Context("hud"), Context("gameplay")),
        "duplicate first context" => Map("player", Context("gameplay"), Context("menu"), Context("gameplay")),
        "duplicate action across contexts" =>
            Map("player", Context("gameplay", "fire", "jump", "aim"), Context("hud"), Context("menu", "jump")),
        "duplicate action in a context" => Map("player", Context("menu", "back"), Context("gameplay", "fire", "jump", "jump")),
        "duplicate action, first context and action" =>
            Map("player", Context("gameplay", "jump"), Context("menu", "back", "jump")),
        "map name, 65 contexts" => new() { Name = "Player", Contexts = Contexts(65, actionsPerContext: 1) },
        "0 contexts, bad map name" => Map("-player"),
        "65 contexts, 4097 actions" => new() { Name = "player", Contexts = Contexts(65, actionsPerContext: 64) },
        "4097 actions, bad context name" => new()
        {
            Name = "player",
            Contexts = [.. SpreadActions(4097), Context("Menu")],
        },
        "context 0 action, context 1 name" => Map("player", Context("gameplay", "jump", "Fire"), Context("Menu", "back")),
        "context name, its action" => Map("player", Context("gameplay", "jump"), Context("Menu", "Back")),
        "action name, then its duplicate" => Map("player", Context("gameplay", "fire", "Jump", "fire")),
        "duplicate context, its bad action" => Map("player", Context("gameplay", "jump"), Context("gameplay", "Fire")),
        _ => ActionFixture(fixture),
    };

    // The fixtures of the rules on one action, by the rules they break.
    private static InputMapDefinition ActionFixture(string fixture) => fixture switch
    {
        "17 bindings" => ActionFixture(Action(ActionKind.Button, Repeat(Simple(_key), 17))),
        "5 modifiers" => ActionFixture(Third(ActionKind.Button, WithModifiers(5))),
        "9 action processors" => ActionFixture(Action(ActionKind.Button, Simple(_key)) with { Processors = Processors(9) }),
        "9 binding processors" => ActionFixture(Third(ActionKind.Button, WithProcessors(9))),
        "threshold 0" => ActionFixture(Action(ActionKind.Button, Simple(_key)) with { PressThreshold = 0f }),
        "KeyRepeat on Axis1D" => ActionFixture(Action(ActionKind.Axis1D, Simple(_key)) with { KeyRepeat = true }),
        "MouseWheel on Button" => ActionFixture(Third(ActionKind.Button, Simple(OfKind(ControlKind.MouseWheel)))),
        "Vector2 on Button" => ActionFixture(Third(ActionKind.Button, Composite(CompositeKind.Vector2))),
        "Vector2 on Axis1D" => ActionFixture(Third(ActionKind.Axis1D, Composite(CompositeKind.Vector2))),
        "Axis1D on Axis2D" => ActionFixture(Third(ActionKind.Axis2D, Composite(CompositeKind.Axis1D))),
        "simple binding on Axis2D" => ActionFixture(Third(ActionKind.Axis2D, Simple(_key))),
        "bad action name, 17 bindings" =>
            ActionFixture(Action(ActionKind.Button, Repeat(Simple(_key), 17)) with { Name = "Jump" }),
        "duplicate action name, 17 bindings" =>
            ActionFixture(Action(ActionKind.Button, Repeat(Simple(_key), 17)) with { Name = "fire" }),
        "17 bindings, 5 modifiers" => ActionFixture(Action(ActionKind.Button, Repeat(WithModifiers(5), 17))),
        "5 modifiers, 9 action processors" =>
            ActionFixture(Action(ActionKind.Button, Simple(_key), WithModifiers(5)) with { Processors = Processors(9) }),
        "9 action processors, 9 binding processors" =>
            ActionFixture(Action(ActionKind.Button, WithProcessors(9)) with { Processors = Processors(9) }),
        "9 binding processors, threshold 0" =>
            ActionFixture(Action(ActionKind.Button, Simple(_key), WithProcessors(9)) with { PressThreshold = 0f }),
        "threshold 0, KeyRepeat on Axis1D" =>
            ActionFixture(Action(ActionKind.Axis1D, Simple(_key)) with { PressThreshold = 0f, KeyRepeat = true }),
        "KeyRepeat on Axis1D, Vector2 on Axis1D" =>
            ActionFixture(Action(ActionKind.Axis1D, Composite(CompositeKind.Vector2)) with { KeyRepeat = true }),
        "binding 0 processors, binding 1 modifiers" =>
            ActionFixture(Action(ActionKind.Button, WithProcessors(9), WithModifiers(5))),
        "binding 0 kind, binding 1 processors" =>
            ActionFixture(Action(ActionKind.Button, Composite(CompositeKind.Vector2), WithProcessors(9))),
        "bindings 1 and 2, 5 and 6 modifiers" =>
            ActionFixture(Action(ActionKind.Button, Simple(_key), WithModifiers(5), WithModifiers(6))),
        "action 1 threshold, action 2 name" => Gameplay(
            Action(ActionKind.Button) with { Name = "fire" },
            Action(ActionKind.Button) with { PressThreshold = 0f },
            Action(ActionKind.Button) with { Name = "Jump" }),
        "context 1 threshold, context 2 name" => new()
        {
            Name = "player",
            Contexts = [.. ActionFixture("threshold 0").Contexts, Context("Hud")],
        },
        "bindings 1 and 2, 9 and 10 processors" =>
            ActionFixture(Action(ActionKind.Button, Simple(_key), WithProcessors(9), WithProcessors(10))),
        "bindings 1 and 2, Vector2 and Axis1D on Button" => ActionFixture(
            Action(ActionKind.Button, Simple(_key), Composite(CompositeKind.Vector2), Composite(CompositeKind.Axis1D))),
        "KeyRepeat on kind 3" => ActionFixture(Action((ActionKind)3) with { KeyRepeat = true }),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture, "no such fixture"),
    };

    // A valid map but for the action, the second of the second context.
    private static InputMapDefinition ActionFixture(InputActionDefinition action) =>
        Gameplay(Action(ActionKind.Button, Simple(_key)) with { Name = "fire" }, action);

    private static InputMapDefinition Gameplay(params InputActionDefinition[] actions) =>
        Map("player", Context("menu", "back"), new InputContextDefinition { Name = "gameplay", Actions = actions });

    private static InputActionDefinition Action(ActionKind kind, params InputBinding[] bindings) =>
        new() { Name = "act", Kind = kind, Bindings = bindings };

    // An action whose third binding is the given one, after two valid ones.
    private static InputActionDefinition Third(ActionKind kind, InputBinding binding) =>
        Action(kind, Valid(kind), Valid(kind), binding);

    // A binding the action kind takes.
    private static InputBinding Valid(ActionKind kind) =>
        kind == ActionKind.Axis2D ? Composite(CompositeKind.Axis2D) : Simple(_key);

    private static InputBinding Simple(InputControl control) => new() { Control = control };

    private static InputBinding WithModifiers(int count) => Simple(_key) with { Modifiers = Repeat(_ctrl, count) };

    private static InputBinding WithProcessors(int count) => Simple(_key) with { Processors = Processors(count) };

    private static InputProcessor[] Processors(int count) => Repeat(InputProcessor.Normalize(), count);

    // A complete composite of the given kind; None is a simple binding.
    private static InputBinding Composite(CompositeKind kind) => kind switch
    {
        CompositeKind.None => Simple(_key),
        CompositeKind.Axis1D => new()
        {
            Composite = kind,
            Parts = [new(CompositePart.Negative, _key), new(CompositePart.Positive, _ctrl)],
        },
        CompositeKind.Axis2D => new()
        {
            Composite = kind,
            Parts =
            [
                new(CompositePart.Up, _key),
                new(CompositePart.Down, _ctrl),
                new(CompositePart.Left, OfKind(ControlKind.Keycode)),
                new(CompositePart.Right, OfKind(ControlKind.MouseButton)),
            ],
        },
        CompositeKind.Vector2 => new()
        {
            Composite = kind,
            Parts =
            [
                new(CompositePart.X, InputControl.ForMouseDelta(AxisComponent.X)),
                new(CompositePart.Y, InputControl.ForMouseDelta(AxisComponent.Y)),
            ],
        },
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such composite"),
    };

    private static InputControl OfKind(ControlKind kind) => kind switch
    {
        ControlKind.None => default,
        ControlKind.Key => _key,
        ControlKind.Keycode => InputControl.ForKeycode(new Keycode('i')),
        ControlKind.MouseButton => InputControl.ForMouseButton(MouseButton.Left),
        ControlKind.MouseDelta => InputControl.ForMouseDelta(AxisComponent.X),
        ControlKind.MouseWheel => InputControl.ForMouseWheel(AxisComponent.Y),
        ControlKind.MouseWheelStep => InputControl.ForMouseWheelStep(AxisComponent.Y, negative: false),
        ControlKind.MousePosition => InputControl.ForMousePosition(AxisComponent.X),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no such control kind"),
    };

    private static T[] Repeat<T>(T item, int count)
    {
        var items = new T[count];
        Array.Fill(items, item);
        return items;
    }

    private static InputMapDefinition Map(string name, params InputContextDefinition[] contexts) =>
        new() { Name = name, Contexts = contexts };

    private static InputContextDefinition Context(string name, params string[] actions)
    {
        var definitions = new InputActionDefinition[actions.Length];
        for (int i = 0; i < actions.Length; i++)
        {
            definitions[i] = new() { Name = actions[i], Kind = ActionKind.Button };
        }

        return new() { Name = name, Actions = definitions };
    }

    // Contexts c0, c1, ... with uniquely named actions.
    private static InputContextDefinition[] Contexts(int count, int actionsPerContext)
    {
        var contexts = new InputContextDefinition[count];
        for (int c = 0; c < count; c++)
        {
            contexts[c] = Context(string.Create(CultureInfo.InvariantCulture, $"c{c}"), ActionNames(c, actionsPerContext));
        }

        return contexts;
    }

    // Three contexts sharing the actions as evenly as they go.
    private static InputContextDefinition[] SpreadActions(int count)
    {
        var contexts = new InputContextDefinition[3];
        int start = 0;
        for (int c = 0; c < 3; c++)
        {
            int size = (count - start) / (3 - c);
            contexts[c] = Context(string.Create(CultureInfo.InvariantCulture, $"c{c}"), ActionNames(c, size));
            start += size;
        }

        return contexts;
    }

    private static string[] ActionNames(int context, int count)
    {
        string[] names = new string[count];
        for (int a = 0; a < count; a++)
        {
            names[a] = string.Create(CultureInfo.InvariantCulture, $"c{context}.a{a}");
        }

        return names;
    }

    // Whether each action kind takes a binding.
    private readonly record struct Verdicts(bool Button, bool Axis1D, bool Axis2D)
    {
        public bool For(ActionKind kind) => kind switch
        {
            ActionKind.Button => Button,
            ActionKind.Axis1D => Axis1D,
            ActionKind.Axis2D => Axis2D,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "no verdict for the action kind"),
        };
    }
}
