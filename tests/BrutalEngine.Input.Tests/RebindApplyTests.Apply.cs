using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// What a rebind takes, and what it makes of the other slots with its control.
public sealed partial class RebindApplyTests
{
    // One slot without and one with the control, and three with it before and after the slot. The menu's isn't among them.
    private const string None = "game: jump key:Space; run key:R | menu: ok key:W";
    private const string One = "game: jump key:Space; run key:W; walk key:R | menu: ok key:W";
    private const string Three = "game: run key:W; jump key:Space or key:W; move axis2d=key:W,key:S,key:A,key:D | menu: ok key:W";

    // Contexts, the conflicts after the calls, and the calls.
    [Theory]

    // Another action, the action's own other binding, another part of the same composite, and an added binding.
    [InlineData("game: jump key:Space; run key:W", "run 0", "listen jump", "+W")]
    [InlineData("game: jump key:Space or key:W", "jump 1", "listen jump", "+W")]
    [InlineData("game: jump key:W; run key:R", "jump 0", "listen jump 1", "+W")]
    [InlineData("game: move axis2d=key:W,key:S,key:A,key:D", "move 0 Down", "listen move 0 Up", "+S")]
    [InlineData("game: jump key:Space; run key:R", "run 1", "set run 1 key:W", "listen jump", "+W")]
    [InlineData("game: jump key:Space; run mouse:Left; walk mouse-wheel:Y+", "run 0", "listen jump", "+mouse:Left")]
    [InlineData("game: jump key:Space; run mouse:Left; walk mouse-wheel:Y+", "walk 0", "listen jump", "wheel=0,1")]

    // With a modifier, and as a modifier.
    [InlineData("game: jump key:Space; save key:Lctrl key:W", "save 0", "listen jump", "+W")]
    [InlineData("game: jump key:Lctrl key:Space; save key:W", "save 0", "listen jump", "+W")]
    [InlineData("game: jump key:Space; save key:W key:S", "", "listen jump", "+W")]

    // Changed to the control, and away from it.
    [InlineData("game: jump key:Space; run key:R", "run 0", "set run 0 key:W", "listen jump", "+W")]
    [InlineData("game: jump key:Space; run key:W", "", "set run 0 key:R", "listen jump", "+W")]

    // A key and its keycode.
    [InlineData("game: jump key:Space; run keycode:w; walk key:W", "walk 0", "listen jump", "+W/w")]
    [InlineData("game: jump key:Space; run keycode:w; walk key:W", "run 0", "listen-keycode jump", "+W/w")]

    // Another context, the slot itself, and nothing.
    [InlineData("game: jump key:Space | menu: ok key:W", "", "listen jump", "+W")]
    [InlineData("menu: ok key:W | game: jump key:Space; run key:W", "run 0", "listen jump", "+W")]
    [InlineData("game: jump key:W; run key:R", "", "listen jump", "+W")]
    [InlineData("game: jump key:Space; run key:R", "", "listen jump", "+W")]

    // In the order of the map.
    [InlineData("game: run key:W or key:R or key:W; jump key:Space; move axis2d=key:W,key:S,key:W,key:D or axis2d=key:S,key:W,key:A,key:D", "run 0, run 2, move 0 Up, move 0 Left, move 1 Down", "listen jump", "+W")]

    // Only a control has conflicts.
    [InlineData("game: jump key:Space; run key:W", "", "listen jump")]
    [InlineData("game: jump key:Space; run key:Escape", "", "listen jump", "+Escape")]
    [InlineData("game: jump key:Space; run key:W", "", "listen jump", "+W", "cancel")]

