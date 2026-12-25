using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

/// <summary>
/// A player's bindings going into a service and coming out of it. Entries are written as <c>jump 0 key:W; move 0 Up none</c>, and
/// one whose control this version doesn't know as <c>jump 0 ?gamepad:South</c>.
/// </summary>
public sealed partial class ApplyUserBindingsTests
{
    private const string SameSlot = "an entry before it has the same slot";
    private const string NoAction = "the map has no such action";

    // An action of each kind, one with a modifier and one without a binding.
    private static readonly InputMap _map = MapOf(
    [
        .. Parse("game: jump key:Space; run key:R; fire key:Lshift key:F; move axis2d=key:W,key:S,key:A,key:D; steer axis1d=key:Q,key:E")
            .Definition.Contexts,
        Context("menu", new InputActionDefinition { Name = "look", Kind = ActionKind.Axis2D }),
    ]);

    // Between, before and behind entries that fit, which apply all the same.
    [Theory]
    [InlineData("crouch 0 key:C", $"'crouch' binding 0: {NoAction}")]
    [InlineData("jump 16 key:W", "'jump' binding 16: Slot names binding 16, expected 0 to 15 for action 'jump'")]
    [InlineData("jump -1 key:W", "'jump' binding -1: Slot names binding -1, expected 0 to 15 for action 'jump'")]
    [InlineData("jump -2147483648 none", "'jump' binding -2147483648: Slot names binding -2147483648, expected 0 to 15 for action 'jump'")]
    [InlineData("move 1 Up key:W", "'move' binding 1 part Up: Slot names binding 1, expected 0 to 0 for action 'move'")]
    [InlineData("look 0 key:W", "'look' binding 0: Slot names binding 0, and action 'look' of kind Axis2D has none")]
    [InlineData("jump 0 Up key:W", "'jump' binding 0 part Up: Slot names part Up, expected None for binding 0 of action 'jump'")]
    [InlineData("jump 2 Up key:W", "'jump' binding 2 part Up: Slot names part Up, expected None for binding 2 of action 'jump'")]
    [InlineData("steer 0 none", "'steer' binding 0: Slot names part None, expected Negative or Positive for binding 0 of action 'steer'")]
    [InlineData("jump 0 mouse-delta:X", "'jump' binding 0: Binding 0 of action 'jump' can't have 'mouse-delta:X': MouseDelta control, expected a button-like control for a Button action")]
    [InlineData("jump 2 mouse-delta:X", "'jump' binding 2: Binding 2 of action 'jump' can't have 'mouse-delta:X': MouseDelta control, expected a button-like control for a Button action")]
    [InlineData("fire 0 key:Lshift", "'fire' binding 0: Binding 0 of action 'fire' can't have 'key:Lshift': it is one of the binding's own modifiers")]
    [InlineData("jump 0 ?gamepad:South", "'jump' binding 0: 'gamepad:South' isn't a control that this version knows")]
    [InlineData("move 0 Up ?a\nb", @"'move' binding 0 part Up: 'a\u000Ab' isn't a control that this version knows")]

    // Of two reasons the slot's counts.
    [InlineData("crouch 16 ?x", $"'crouch' binding 16: {NoAction}")]
    [InlineData("jump 16 ?x", "'jump' binding 16: Slot names binding 16, expected 0 to 15 for action 'jump'")]
    public void UnfitEntries_AreListed(string entry, string listed)
    {
        for (int place = 0; place <= 2; place++)
        {
            ButtonRig rig = new(_map);
            List<string> entries = ["run 0 key:J", "jump 1 none"];
            entries.Insert(place, entry);

            UserBindingsReport report = rig.Service.ApplyUserBindings(Bindings(string.Join("; ", entries)));

            Assert.Equal([listed], report.Ignored);
            Assert.Equal(2, report.Applied);
            Assert.Equal($"jump 1 none; run 0 key:J; {entry}", Text(rig.Service.GetUserBindings()));
            rig.AssertFrames("run", "+R", "idle", "+J", "held +1");
        }
    }

