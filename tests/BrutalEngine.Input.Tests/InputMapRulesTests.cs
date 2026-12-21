using System;
using System.Globalization;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Input.Tests;

// The map-level rules of InputMap.Create, one table per rule. Each fixture puts the name under test after a valid
// context and a valid action, so a check that stops after the first element fails.
public sealed class InputMapRulesTests
{
    private const string Grammar = "[a-z0-9][a-z0-9._-]{0,63}";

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
        _ => throw new ArgumentOutOfRangeException(nameof(fixture), fixture, "no such fixture"),
    };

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
}
