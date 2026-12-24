using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class RebindApplyTests
{
    // "full" has the 16 bindings an action can have, "pair" two with a modifier in the second.
    private const string Actions = "game: jump key:Space; full " + Sixteen + "; pair key:Q or key:Lctrl key:S; steer axis1d=key:A,key:D;"
        + "move axis2d=key:Up,key:Down,key:Left,key:Right; look key:Lalt vector2=mouse-delta:X,mouse-delta:Y;"
        + "point vector2=mouse-position:X,mouse-position:Y; throttle mouse-wheel:Y";

    internal const string Sixteen = "key:F1 or key:F2 or key:F3 or key:F4 or key:F5 or key:F6 or key:F7 or key:F8 or key:F9 or key:F10"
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

    // What the player pressed, applied: in a simple slot, in a part and in an added binding.
    [InlineData("jump key:Space", "jump", "listen jump", "idle", "+W -W", "idle", "apply keep", "idle", "+Space", "idle", "+W", "held +1")]
    [InlineData("jump key:Space", "jump", "listen-keycode jump", "idle", "+W/w -W/w", "idle", "apply keep", "idle", "+Space", "idle", "+E/w", "held +1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "listen move 0 Up", "0 0", "+J -J", "0 0", "apply keep", "0 0", "+W", "0 0", "+J", "0 -1")]
    [InlineData("jump key:Space", "jump", "listen jump 1", "idle", "+W -W", "idle", "apply keep", "idle", "+W", "held +1", "-W +Space", "held +1 -")]
    [InlineData("jump key:Space; save key:Lctrl key:W", "jump", "listen jump", "idle", "+W -W", "idle", "apply keep", "idle", "+Lctrl +W", "held +1")]

    // Without a control, and with one again.
    [InlineData("jump key:Space or key:Up", "jump", "set jump 0 none", "idle", "+Space", "idle", "+Up", "held +1", "-Up", "idle -", "", "idle", "set jump 0 key:W", "idle", "+W", "held +1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up none", "0 0", "+W", "0 0", "+S", "0 1")]
    [InlineData("jump key:Space", "jump", "set jump 1 none", "idle", "+Space -Space", "idle +1 -", "", "idle", "set jump 2 key:W", "idle", "+W", "held +1")]
    [InlineData("~jump key:Space", "jump", "set jump 0 none", "idle", "+Space ~Space", "idle")]
    public void NewControl_DrivesTheAction(string map, string action, params string[] callsAndReads) =>
        new ButtonRig(Parse($"game: {map}")).AssertFrames(action, callsAndReads);

    // Contexts with their actions, an action, then calls with what it reads after each.
    [Theory]

    // The old control is held, the new one is, or both are.
    [InlineData("game: jump key:Space", "jump", "+Space", "held +1", "set jump 0 key:W", "held +1", "", "idle -", "-Space +Space", "idle", "+W", "held +1")]
    [InlineData("game: jump key:Space", "jump", "+Space", "held +1", "set jump 0 none", "held +1", "", "idle -")]
    [InlineData("game: ~jump key:Space", "jump", "+W", "idle", "set jump 0 key:W", "idle", "~W", "idle", "-W", "idle", "+W ~W", "held +2")]
    [InlineData("game: jump key:Space", "jump", "+mouse:Left", "idle", "set jump 0 mouse:Left", "idle", "", "idle", "-mouse:Left +mouse:Left", "held +1")]
    [InlineData("game: jump key:Space", "jump", "+Space +W", "held +1", "set jump 0 key:W", "held +1", "", "idle -", "-W", "idle", "+W", "held +1")]
    [InlineData("game: jump key:Space", "jump", "+W", "idle", "set jump 1 key:W", "idle", "", "idle", "+Space", "held +1", "-Space", "idle -")]

    // Another binding holds the action, so there is no edge.
    [InlineData("game: jump key:Space or key:Up", "jump", "+Space +Up", "held +1", "set jump 0 key:W", "held +1", "", "held", "-Up", "idle -")]

    // Another action goes on with the control that the slot ignores, and with everything else.
    [InlineData("game: jump key:Space; run key:W", "run", "+W", "held +1", "set jump 0 key:W", "held +1", "", "held", "-W", "idle -")]
    [InlineData("game: jump key:Space; run key:W", "jump", "+W", "idle", "set jump 0 key:W", "idle", "", "idle", "-W +W", "held +1")]
    [InlineData("game: jump key:Space; run key:R", "run", "+R", "held +1", "set jump 0 key:W", "held +1", "", "held", "~R", "held", "-R", "idle -")]
    [InlineData("game: jump key:Space; run key:W", "jump", "+W", "idle", "set jump 0 key:W", "idle", "set run 0 key:L", "idle", "", "idle", "-W +W", "held +1")]

    // The control that the slot has already. There and back again is two changes.
    [InlineData("game: jump key:Space", "jump", "+Space", "held +1", "set jump 0 key:Space", "held +1", "", "held", "-Space", "idle -")]
    [InlineData("game: jump key:Space", "jump", "+Space", "held +1", "set jump 0 key:W", "held +1", "set jump 0 key:Space", "held +1", "", "idle -", "-Space +Space", "held +1")]

    // Two keys with the keycode: the slot reads the press after the change, and that key's repeats, as long as it is held.
    [InlineData("game: ~jump key:Space", "jump", "+W/w", "idle", "set jump 0 keycode:w", "idle", "+E/w", "held +1", "~W/w", "held", "~E/w", "held +1", "-E/w", "idle -", "-W/w +W/w", "held +1")]
    [InlineData("game: ~jump key:Space; run keycode:w", "jump", "+W/w", "idle", "set jump 0 keycode:w", "idle", "+E/w", "held +1", "~W/w", "held", "~E/w", "held +1", "-E/w", "idle -", "-W/w +W/w", "held +1")]
    [InlineData("game: jump key:Space; run keycode:w", "jump", "+W/w", "idle", "set jump 0 keycode:w", "idle", "+E/w", "held +1", "-W/w", "held", "-E/w", "idle -")]
    [InlineData("game: jump key:Space; run keycode:w", "run", "+W/w", "held +1", "set jump 0 keycode:w", "held +1", "+E/w", "held", "-E/w", "held", "-W/w", "idle -")]

    // The newest press that is still held counts, whichever key it is: of two at another slot's change, and of two that are left
    // of three.
    [InlineData("game: jump key:Space; run key:R", "jump", "+W/w", "idle", "set jump 0 keycode:w", "idle", "+E/w", "held +1", "set run 0 key:L", "held +1", "", "held", "-E/w", "idle -")]
    [InlineData("game: jump key:Space", "jump", "+W/w", "idle", "set jump 0 keycode:w", "idle", "+E/w", "held +1", "+R/w", "held", "-R/w", "held", "-E/w", "idle -")]

    // Modifiers and the other parts go on.
    [InlineData("game: save key:Lctrl key:S", "save", "+Lctrl", "idle", "set save 0 key:K", "idle", "+K", "held +1")]
    [InlineData("game: steer axis1d=key:A,key:D", "steer", "+D +J", "1", "set steer 0 Negative key:J", "1", "", "1", "-J +J", "0")]
    [InlineData("game: move axis2d=key:W,key:S,key:A,key:D", "move", "+D +J", "1 0", "set move 0 Up key:J", "1 0", "", "1 0", "-J +J", "1 -1", "set move 0 Left key:K", "1 -1", "", "1 -1")]

    // A part of a notch, and a key that a rebase or an ended rebind has masked.
    [InlineData("game: jump mouse-wheel:Y+; run key:R", "jump", "wheel=0,0.5", "idle", "set run 0 key:L", "idle", "wheel=0,0.5", "idle +1 -")]
    [InlineData("game: jump key:Space", "jump", "+W", "idle", "rebase", "idle", "set jump 0 key:W", "idle", "~W", "idle", "-W +W", "held +1")]
    [InlineData("game: jump key:Space; run key:R", "jump", "listen jump", "idle", "+W", "idle", "set jump 0 key:W", "idle", "", "idle", "-W +W", "held +1")]

    // The key that the player pressed is still down when it is applied, or down again: in the slot, and in a conflict that keeps it.
    [InlineData("game: ~jump key:Space; run key:W", "jump", "listen jump", "idle", "+W", "idle", "apply keep", "idle", "~W", "idle", "-W", "idle", "+W", "held +1")]
    [InlineData("game: jump key:Space; run key:W", "run", "listen jump", "idle", "+W", "idle", "apply keep", "idle", "", "idle", "-W +W", "held +1")]
    [InlineData("game: jump key:Space; run key:W", "jump", "listen jump", "idle", "+W -W +W", "idle", "apply keep", "idle", "", "idle", "-W +W", "held +1")]
    [InlineData("game: jump key:Space; run key:W", "run", "listen jump", "idle", "+W -W +W", "held +1", "apply keep", "held +1", "", "held", "-W", "idle -")]

    // A conflict that loses the control, or gets the slot's, and an action with neither.
    [InlineData("game: jump key:Space; run key:W", "run", "listen jump", "idle", "+W -W +W", "held +1", "apply unbind", "held +1", "", "idle -", "-W +W", "idle")]
    [InlineData("game: jump key:Space; run key:W", "run", "listen jump", "idle", "+W -W +Space", "idle", "apply swap", "idle", "", "idle", "-Space +Space", "held +1")]
    [InlineData("game: jump key:Space; run key:W", "jump", "listen jump", "idle", "+W -W +Space", "held +1", "apply swap", "held +1", "", "idle -", "+W", "held +1")]
    [InlineData("game: jump key:Space; run key:W; walk key:R", "walk", "listen jump", "idle", "+W +R", "held +1", "apply swap", "held +1", "", "held", "-R", "idle -")]

    // The menu gives a held key back to the game, or takes it.
    [InlineData("game: jump key:Space | menu: ok key:Space", "ok", "push menu", "idle", "+Space", "held +1", "set ok 0 key:Return", "held +1", "", "idle -")]
    [InlineData("game: jump key:Space | menu: ok key:Space", "jump", "push menu", "idle", "+Space", "idle", "set ok 0 key:Return", "idle", "", "idle", "-Space +Space", "held +1")]
    [InlineData("game: jump key:Space | menu: ok key:Return", "jump", "push menu", "idle", "+Space", "held +1", "set ok 0 key:Space", "held +1", "", "idle -", "-Space +Space", "idle")]
    [InlineData("game: jump key:Space | menu: ok key:W; no key:N", "ok", "+W", "idle", "push menu", "idle", "set no 0 key:M", "idle", "", "idle", "-W +W", "held +1")]
    [InlineData("game: jump key:Space | menu: ok keycode:w; no key:N", "ok", "+W/w", "idle", "push menu", "idle", "set no 0 key:M", "idle", "+E/w", "held +1", "-E/w", "idle -")]

    // What an action passes through stays with the game, and what a modal or a text context takes doesn't go back to it.
    [InlineData("game: jump key:Space | menu: ^ok key:Return", "jump", "push menu", "idle", "set ok 0 key:Space", "idle", "+Space", "held +1")]
    [InlineData("game: jump key:Space | menu modal: ok key:Space", "jump", "push menu", "idle", "set ok 0 key:Return", "idle", "+Space", "idle")]
    [InlineData("game: jump key:Space | menu text: ok key:Space", "jump", "push menu", "idle", "set ok 0 key:Return", "idle", "+Space", "idle")]
    public void HeldControls_StartOver(string contexts, string action, params string[] callsAndReads) =>
        new ButtonRig(Parse(contexts)).AssertFrames(action, callsAndReads);

    // What a fixed step reads after a change: what no step has had yet, and the axes with the new control.
    [Theory]
    [InlineData("jump", "+Space -Space", "idle +1 - | idle", "set jump 0 key:W", "idle +1 - | idle", "step", "idle +1 - | idle +1 -")]
    [InlineData("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1", "set jump 0 key:W", "held +1 | held +1", "step", "held +1 | held", "", "idle - | held", "step", "idle - | idle -")]
    [InlineData("turn", "move=2,0 wheel=0,3", "3 | 0", "set turn 0 mouse-delta:X", "3 | 0", "step", "3 | 2", "step", "3 | 0", "", "0 | 0")]
    [InlineData("turn", "move=2,0 wheel=0,3", "3 | 0", "set jump 0 key:W", "3 | 0", "step", "3 | 3")]
    [InlineData("pan", "move=3,4", "30 | 0", "set jump 0 key:W", "30 | 0", "step", "30 | 30", "set pan 0 mouse-position:Y", "30 | 30", "step", "30 | 40", "", "40 | 40")]
    public void FixedSteps_GetWhatNoneHasHad(string action, params string[] callsAndReads) =>
        new ButtonRig(Parse("game: jump key:Space; turn mouse-wheel:Y; pan mouse-position:X")).AssertBothViews(action, callsAndReads);

    [Fact]
    public void SetBinding_DuringARebind_LeavesTheOperation()
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"));
        rig.Call("listen jump");
        rig.Call("set run 0 key:L");
        Assert.Equal(RebindState.Listening, rig.Rebind!.State);
        rig.AssertFrames("run", "+L", "idle", "", "idle");

        rig.Call("set run 1 key:M");

        Assert.Equal((RebindState.Completed, InputControl.ForKey(Scancode.L)), (rig.Rebind.State, rig.Rebind.Control));
        rig.AssertFrames("run", "", "idle", "-L +L", "held +1");
    }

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
        if (parameter == "slot")
        {
            ArgumentException reset = Assert.Throws<ArgumentException>(() => service.ResetBinding(target));
            Assert.Equal((e.ParamName, e.Message), (reset.ParamName, reset.Message));
        }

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
        ButtonRig rig = AlmostAtTheLimit("jump key:Space");
        rig.Call("set a63 15 Right key:K");
        InputMapDefinition bindings = rig.Service.Bindings;

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Call("set jump 0 key:W"));

        Assert.Contains("4,096", e.Message, StringComparison.Ordinal);
        Assert.Same(bindings, rig.Service.Bindings);
        rig.AssertFrames("jump", "+W", "idle", "+Space", "held +1");

        // A slot that has been changed can still change.
        rig.Call("set a63 15 Right key:L");
        rig.AssertFrames("a63", "+K", "0 0", "+L", "1 0");

        // One that is reset makes room for another.
        rig.Call("reset a63 15 Right");
        rig.Call("set jump 0 key:W");
        rig.AssertFrames("jump", "", "idle -", "-W +W", "held +1");
    }

    [Fact]
    public void Map_StaysAsItIs()
    {
        InputMap map = Parse("game: jump key:Space");
        byte[] json = map.ToJson();
        ButtonRig rig = new(map);
        rig.Call("set jump 0 key:W");
        rig.Call("set jump 1 key:J");

        Assert.Same(map, rig.Service.Map);
        Assert.Equal(json, map.ToJson());

        rig.Service.SetMap(map);

        Assert.Same(map, rig.Service.Map);
        Assert.Equal(json, map.ToJson());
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
        AssertRefused("throttle 1", "Slot names a binding of action 'throttle' of kind Axis1D that the map doesn't have");
        AssertRefused("throttle 2", "Slot names a binding of action 'throttle' of kind Axis1D that the map doesn't have");
        AssertRefused("throttle 3", "Slot names binding 3, expected 0 to 0 for action 'throttle'");

        void AssertRefused(string slot, string message) => Assert.Contains(
            message,
            Assert.Throws<ArgumentException>(() => service.StartRebind(new() { Slot = RebindTests.Slot(service, slot) })).Message,
            StringComparison.Ordinal);
    }

    // Changes, resets, a menu that opens and closes, and few controls, so that slots share them; W and E both have the keycode w. The
    // model keeps times and no flags: a slot reads the presses that are later than its last change and than the moment its
    // context got to see the control. A modifier has no change of its own.
    [Fact]
    public void RandomChanges_UnderHeldControls_MatchModel()
    {
        string[] controls = ["key:W", "key:E", "keycode:w", "mouse:Left", "none"];
        string[] events = ["+W/w", "-W/w", "+E/w", "-E/w", "+mouse:Left", "-mouse:Left"];
        (string Name, string Context, string Modifier)[] slots =
            [("jump 0", "game", ""), ("jump 1", "game", ""), ("run 0", "game", ""), ("save 0", "game", "key:E"), ("ok 0", "menu", ""), ("ok 1", "menu", "")];
        string[] defaults = ["key:W", "mouse:Left", "keycode:w", "mouse:Left", "key:W", "keycode:w"];
        string[] actions = ["jump", "run", "save", "ok"];
        var genCall = Gen.Select(Gen.Int[0, 7], Gen.Int[0, slots.Length - 1], Gen.Int[0, controls.Length - 1]);
        (int ignoredByOne, int released) = (0, 0);

        Gen.Select(genCall, Gen.Int[0, events.Length - 1].Array[0, 4]).Array[1, 15].Sample(frames =>
        {
            ButtonRig rig = new(Parse("game: jump key:W or mouse:Left; run keycode:w; save key:E mouse:Left | menu: ok key:W or keycode:w"));
            string[] bound = [.. defaults];
            int[] changed = new int[slots.Length];
            Dictionary<string, (int Time, string[] Controls)> held = [];
            Dictionary<(string Context, string Control), int> shown = [];
            Dictionary<string, (bool IsPressed, int Presses, bool WasReleased)> reads = actions.ToDictionary(action => action, _ => (false, 0, false));
            bool isMenuOpen = false;
            int now = 0;
            Show();
            foreach (((int kind, int slot, int control), int[] batch) in frames)
            {
                now++;
                if (kind is < 4 or 5)
                {
                    string next = kind == 5 ? defaults[slot] : controls[control] == slots[slot].Modifier ? "none" : controls[control];
                    rig.Call(kind == 5 ? $"reset {slots[slot].Name}" : $"set {slots[slot].Name} {next}");
                    changed[slot] = next == bound[slot] ? changed[slot] : now;
                    bound[slot] = next;
                }
                else if (kind == 4)
                {
                    rig.Call(isMenuOpen ? "pop menu" : "push menu");
                    isMenuOpen = !isMenuOpen;
                }

                Show();
                rig.Frame(string.Join(' ', batch.Select(e => events[e])));
                foreach (string action in actions)
                {
                    reads[action] = (reads[action].IsPressed, 0, false);
                }

                Evaluate();
                foreach (string e in batch.Select(e => events[e]))
                {
                    now++;
                    _ = e[0] == '-' ? held.Remove(e[1..]) : held.TryAdd(e[1..], (now, e[1] == 'm' ? [e[1..]] : [$"key:{e[1]}", "keycode:w"]));
                    Evaluate();
                }

                Assert.Equal(actions.Select(a => Text(reads[a].IsPressed, reads[a].Presses, reads[a].IsPressed ? 1 : 0, reads[a].WasReleased)), actions.Select(a => rig[a]));
            }

            void Show()
            {
                foreach (string control in controls[..^1])
                {
                    bool isTaken = isMenuOpen && slots.Index().Any(slot => slot.Item.Context == "menu" && bound[slot.Index] == control);
                    foreach ((string context, bool isSeen) in (ReadOnlySpan<(string, bool)>)[("menu", isMenuOpen), ("game", !isTaken)])
                    {
                        _ = isSeen ? shown.TryAdd((context, control), now) : shown.Remove((context, control));
                    }
                }
            }

            bool Reads(string context, string control, int since) =>
                shown.TryGetValue((context, control), out int time) && held.Values.Any(p => p.Controls.Contains(control) && p.Time > Math.Max(time, since));

            void Evaluate()
            {
                foreach (string action in actions)
                {
                    int[] own = [.. Enumerable.Range(0, slots.Length).Where(i => slots[i].Name.StartsWith(action, StringComparison.Ordinal))];
                    bool isPressed = own.Any(i =>
                        (slots[i].Modifier == "" || Reads(slots[i].Context, slots[i].Modifier, 0)) && Reads(slots[i].Context, bound[i], changed[i]));
                    (bool wasPressed, int presses, bool wasReleased) = reads[action];
                    reads[action] = (isPressed, presses + (isPressed && !wasPressed ? 1 : 0), wasReleased || (wasPressed && !isPressed));
                    released += wasPressed && !isPressed ? 1 : 0;
                    ignoredByOne += own.Any(i => !Reads(slots[i].Context, bound[i], changed[i]) && Reads(slots[i].Context, bound[i], 0)) ? 1 : 0;
                }
            }
        }, iter: 2000, threads: 1);

        Assert.True(ignoredByOne > 500 && released > 500, $"{ignoredByOne} presses ignored by a changed slot, {released} releases");
    }
}