    [Theory]
    [InlineData("jump 0 key:W; jump 0 key:E", 1, "jump 0 key:W", $"'jump' binding 0: {SameSlot}")]
    [InlineData("jump 0 key:W; jump 0 ?x", 1, "jump 0 key:W", $"'jump' binding 0: {SameSlot}")]
    [InlineData("jump 0 ?x; jump 0 key:E", 0, "jump 0 ?x", "'jump' binding 0: 'x' isn't a control that this version knows", $"'jump' binding 0: {SameSlot}")]
    [InlineData("crouch 0 ?x; crouch 0 ?y", 0, "crouch 0 ?x", $"'crouch' binding 0: {NoAction}", $"'crouch' binding 0: {SameSlot}")]
    [InlineData("move 0 Up key:I; move 0 Down key:K; move 0 Up key:J", 2, "move 0 Up key:I; move 0 Down key:K", $"'move' binding 0 part Up: {SameSlot}")]
    [InlineData("jump 0 key:W; jump 1 key:W; run 0 key:W", 3, "jump 0 key:W; jump 1 key:W; run 0 key:W")]
    public void SecondEntryForASlot_IsListedAndNotKept(string entries, int applied, string after, params string[] listed)
    {
        ButtonRig rig = new(_map);

        UserBindingsReport report = rig.Service.ApplyUserBindings(Bindings(entries));

        Assert.Equal(listed, report.Ignored);
        Assert.Equal(applied, report.Applied);
        Assert.Equal(after, Text(rig.Service.GetUserBindings()));
    }

    [Theory]
    [InlineData("", 0, "jump", "+Space", "held +1")]
    [InlineData("jump 0 none", 1, "jump", "+Space", "idle")]
    [InlineData("jump 0 key:Space", 1, "jump", "+Space", "held +1")]
    [InlineData("jump 15 key:W", 1, "jump", "+W", "held +1", "-W +Space", "held +1 -")]
    [InlineData("steer 1 mouse-wheel:Y", 1, "steer", "wheel=0,2", "2", "+Q", "-1")]
    [InlineData("move 0 Left key:Left", 1, "move", "+A", "0 0", "+Left", "-1 0")]
    public void FittingEntries_Apply(string entries, int applied, string action, params string[] callsAndReads)
    {
        ButtonRig rig = new(_map);

        UserBindingsReport report = rig.Service.ApplyUserBindings(Bindings(entries));

        Assert.Equal((applied, 0), (report.Applied, report.Ignored.Count));
        rig.AssertFrames(action, callsAndReads);
        Assert.Same(_map, rig.Service.Map);
    }

    // What was changed before goes, and only the slots with another control start over.
    [Fact]
    public void Apply_TakesThePlaceOfAllChanges()
    {
        ButtonRig rig = new(_map);
        rig.Call("set jump 1 key:J");
        rig.Call("set steer 0 Negative key:K");
        _ = rig.Service.ApplyUserBindings(Bindings("jump 1 key:J; crouch 0 key:C"));
        rig.AssertFrames("jump", "+Space +K", "held +1");

        _ = rig.Service.ApplyUserBindings(Bindings("run 0 key:K; run 1 key:L"));

        rig.AssertFrames("jump", "", "held", "-Space", "idle -", "+J", "idle");
        rig.AssertFrames("run", "", "idle", "-K +K", "held +1", "-K +L", "held +1 -");
        rig.AssertFrames("steer", "+Q", "-1");
        Assert.Equal("run 0 key:K; run 1 key:L", Text(rig.Service.GetUserBindings()));
    }

