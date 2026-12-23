using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class RebindApplyTests
{
    // "full" has the 16 bindings an action can have, "pair" two with a modifier in the second.
    private const string Actions = "game: jump key:Space; full " + Sixteen + "; pair key:Q or key:Lctrl key:S; steer axis1d=key:A,key:D;"
        + "move axis2d=key:Up,key:Down,key:Left,key:Right; look key:Lalt vector2=mouse-delta:X,mouse-delta:Y;"
        + "point vector2=mouse-position:X,mouse-position:Y; throttle mouse-wheel:Y";

    private const string Sixteen = "key:F1 or key:F2 or key:F3 or key:F4 or key:F5 or key:F6 or key:F7 or key:F8 or key:F9 or key:F10"
        + " or key:F11 or key:F12 or key:B or key:C or key:E or key:F";

    // A map, an action, then calls with what the action reads after each.
    [Theory]
    [InlineData("jump key:Space", "jump", "set jump 0 key:W", "idle", "+Space", "idle", "+W", "held +1", "-W", "idle -")]
    [InlineData("jump key:Space", "jump", "set jump 0 keycode:w", "idle", "+W", "idle", "-W", "idle", "+E/w", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 0 mouse:Right", "idle", "+Space", "idle", "+mouse:Right", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 0 mouse-wheel:Y-", "idle", "+Space", "idle", "wheel=0,-2", "idle +2 -")]
    [InlineData("jump mouse-wheel:Y-", "jump", "set jump 0 key:W", "idle", "wheel=0,-2", "idle", "+W", "held +1")]
    [InlineData("jump key:Space or key:Up", "jump", "set jump 1 key:W", "idle", "+Up", "idle", "+W", "held +1", "-W +Space", "held +1 -")]

    // The parts of composites.
    [InlineData("steer axis1d=key:A,key:D", "steer", "set steer 0 Negative key:J", "0", "+A", "0", "+J", "-1", "+D", "0")]
    [InlineData("steer axis1d=key:A,key:D", "steer", "set steer 0 Positive key:J", "0", "+D", "0", "+J", "1", "+A", "0")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up key:J", "0 0", "+W", "0 0", "+J", "0 -1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Down key:J", "0 0", "+S", "0 0", "+J", "0 1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Left key:J", "0 0", "+A", "0 0", "+J", "-1 0")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Right key:J", "0 0", "+D", "0 0", "+J", "1 0")]
    [InlineData("look vector2=mouse-delta:X,mouse-delta:Y", "look", "set look 0 X mouse-wheel:X", "0 0", "move=3,4", "0 4", "wheel=2,0", "2 0")]
    [InlineData("look vector2=mouse-delta:X,mouse-delta:Y", "look", "set look 0 Y mouse-delta:X", "0 0", "move=3,4", "3 3")]
    [InlineData("throttle mouse-wheel:Y", "throttle", "set throttle 0 mouse-delta:X", "0", "wheel=0,2", "0", "move=3,4", "3")]
    [InlineData("throttle mouse-wheel:Y", "throttle", "set throttle 0 key:W", "0", "wheel=0,2", "0", "+W", "1")]
    [InlineData("throttle mouse-wheel:Y", "throttle", "set throttle 0 mouse-position:X", "0", "move=3,4", "30", "", "30")]

    // An added binding, beside those of the map, and one after it.
    [InlineData("jump key:Space", "jump", "set jump 1 key:W", "idle", "+W", "held +1", "-W +Space", "held +1 -", "-Space", "idle -", "", "idle", "set jump 2 key:J", "idle", "+J", "held +1")]
    [InlineData("throttle mouse-wheel:Y", "throttle", "set throttle 1 key:W", "0", "+W", "1", "wheel=0,2", "2")]

    // A binding keeps its modifiers and its processors.
    [InlineData("save key:Lctrl key:S", "save", "set save 0 key:K", "idle", "+K", "idle", "-K +Lctrl", "idle", "+K", "held +1")]
    [InlineData("steer axis1d=key:A,key:D scale=0.5,1", "steer", "set steer 0 Positive key:J", "0", "+J", "0.5")]

    // Without a control, and with one again.
    [InlineData("jump key:Space or key:Up", "jump", "set jump 0 none", "idle", "+Space", "idle", "+Up", "held +1", "-Up", "idle -", "", "idle", "set jump 0 key:W", "idle", "+W", "held +1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up none", "0 0", "+W", "0 0", "+S", "0 1")]
    [InlineData("jump key:Space", "jump", "set jump 1 none", "idle", "+Space -Space", "idle +1 -", "", "idle", "set jump 2 key:W", "idle", "+W", "held +1")]
    [InlineData("~jump key:Space", "jump", "set jump 0 none", "idle", "+Space ~Space", "idle")]
    public void NewControl_DrivesTheAction(string map, string action, params string[] callsAndReads) =>
        new ButtonRig(Parse($"game: {map}")).AssertFrames(action, callsAndReads);

    // A slot, a control, the parameter at fault and what the message says.
    [Theory]
    [InlineData("jump -1", "key:W", "slot", "Slot names binding -1, expected 0 to 1 for action 'jump'.")]
    [InlineData("jump 2", "key:W", "slot", "Slot names binding 2, expected 0 to 1 for action 'jump'.")]
    [InlineData("full 16", "key:W", "slot", "Slot names binding 16, expected 0 to 15 for action 'full'.")]
    [InlineData("move 1", "key:W", "slot", "Slot names binding 1, expected 0 to 0 for action 'move'.")]
    [InlineData("jump 0 Up", "key:W", "slot", "Slot names part Up, expected None for binding 0 of action 'jump'.")]
    [InlineData("jump 1 Up", "key:W", "slot", "Slot names part Up, expected None for binding 1 of action 'jump'.")]
    [InlineData("steer 0", "key:W", "slot", "Slot names part None, expected Negative or Positive for binding 0 of action 'steer'.")]
    [InlineData("steer 0 99", "none", "slot", "Slot names part 99, expected Negative or Positive")]
    [InlineData("default", "key:W", "slot", "The action id is default(ActionId)")]
    [InlineData("foreign", "key:W", "slot", "The action id was given out by another input service")]
    [InlineData("old", "key:W", "slot", "Slot names action 'old', which input map 'map' lacks.")]
    [InlineData("jump 0", "mouse-delta:X", "control", "Binding 0 of action 'jump' can't have 'mouse-delta:X': MouseDelta control, expected a button-like control for a Button action.")]
    [InlineData("jump 1", "mouse-position:Y", "control", "Binding 1 of action 'jump' can't have 'mouse-position:Y'")]
    [InlineData("steer 0 Negative", "mouse-wheel:Y", "control", "expected a button-like control for an Axis1D part.")]
    [InlineData("move 0 Up", "mouse-wheel:Y", "control", "expected a button-like control for an Axis2D part.")]
    [InlineData("look 0 X", "key:W", "control", "Key control, expected a delta or level control for a Vector2 part.")]
    [InlineData("look 0 X", "mouse-position:X", "control", "expected all delta or all level controls.")]
    [InlineData("look 0 Y", "mouse-position:Y", "control", "expected all delta or all level controls.")]
    [InlineData("point 0 Y", "mouse-delta:Y", "control", "expected all delta or all level controls.")]
    [InlineData("pair 1", "key:Lctrl", "control", "Binding 1 of action 'pair' can't have 'key:Lctrl': it is one of the binding's own modifiers.")]

    // The slot is checked before the control.
    [InlineData("jump 2", "mouse-delta:X", "slot", "Slot names binding 2")]
    public void Misuse_ChangesNothing(string slot, string control, string parameter, string message)
    {
        ButtonRig rig = new(Parse("game: old key:O"));
        InputService service = rig.Service;
        ActionId old = service.GetButton("old").Id;
        service.SetMap(Parse(Actions));
        rig.Call("set jump 0 key:J");
        rig.AssertFrames("jump", "+J", "held +1");
        InputMapDefinition bindings = service.Bindings;
        BindingSlot target = slot switch
        {
            "default" => default,
            "foreign" => new(new ButtonRig(Parse(Actions)).Service.GetButton("jump").Id, 0, CompositePart.None),
            "old" => new(old, 0, CompositePart.None),
            _ => RebindTests.Slot(service, slot),
        };
        _ = InputControl.TryParse(control, out InputControl taken);

        ArgumentException e = Assert.Throws<ArgumentException>(() => service.SetBinding(target, taken));

        Assert.Equal(parameter, e.ParamName);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        Assert.Same(bindings, service.Bindings);
        rig.AssertFrames("jump", "", "held", "-J", "idle -", "+J", "held +1");
    }

    // The part of a Vector2 has the sort of control that the map has there, also when the other part has none.
    [Fact]
    public void Vector2Part_OtherPartUnbound_KeepsItsSort()
    {
        ButtonRig rig = new(Parse(Actions));
        rig.Call("set look 0 X none");

        _ = Assert.Throws<ArgumentException>(() => rig.Call("set look 0 Y mouse-position:Y"));

        rig.AssertFrames("look", "+Lalt move=3,4", "0 4", "-Lalt", "0 0");
        rig.Call("set look 0 Y mouse-wheel:Y");
        rig.AssertFrames("look", "+Lalt move=3,4 wheel=0,2", "0 2");
    }

    [Fact]
    public void Overrides_AtMost4096()
    {
        // 64 slots to an action, one more than the limit in all.
        string composite = string.Join(" or ", Enumerable.Repeat("axis2d=key:W,key:S,key:A,key:D", 16));
        InputMap map = Parse($"game: {string.Join("; ", Enumerable.Range(0, 64).Select(i => $"a{i} {composite}"))}; jump key:Space");
        ButtonRig rig = new(map);
        CompositePart[] parts = [CompositePart.Up, CompositePart.Down, CompositePart.Left, CompositePart.Right];
        BindingOverride[] most =
        [
            .. Enumerable.Range(0, 4096).Select(i => new BindingOverride($"a{i / 64}", i / 4 % 16, parts[i % 4], InputControl.ForKey(Scancode.J))),
        ];
        rig.Service.UseOverrides(most[..^1]);
        rig.Call("set a63 15 Right key:K");
        InputMapDefinition bindings = rig.Service.Bindings;

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Call("set jump 0 key:W"));

        Assert.Contains("4,096", e.Message, StringComparison.Ordinal);
        Assert.Same(bindings, rig.Service.Bindings);
        rig.AssertFrames("jump", "+W", "idle", "+Space", "held +1");

        // A slot that has been changed can still change.
        rig.Call("set a63 15 Right key:L");
        rig.AssertFrames("a63", "+K", "0 0", "+L", "1 0");
    }

    [Fact]
    public void Map_StaysAsItIs_AndSetMapForgetsTheChanges()
    {
        InputMap map = Parse("game: jump key:Space");
        byte[] json = map.ToJson();
        ButtonRig rig = new(map);
        rig.Call("set jump 0 key:W");
        rig.Call("set jump 1 key:J");

        Assert.Same(map, rig.Service.Map);
        Assert.Equal(json, map.ToJson());

        rig.Service.SetMap(map);
        rig.AssertFrames("jump", "+W +J", "idle", "+Space", "held +1", "-W -J -Space", "idle -", "", "idle");

        // Nor do they come back with a later change.
        rig.Call("set jump 1 key:R");
        rig.AssertFrames("jump", "+W +J", "idle", "+R", "held +1");
    }

    // What a rebind takes for a new binding goes with the bindings in use, and whether it can listen with the map's control.
    [Fact]
    public void StartRebind_AfterAChange_KnowsTheNewBindings()
    {
        ButtonRig rig = new(Parse(Actions));
        InputService service = rig.Service;
        AssertRefused("jump 2", "Slot names binding 2, expected 0 to 1 for action 'jump'");
        rig.Call("set jump 1 key:W");
        rig.Call("set steer 0 Positive none");
        rig.Call("set throttle 0 key:T");
        rig.Call("set throttle 1 key:U");

        foreach (string slot in (string[])["jump 1", "jump 2", "steer 0 Positive"])
        {
            service.StartRebind(new() { Slot = RebindTests.Slot(service, slot) }).Cancel();
        }

        AssertRefused("jump 3", "Slot names binding 3, expected 0 to 2 for action 'jump'");
        AssertRefused("throttle 0", "Slot holds 'mouse-wheel:Y' in the map");
        AssertRefused("throttle 1", "Slot names a new binding of action 'throttle' of kind Axis1D");
        AssertRefused("throttle 2", "Slot names a new binding of action 'throttle' of kind Axis1D");
        AssertRefused("throttle 3", "Slot names binding 3, expected 0 to 0 for action 'throttle'");

        void AssertRefused(string slot, string message) => Assert.Contains(
            message,
            Assert.Throws<ArgumentException>(() => service.StartRebind(new() { Slot = RebindTests.Slot(service, slot) })).Message,
            StringComparison.Ordinal);
    }
}
