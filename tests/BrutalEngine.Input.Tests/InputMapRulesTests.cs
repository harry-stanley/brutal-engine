using System;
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
    };

    // Fixtures that break two rules: the one that runs first is reported.
    public static TheoryData<string, string> FirstFailures => new()
    {
        { "context 0 action, context 1 name", $"input map 'player': context 'gameplay' action 1: name 'Fire' doesn't match {Grammar}" },
        { "context name, its action", $"input map 'player': context 'Menu': name 'Menu' doesn't match {Grammar}" },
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
        "context 0 action, context 1 name" => Map("player", Context("gameplay", "jump", "Fire"), Context("Menu", "back")),
        "context name, its action" => Map("player", Context("gameplay", "jump"), Context("Menu", "Back")),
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
}