    // The map's own bindings decide what fits, and not those in use, where another part is unbound. A slot that keeps its changed
    // control goes on while that is held. And without an entry that fits, the changes go all the same.
    [Theory]
    [InlineData("set move 0 Left none", "move 0 Up key:I", 1, "move", "+I", "0 -1", "-I +A", "-1 0")]
    [InlineData("set jump 0 key:J|+J", "jump 0 key:J; run 0 key:E", 2, "jump", "", "held", "-J", "idle -")]
    [InlineData("set jump 0 key:J", "", 0, "jump", "+J", "idle", "+Space", "held +1")]
    [InlineData("set jump 0 key:J", "crouch 0 key:C", 0, "jump", "+J", "idle", "+Space", "held +1")]
    public void Apply_ToAChangedService(string calls, string entries, int applied, string action, params string[] callsAndReads)
    {
        ButtonRig rig = new(_map);
        Array.ForEach(calls.Split('|'), rig.Call);

        UserBindingsReport report = rig.Service.ApplyUserBindings(Bindings(entries));

        Assert.Equal(applied, report.Applied);
        rig.AssertFrames(action, callsAndReads);
        Assert.Equal(entries, Text(rig.Service.GetUserBindings()));
    }

    [Theory]
    [InlineData("listen jump", RebindState.Cancelled)]
    [InlineData("listen jump|+E", RebindState.Cancelled)]
    [InlineData("listen jump|+E|apply keep", RebindState.Applied)]
    public void CancelsARebind(string calls, RebindState state)
    {
        ButtonRig rig = new(_map);
        Array.ForEach(calls.Split('|'), rig.Call);

        _ = rig.Service.ApplyUserBindings(Bindings("run 0 key:J"));

        Assert.Equal(state, rig.Rebind!.State);
        _ = Assert.Throws<InvalidOperationException>(() => rig.Call("apply keep"));
        rig.AssertFrames("run", "-E +J", "held +1");
        Assert.Equal("run 0 key:J", Text(rig.Service.GetUserBindings()));
    }

    // Names are compared exactly. The rebind goes on, too.
    [Theory]
    [InlineData("other")]
    [InlineData("map.")]
    [InlineData(null)]
    public void OtherMap_Throws(string? map)
    {
        ButtonRig rig = new(_map);
        _ = rig.Service.ApplyUserBindings(Bindings("jump 0 key:W; crouch 0 key:C"));
        rig.Call("listen run");
        InputMapDefinition bindings = rig.Service.Bindings;

        ArgumentException e = Assert.ThrowsAny<ArgumentException>(
            () => rig.Service.ApplyUserBindings(map is null ? null! : Bindings("run 0 key:J", map)));

        Assert.Equal("bindings", e.ParamName);
        Assert.Contains(map is null ? "null" : $"of input map '{map}', and the service has 'map'", e.Message, StringComparison.Ordinal);
        Assert.Same(bindings, rig.Service.Bindings);
        Assert.Equal("jump 0 key:W; crouch 0 key:C", Text(rig.Service.GetUserBindings()));
        Assert.Equal(RebindState.Listening, rig.Rebind!.State);
    }

    internal static UserBindings Bindings(string entries, string map = "map") =>
        new(map, [.. entries.Split("; ", StringSplitOptions.RemoveEmptyEntries).Select(Entry)]);

    internal static string Text(UserBindings bindings) => string.Join("; ", bindings.Entries.ToArray().Select(entry =>
        string.Create(CultureInfo.InvariantCulture, $"{entry.Override.Action} {entry.Override.Binding} ")
        + (entry.Override.Part == CompositePart.None ? "" : $"{entry.Override.Part} ")
        + (entry.UnknownControl is { } unknown ? $"?{unknown}" : entry.Override.Control == default ? "none" : entry.Override.Control.ToString())));

    private static UserBindingsEntry Entry(string text)
    {
        string[] words = text.Split(' ');
        InputControl control = default;
        bool isKnown = words[^1] == "none" || InputControl.TryParse(words[^1], out control);
        Assert.True(isKnown == (words[^1][0] != '?'), text);
        CompositePart part = words.Length > 3 ? Enum.Parse<CompositePart>(words[2]) : CompositePart.None;
        return new(new(words[0], int.Parse(words[1], CultureInfo.InvariantCulture), part, control), isKnown ? null : words[^1][1..]);
    }
}
