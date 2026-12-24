using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// What a rebind takes, and what it makes of the other slots with its control.
public sealed partial class RebindApplyTests
{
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

    // The list stays as it is: one went away, and one came.
    [InlineData("game: jump key:Space; run key:W; walk key:R", "run 0", "listen jump", "+W", "set run 0 key:L", "set walk 0 key:W")]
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
}