    // The list stays as it is, and Apply looks again: one that went away, and one that came.
    [InlineData("game: jump key:Space; run key:W; walk key:R", "run 0", "listen jump", "+W", "set run 0 key:L", "set walk 0 key:W")]
    [InlineData("game: jump key:Space; run key:W; walk key:R", "walk 0", "listen jump", "+W", "set run 0 key:L", "set walk 0 key:W", "apply keep")]
    [InlineData("game: jump key:Space; run key:W; walk key:R", "run 0", "listen jump", "+W", "apply unbind", "set walk 0 key:W")]
    public void Conflicts_AreListed(string contexts, string conflicts, params string[] calls)
    {
        ButtonRig rig = new(Parse(contexts));
        Array.ForEach(calls, rig.Call);

        IReadOnlyList<BindingSlot> actual = rig.Rebind!.Conflicts;

        Assert.Equal(conflicts.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(slot => RebindTests.Slot(rig.Service, slot)), actual);
        if (actual.Count > 0)
        {
            _ = Assert.Throws<NotSupportedException>(() => ((IList<BindingSlot>)actual)[0] = default);
        }
    }

    // Contexts, every slot with its control after the calls, and the calls.
    [Theory]
    [InlineData(None, "jump 0 key:W, run 0 key:R, ok 0 key:W", "listen jump", "+W", "apply keep")]
    [InlineData(None, "jump 0 key:W, run 0 key:R, ok 0 key:W", "listen jump", "+W", "apply unbind")]
    [InlineData(None, "jump 0 key:W, run 0 key:R, ok 0 key:W", "listen jump", "+W", "apply swap")]
    [InlineData(One, "jump 0 key:W, run 0 key:W, walk 0 key:R, ok 0 key:W", "listen jump", "+W", "apply keep")]
    [InlineData(One, "jump 0 key:W, run 0 none, walk 0 key:R, ok 0 key:W", "listen jump", "+W", "apply unbind")]
    [InlineData(One, "jump 0 key:W, run 0 key:Space, walk 0 key:R, ok 0 key:W", "listen jump", "+W", "apply swap")]
    [InlineData(Three, "run 0 key:W, jump 0 key:W, jump 1 key:W, move 0 Up key:W, move 0 Down key:S, move 0 Left key:A, move 0 Right key:D, ok 0 key:W", "listen jump", "+W", "apply keep")]
    [InlineData(Three, "run 0 none, jump 0 key:W, jump 1 none, move 0 Up none, move 0 Down key:S, move 0 Left key:A, move 0 Right key:D, ok 0 key:W", "listen jump", "+W", "apply unbind")]
    [InlineData(Three, "run 0 key:Space, jump 0 key:W, jump 1 none, move 0 Up none, move 0 Down key:S, move 0 Left key:A, move 0 Right key:D, ok 0 key:W", "listen jump", "+W", "apply swap")]

    // The slot had no control: the player took it, or it is a new binding.
    [InlineData(One, "jump 0 key:W, run 0 none, walk 0 key:R, ok 0 key:W", "set jump 0 none", "listen jump", "+W", "apply swap")]
    [InlineData(One, "jump 0 key:Space, jump 1 key:W, run 0 none, walk 0 key:R, ok 0 key:W", "listen jump 1", "+W", "apply swap")]

    // The first conflict can't take the slot's control: its own modifier, or an axis for a button. The second doesn't get it.
    [InlineData("game: jump key:Space; run key:Space key:W; walk key:W", "jump 0 key:W, run 0 none, walk 0 none", "listen jump", "+W", "apply swap")]
    [InlineData("game: turn mouse-wheel:Y or key:T; run key:W; walk key:W", "turn 0 mouse-wheel:Y, turn 1 key:W, run 0 none, walk 0 none", "set turn 1 mouse-delta:X", "listen turn 1", "+W", "apply swap")]
    [InlineData("game: turn mouse-wheel:Y or key:T; tilt mouse-wheel:X or key:W", "turn 0 mouse-wheel:Y, turn 1 key:W, tilt 0 mouse-wheel:X, tilt 1 mouse-delta:X", "set turn 1 mouse-delta:X", "listen turn 1", "+W", "apply swap")]

