using System;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// What a rebind takes, and what it makes of the other slots with its control.
public sealed partial class RebindApplyTests
{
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
