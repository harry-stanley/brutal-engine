using System;
using System.Globalization;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// What comes out again: the changes in the map's order, and the entries that didn't fit.
public sealed partial class ApplyUserBindingsTests
{
    private const string Unfit = "jump 0 ?pad:A; crouch 0 key:C; run 1 ?pad:B";

    // An entry goes with its slot's change or reset, and with all changes. "map" has the same name as the one before.
    [Theory]
    [InlineData("", $"run 0 key:J; {Unfit}")]
    [InlineData("set run 0 key:K", $"run 0 key:K; {Unfit}")]
    [InlineData("reset run 0", Unfit)]
    [InlineData("set jump 0 key:E", "jump 0 key:E; run 0 key:J; crouch 0 key:C; run 1 ?pad:B")]
    [InlineData("set jump 0 none", "jump 0 none; run 0 key:J; crouch 0 key:C; run 1 ?pad:B")]
    [InlineData("set jump 1 key:E", $"jump 1 key:E; run 0 key:J; {Unfit}")]
    [InlineData("reset jump 0", "run 0 key:J; crouch 0 key:C; run 1 ?pad:B")]
    [InlineData("reset run 1", "run 0 key:J; jump 0 ?pad:A; crouch 0 key:C")]
    [InlineData("reset", "")]
    [InlineData("reset run 0|reset", "")]

    // A rebind changes its own slot, and those it takes the control from.
    [InlineData("listen jump|+E|apply keep", "jump 0 key:E; run 0 key:J; crouch 0 key:C; run 1 ?pad:B")]
    [InlineData("listen run|+Space|apply keep", $"run 0 key:Space; {Unfit}")]
    [InlineData("listen run|+Space|apply unbind", "jump 0 none; run 0 key:Space; crouch 0 key:C; run 1 ?pad:B")]
    [InlineData("listen run|+Space|apply swap", "jump 0 key:J; run 0 key:Space; crouch 0 key:C; run 1 ?pad:B")]

    // Not tried on the new map, which has the action. It goes when its slot changes there.
    [InlineData("map game: jump key:Space; run key:R; crouch key:X", $"run 0 key:J; {Unfit}")]
    [InlineData("map game: jump key:Space; run key:R; crouch key:X|set crouch 0 key:E", "run 0 key:J; crouch 0 key:E; jump 0 ?pad:A; run 1 ?pad:B")]
    [InlineData("map game: jump key:Space", Unfit)]
    public void UnfitEntries_AreKept(string calls, string after)
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"));
        UserBindingsReport report = rig.Service.ApplyUserBindings(Bindings("jump 0 ?pad:A; crouch 0 key:C; run 0 key:J; run 1 ?pad:B"));
        Assert.Equal((1, 3), (report.Applied, report.Ignored.Count));
        InputMapJsonReadTests.AssertReadOnly(report.Ignored);

        Array.ForEach(calls.Split('|', StringSplitOptions.RemoveEmptyEntries), rig.Call);