    // It takes the control although the player has left another part of it without one: the map's own binding decides.
    [InlineData("game: jump key:Space; move axis2d=key:W,key:S,key:A,key:D", "jump 0 key:W, move 0 Up key:Space, move 0 Down key:S, move 0 Left none, move 0 Right key:D", "set move 0 Left none", "listen jump", "+W", "apply swap")]

    // The slot had the same control: the first conflict keeps it, and isn't a change of the player's, unlike the others.
    [InlineData("game: jump key:W; run key:W; walk key:W", "jump 0 key:W, run 0 key:W, walk 0 none", "listen jump", "+W", "apply swap")]
    [InlineData("game: jump key:W; run key:W; walk key:W", "jump 0 key:W, run 0 key:B, walk 0 none", "listen jump", "+W", "apply swap", "map game: jump key:A; run key:B; walk key:C")]

    // Unbinding takes it from the first one all the same.
    [InlineData("game: jump key:W; run key:W", "jump 0 key:W, run 0 none", "listen jump", "+W", "apply unbind")]

    // Between two parts of one composite.
    [InlineData("game: move axis2d=key:W,key:S,key:A,key:D", "move 0 Up key:S, move 0 Down key:W, move 0 Left key:A, move 0 Right key:D", "listen move 0 Up", "+S", "apply swap")]

    // What has changed since the press counts: the slot's control, one conflict less and one more.
    [InlineData(One, "jump 0 key:W, run 0 key:J, walk 0 key:R, ok 0 key:W", "listen jump", "+W", "set jump 0 key:J", "apply swap")]
    [InlineData(One, "jump 0 key:W, run 0 key:L, walk 0 none, ok 0 key:W", "listen jump", "+W", "set run 0 key:L", "set walk 0 key:W", "apply unbind")]
    [InlineData(One, "jump 0 key:W, run 0 key:L, walk 0 key:Space, ok 0 key:W", "listen jump", "+W", "set run 0 key:L", "set walk 0 key:W", "apply swap")]

    // The added binding has gone away since, and the one before it too.
    [InlineData(One, "jump 0 key:Space, jump 1 none, jump 2 key:W, run 0 none, walk 0 key:R, ok 0 key:W", "set jump 1 key:J", "set jump 2 key:K", "listen jump 2", "+W", "reset jump 2", "reset jump 1", "apply swap")]

    // A binding below the last added one that nobody has set. The one behind it keeps its index.
    [InlineData(One, "jump 0 key:Space, jump 1 key:W, jump 2 key:K, run 0 none, walk 0 key:R, ok 0 key:W", "set jump 1 key:J", "set jump 2 key:K", "reset jump 1", "listen jump 1", "+W", "apply swap")]
    public void Resolutions(string contexts, string slots, params string[] calls)
    {
        ButtonRig rig = new(Parse(contexts));

        Array.ForEach(calls, rig.Call);

        Assert.Equal(slots, SlotsOf(rig.Service.Bindings));
    }

    [Fact]
    public void Apply_LastBindingOfAll_IsAddedAgain()
    {
        // All that were added are gone, so 14 that nobody has set come before it.
        ButtonRig rig = new(Parse("game: jump key:Space"));
        for (int i = 1; i < 15; i++)
        {
            rig.Call($"set jump {i} key:J");
        }

        foreach (string call in (string[])["listen jump 15", "+W -W", "reset", "apply keep"])
        {
            rig.Call(call);
        }

        Assert.Equal(["jump 0 key:Space", .. Enumerable.Range(1, 14).Select(i => $"jump {i} none"), "jump 15 key:W"], SlotsOf(rig.Service.Bindings).Split(", "));
        rig.AssertFrames("jump", "+W", "held +1");
    }

    // A resolution that isn't defined counts before the state, to which the calls lead.
    [Theory]
    [InlineData(RebindState.Listening, "listen jump")]
    [InlineData(RebindState.Completed, "listen jump", "+W")]
    [InlineData(RebindState.Cancelled, "listen jump", "+W", "cancel")]
    [InlineData(RebindState.Applied, "listen jump", "+W", "apply swap")]
    public void Apply_Misuse_ChangesNothing(RebindState state, params string[] calls)
    {
        ButtonRig rig = new(Parse(One));
        Array.ForEach(calls, rig.Call);
        RebindOperation operation = rig.Rebind!;
        InputMapDefinition bindings = rig.Service.Bindings;
        (InputControl control, IReadOnlyList<BindingSlot> conflicts) = (operation.Control, operation.Conflicts);

        foreach (int undefined in (int[])[3, 255])
        {
            Assert.Equal("resolution", Assert.Throws<ArgumentOutOfRangeException>(() => operation.Apply((RebindResolution)undefined)).ParamName);
        }

        foreach (RebindResolution resolution in Enum.GetValues<RebindResolution>().Where(_ => state != RebindState.Completed))
        {
            Assert.Contains($" is {state}", Assert.Throws<InvalidOperationException>(() => operation.Apply(resolution)).Message, StringComparison.Ordinal);
        }

        Assert.Equal((state, control), (operation.State, operation.Control));
        Assert.Same(conflicts, operation.Conflicts);
        Assert.Same(bindings, rig.Service.Bindings);
    }

    [Fact]
    public void Apply_PastTheLimit_ChangesNothing()
    {
        // One more slot can change, and only keeping the conflict needs no second one.
        ButtonRig rig = AlmostAtTheLimit("jump key:Space; run key:M");
        rig.Call("listen jump");
        rig.Call("+M -M");
        RebindOperation operation = rig.Rebind!;
        InputMapDefinition bindings = rig.Service.Bindings;
        IReadOnlyList<BindingSlot> conflicts = operation.Conflicts;

        foreach (RebindResolution resolution in (RebindResolution[])[RebindResolution.UnbindConflicts, RebindResolution.Swap])
        {
            Assert.Contains("4,096", Assert.Throws<InvalidOperationException>(() => operation.Apply(resolution)).Message, StringComparison.Ordinal);
            Assert.Equal((RebindState.Completed, "key:M"), (operation.State, operation.Control.ToString()));
            Assert.Same(conflicts, operation.Conflicts);
            Assert.Same(bindings, rig.Service.Bindings);
        }

        operation.Apply(RebindResolution.KeepConflicts);
        Assert.Equal(RebindState.Applied, operation.State);

        // Now none can. The slot is changed already, and the first conflict keeps the control that both have.
        rig.Call("listen jump");
        rig.Call("+M -M");
        rig.Call("apply swap");
        Assert.EndsWith("jump 0 key:M, run 0 key:M", SlotsOf(rig.Service.Bindings), StringComparison.Ordinal);
    }

    [Fact]
    public void Applied_IsFinal()
    {
        ButtonRig rig = new(Parse(One));
        rig.Call("listen jump");
        rig.Call("+W -W");
        rig.Call("apply swap");
        RebindOperation operation = rig.Rebind!;
        AssertIsApplied();

        operation.Cancel();
        AssertIsApplied();
        rig.Service.SetMap(rig.Service.Map);
        AssertIsApplied();
        rig.Call("listen walk");
        AssertIsApplied();

        // Nor does it end the next one.
        operation.Cancel();
        AssertIsApplied();
        Assert.Equal(RebindState.Listening, rig.Rebind!.State);

        void AssertIsApplied()
        {
            Assert.Equal((RebindState.Applied, "key:W"), (operation.State, operation.Control.ToString()));
            Assert.Equal([RebindTests.Slot(rig.Service, "run 0")], operation.Conflicts);
        }
    }