        Assert.Equal(after, Text(rig.Service.GetUserBindings()));
        Assert.Equal("map", rig.Service.GetUserBindings().MapName);
    }

    // What throws changes nothing here either.
    [Fact]
    public void UnfitEntries_AreKept_WhenAChangeIsRefused()
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"));
        _ = rig.Service.ApplyUserBindings(Bindings(Unfit));

        _ = Assert.Throws<ArgumentException>(() => rig.Call("set jump 0 mouse-delta:X"));
        _ = Assert.Throws<ArgumentException>(() => rig.Call("reset jump 2"));
        _ = Assert.Throws<InvalidOperationException>(() => rig.Service.SetMap(Named("other", "game: jump mouse-delta:X")));

        // The most changes that there can be. Their action isn't in the map.
        rig.Service.UseOverrides([.. Enumerable.Range(0, 4096).Select(i => new BindingOverride("x", i, CompositePart.None, default))]);
        _ = Assert.Throws<InvalidOperationException>(() => rig.Call("set jump 0 key:E"));

        Assert.Equal(Unfit, Text(rig.Service.GetUserBindings()));
    }

    // The entries belong to the file of the map's name.
    [Theory]
    [InlineData("map", "game: jump key:Space; run key:R", "jump 1 key:W; run 0 key:J; jump 0 ?pad:A; crouch 0 key:C")]
    [InlineData("map", "game: run key:R", "run 0 key:J; jump 0 ?pad:A; crouch 0 key:C")]
    [InlineData("other", "game: jump key:Space; run key:R", "jump 1 key:W; run 0 key:J")]
    [InlineData("other", "game: run key:X; crouch key:Y", "run 0 key:J")]
    [InlineData("other", "game: crouch key:Y", "")]
    public void SetMap_AfterALoad(string name, string map, string after)
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"));
        _ = rig.Service.ApplyUserBindings(Bindings("run 0 key:J; jump 0 ?pad:A; jump 1 key:W; crouch 0 key:C"));

        rig.Service.SetMap(Named(name, map));

        Assert.Equal((name, after), (rig.Service.GetUserBindings().MapName, Text(rig.Service.GetUserBindings())));

        // What is gone doesn't come back.
        rig.Service.SetMap(Named("map", map));
        Assert.Equal(after, Text(rig.Service.GetUserBindings()));
    }

    // In the order of the map, whose second composite has its parts in another one, and not in that of the changes.
    [Fact]
    public void GetUserBindings_InTheOrderOfTheMap()
    {
        CompositeControl[] parts =
            [.. new[] { CompositePart.Right, CompositePart.Up, CompositePart.Left, CompositePart.Down }.Select(part => new CompositeControl(part, default))];
        InputActionDefinition move = Axis("move", "axis2d=key:W,key:S,key:A,key:D", "axis2d=key:Up,key:Down,key:Left,key:Right");
        parts = [.. parts.Select(part => part with { Control = move.Bindings[1].Parts.First(own => own.Part == part.Part).Control })];
        move = move with { Bindings = [move.Bindings[0], move.Bindings[1] with { Parts = parts }] };
        ButtonRig rig = new(MapOf(Context("second", Button("b", "key:B")), Context("first", move, Button("a", "key:Z"))));
        const string InOrder = "b 0 key:F1; b 12 key:F2; move 0 Down key:F3; move 0 Right key:F4; move 1 Right key:F5; move 1 Up key:F6; move 1 Down key:F7; a 0 key:F8";
        string[] entries = InOrder.Split("; ");

        _ = rig.Service.ApplyUserBindings(Bindings(string.Join("; ", entries.Reverse())));

        Assert.Equal(InOrder, Text(rig.Service.GetUserBindings()));
        Assert.Equal(InOrder, Text(rig.Service.GetUserBindings()));
    }

    // The longest name, number and part, with each reason. A control's text can have any length, and an escape is 6 characters.
    [Theory]
    [InlineData("? -2147483648 Negative key:W", NoAction)]
    [InlineData("long -2147483648 Negative key:W", "expected 0 to 15")]
    [InlineData("long 15 Positive key:W", "expected None")]
    [InlineData("axes 0 key:W", "expected Up or Down or Left or Right")]
    [InlineData("long 15 mouse-position:X", "expected a button-like control")]
    [InlineData("line 0 Negative ?", "isn't a control")]
    public void ListedText_Has400CharactersAtMost(string entry, string reason)
    {
        static string Name(string start) => start.PadRight(64, 'a');
        InputMap map = Map(Button(Name("long"), "key:Space"), Axis(Name("axes"), "axis2d=key:W,key:S,key:A,key:D"), Axis(Name("line"), "axis1d=key:Q,key:E"));
        string[] words = entry.Split(' ');
        words[0] = Name(words[0].Replace('?', 'x'));
        words[^1] = words[^1] == "?" ? "?" + new string('\u0001', 1000) : words[^1];
        CultureInfo original = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "minus";
        try
        {
            CultureInfo.CurrentCulture = culture;

            string text = Assert.Single(new ButtonRig(map).Service.ApplyUserBindings(Bindings(string.Join(' ', words))).Ignored);

            Assert.InRange(text.Length, 1, 400);
            Assert.StartsWith($"'{words[0]}' binding {words[1]}", text, StringComparison.Ordinal);
            Assert.Contains(reason, text, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    internal static InputMap Named(string name, string contexts) =>
        InputMap.Create(Parse(contexts).Definition with { Name = name }).Value;
}