    // A binding, what starts the rebind, a press that it ignores or takes, and the state after that. Another key completes it.
    [Theory]
    [InlineData("save key:Lctrl key:S", "listen save", "+Lctrl/x", RebindState.Listening)]
    [InlineData("save key:Lctrl key:S", "listen-keycode save", "+Lctrl/x", RebindState.Listening)]
    [InlineData("save keycode:x key:S", "listen save", "+Lctrl/x", RebindState.Listening)]
    [InlineData("save keycode:x key:S", "listen-keycode save", "+Lctrl/x", RebindState.Listening)]
    [InlineData("save mouse:Right key:S", "listen save", "+mouse:Right", RebindState.Listening)]
    [InlineData("save mouse:Right key:S", "listen-keycode save", "+mouse:Right", RebindState.Listening)]
    [InlineData("save mouse-wheel:Y+ key:S", "listen save", "wheel=0,1", RebindState.Listening)]
    [InlineData("save key:Lctrl key:Lshift key:S", "listen save", "+Lshift", RebindState.Listening)]
    [InlineData("save key:Lctrl axis1d=key:A,key:D", "listen save 0 Positive", "+Lctrl", RebindState.Listening)]
    [InlineData("save key:S or key:Lctrl key:K", "listen save 1", "+Lctrl", RebindState.Listening)]

    // One that cancels does so. That of another binding is a key like any other.
    [InlineData("save key:Escape key:S", "listen save", "+Escape", RebindState.Cancelled)]
    [InlineData("save key:S or key:Lctrl key:K", "listen save", "+Lctrl", RebindState.Completed)]
    [InlineData("save key:Lctrl key:S", "listen save 1", "+Lctrl", RebindState.Completed)]
    [InlineData("save key:Lctrl key:S or key:J", "listen save 1", "+Lctrl", RebindState.Completed)]
    [InlineData("save key:S; load key:Lctrl key:L", "listen save", "+Lctrl", RebindState.Completed)]
    public void OwnModifier_IsIgnored(string binding, string listen, string press, RebindState state)
    {
        ButtonRig rig = new(Parse($"game: {binding}"));
        rig.Call(listen);

        rig.Call(press);
        Assert.Equal(state, rig.Rebind!.State);

        rig.Call("+K/k");
        string key = listen.StartsWith("listen-", StringComparison.Ordinal) ? "keycode:k" : "key:K";
        string control = state == RebindState.Listening ? key : state == RebindState.Completed ? "key:Lctrl" : "none";
        Assert.Equal(control, rig.Rebind.Control.ToString());
    }

    // Every slot and its control, in the order of the map.
    private static string SlotsOf(InputMapDefinition bindings) =>
        string.Join(", ", ActionTable.ActionsOf(bindings).SelectMany(action => action.Bindings.Index().SelectMany(binding =>
            binding.Item.Composite == CompositeKind.None
                ? (string[])[$"{action.Name} {binding.Index} {binding.Item.Control}"]
                : binding.Item.Parts.Select(part => $"{action.Name} {binding.Index} {part.Part} {part.Control}"))));

    // 64 slots to an action, 4,096 in all, and those of the actions that are given. All but the last of the 4,096 are changed.
    private static ButtonRig AlmostAtTheLimit(string actions)
    {
        string composite = string.Join(" or ", Enumerable.Repeat("axis2d=key:W,key:S,key:A,key:D", 16));
        ButtonRig rig = new(Parse($"game: {string.Join("; ", Enumerable.Range(0, 64).Select(i => $"a{i} {composite}"))}; {actions}"));
        CompositePart[] parts = [CompositePart.Up, CompositePart.Down, CompositePart.Left, CompositePart.Right];
        BindingOverride[] changes =
        [
            .. Enumerable.Range(0, 4095).Select(i => new BindingOverride($"a{i / 64}", i / 4 % 16, parts[i % 4], InputControl.ForKey(Scancode.J))),
        ];
        rig.Service.UseOverrides(changes);
        return rig;
    }
}
