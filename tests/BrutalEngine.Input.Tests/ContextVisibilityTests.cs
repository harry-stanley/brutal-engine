using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

/// <summary>Which controls a context takes from the ones below it, with maps as text: see <see cref="Parse"/>.</summary>
public sealed partial class ContextVisibilityTests
{
    // Every kind of control.
    private const string Game =
        "game: run key:W; jump keycode:j; confirm key:Return; pause key:Escape; copy keycode:c; aim mouse:Left; "
        + "look mouse-delta:X; zoom mouse-wheel:Y; next mouse-wheel:Y+; point mouse-position:X";
    private const string AllOfIt = "+W/w +J/j +Return +Escape +C/c +mouse:Left move=3,0 wheel=0,1";

    // The contexts, the ones in the stack, an action, and what it reads in both views after each call.
    public static TheoryData<string, string, string, string[]> Changes => new()
    {
        // The key that closes a menu.
        {
            "game: pause key:Escape | menu: close key:Escape", "game menu", "pause",
            ["+Escape", "idle | idle", "pop menu", "idle | idle", "step", "idle | idle", "", "idle | idle", "~Escape", "idle | idle",
                "-Escape", "idle | idle", "+Escape", "held +1 | idle"]
        },

        // A context that leaves the key.
        {
            "game: run key:W | hud: ^ping key:W; map key:M", "game", "run",
            ["+W", "held +1 | idle", "step", "held +1 | held +1", "push hud", "held +1 | held +1", "", "held | held +1", "step", "held | held",
                "pop hud", "held | held", "", "held | held", "step", "held | held", "-W", "idle - | held"]
        },

        // One that takes it, for some frames and only between two of them.
        {
            "game: run key:W | menu: up key:W", "game", "run",
            ["+W", "held +1 | idle", "push menu", "held +1 | idle", "step", "held +1 | held +1", "", "idle - | held +1", "step", "idle - | idle -",
                "", "idle | idle -", "step", "idle | idle", "pop menu", "idle | idle", "", "idle | idle", "-W", "idle | idle", "+W", "held +1 | idle"]
        },
        {
            "game: run key:W | menu: up key:W", "game", "run",
            ["+W", "held +1 | idle", "step", "held +1 | held +1", "push menu", "held +1 | held +1", "pop menu", "held +1 | held +1",
                "step", "held +1 | held", "", "idle - | held", "step", "idle - | idle -", "~W", "idle | idle -", "-W +W", "held +1 | idle -"]
        },
        {
            "game: run key:W | pause modal: resume key:Space", "game", "run",
            ["+W", "held +1 | idle", "push pause", "held +1 | idle", "", "idle - | idle", "pop pause", "idle - | idle", "", "idle | idle",
                "-W +W", "held +1 | idle"]
        },
        {
            "game: open mouse:Left | menu: click mouse:Left", "game", "open",
            ["+mouse:Left", "held +1 | idle", "push menu", "held +1 | idle", "", "idle - | idle", "pop menu", "idle - | idle",
                "", "idle | idle", "-mouse:Left +mouse:Left", "held +1 | idle"]
        },

        // Another control holds the button.
        {
            "game: run key:W or key:Up | menu: up key:W", "game", "run",
            ["+W +Up", "held +1 | idle", "push menu", "held +1 | idle", "", "held | idle", "step", "held | held +1", "-Up", "idle - | held +1",
                "+Up", "held +1 | held +1", "pop menu", "held +1 | held +1", "", "held | held +1", "-Up", "idle - | held +1", "-W +W", "held +1 | held +1"]
        },

        // A part, and a modifier.
        {
            "game: steer axis1d=key:A,key:D | menu: tabs key:D", "game", "steer",
            ["+D", "1 | 0", "push menu", "1 | 0", "step", "1 | 0", "", "0 | 0", "pop menu", "0 | 0", "step", "0 | 0", "", "0 | 0", "-D +D", "1 | 0"]
        },
        {
            "game: save key:Lctrl key:S | menu: sort key:Lctrl", "game", "save",
            ["+Lctrl +S", "held +1 | idle", "push menu", "held +1 | idle", "", "idle - | idle", "pop menu", "idle - | idle",
                "-S +S", "idle | idle", "-Lctrl +Lctrl", "held +1 | idle"]
        },

        // A pop gives the key back to one context at a time.
        {
            "game: a key:X | middle: b key:X | top: c key:X", "game middle top", "b",
            ["+X", "idle | idle", "pop top", "idle | idle", "", "idle | idle", "-X +X", "held +1 | idle", "pop middle", "held +1 | idle", "", "idle - | idle"]
        },
        {
            "game: a key:X | middle: b key:X | top: c key:X", "game middle top", "a",
            ["+X", "idle | idle", "pop top", "idle | idle", "-X +X", "idle | idle", "pop middle", "idle | idle", "", "idle | idle", "-X +X", "held +1 | idle"]
        },
    };

    // All contexts are in the stack. The events of a frame, and what every action reads.
    [Theory]
    [InlineData("game: jump key:Space; run key:W | menu: ok key:Space", "+Space +W", "jump idle, run held +1, ok held +1")]
    [InlineData("game: jump key:Space | menu: ok key:Lctrl key:Space", "+Space", "jump idle, ok idle")]
    [InlineData("game: jump key:Space or key:W | menu: ok key:Space", "+W", "jump held +1, ok idle")]
    [InlineData("game: left key:A; right key:D; up key:W | menu: tabs axis1d=key:A,key:D", "+A +D +W", "left idle, right idle, up held +1, tabs 0")]
    [InlineData(
        "game: turn mouse-delta:X; tilt mouse-delta:Y; aim mouse:Left; fire mouse:Right | menu: look vector2=mouse-delta:X,mouse-delta:Y; click mouse:Left",
        "move=3,4 +mouse:Left +mouse:Right", "turn 0, tilt 0, aim idle, fire held +1, look 3 4, click held +1")]
    [InlineData(
        "game: jump key:Space; run key:W | hud: ^ping key:Space; map key:W", "+Space +W", "jump held +1, run idle, ping held +1, map held +1")]
    [InlineData("game: jump key:Space | hud: ^ping key:Space; mark key:Space", "+Space", "jump idle, ping held +1, mark held +1")]
    [InlineData(
        "game: crouch key:Lctrl; back key:S | menu: sort key:Lctrl key:S", "+Lctrl +S", "crouch held +1, back idle, sort held +1")]
    [InlineData(
        "game: save key:Lctrl key:S; pan key:Lctrl mouse-delta:X; back key:S | menu: close key:Lctrl", "+Lctrl +S move=3,0",
        "save idle, pan 0, back held +1, close held +1")]
    [InlineData("game: a key:X | middle: b key:X | top: c key:Y", "+X", "a idle, b held +1, c idle")]
    [InlineData("game: a key:X | middle: b key:X | top: ^c key:X", "+X", "a idle, b held +1, c held +1")]
    [InlineData("game: a key:X | middle: b key:X | top: c key:X", "+X", "a idle, b idle, c held +1")]
    [InlineData("game: a key:S | middle: b key:Lctrl key:S | top: c key:Lctrl", "+Lctrl +S", "a idle, b idle, c held +1")]
    [InlineData(
        "game: zoom mouse-wheel:Y; in mouse-wheel:Y+; out mouse-wheel:Y- | menu: next mouse-wheel:Y+", "wheel=0,1",
        "zoom 1, in idle, out idle, next idle +1 -")]
    [InlineData(
        "game: zoom mouse-wheel:Y; in mouse-wheel:Y+; out mouse-wheel:Y- | menu: next mouse-wheel:Y+", "wheel=0,-1",
        "zoom -1, in idle, out idle +1 -, next idle")]
    [InlineData("game: zoom mouse-wheel:Y; in mouse-wheel:Y+ | menu: scroll mouse-wheel:Y", "wheel=0,1", "zoom 0, in idle +1 -, scroll 1")]
    public void Consumption_FollowsTheRules(string contexts, string events, string expected) => AssertReads(contexts, events, expected);

    [Theory]
    [InlineData(
        Game + " | chat text: send key:Return; ^close key:Escape; ^mark keycode:c", AllOfIt,
        "run idle, jump idle, confirm idle, pause idle, copy idle, aim held +1, look 3, zoom 1, next idle +1 -, point 30, "
        + "send held +1, close held +1, mark held +1")]
    [InlineData("game: run key:W; jump keycode:j; aim mouse:Left | chat text:", "+W/w +J/j +mouse:Left", "run idle, jump idle, aim held +1")]
    [InlineData("game: drag key:Lctrl mouse:Left; aim mouse:Left | chat text: send key:Return", "+Lctrl +mouse:Left", "drag idle, aim held +1, send idle")]
    [InlineData(
        "game: run key:W | chat text: send key:Return; note key:W | hud: ^ping key:W; menu key:Return", "+W +Return",
        "run idle, send idle, note held +1, ping held +1, menu held +1")]
    public void TextEntry_HidesKeys(string contexts, string events, string expected) => AssertReads(contexts, events, expected);

    [Fact]
    public void BlocksLowerContexts_HidesEverything()
    {
        const string Nothing = "run idle, jump idle, confirm idle, pause idle, copy idle, aim idle, look 0, zoom 0, next idle, point 0";

        AssertReads($"{Game} | pause modal:", AllOfIt, Nothing);
        AssertReads(
            $"{Game} | menu: up key:W; ^turn mouse-delta:X | pause modal: ^resume key:W; ^cursor mouse-position:X | hud: map key:M", $"{AllOfIt} +M",
            $"{Nothing}, up idle, turn 0, resume held +1, cursor 30, map held +1");
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void HeldControls_AcrossAChange(string contexts, string stack, string action, string[] callsAndReads) =>
        new ButtonRig(Parse(contexts), stack.Split(' ')).AssertBothViews(action, callsAndReads);

    // The menu binds the space bar one way. What the game binds the other way never stops, not even for its repeats.
    [Theory]
    [InlineData("key:Space", "go", true)]
    [InlineData("key:Space", "both", true)]
    [InlineData("key:Space", "jump", false)]
    [InlineData("keycode:s", "go", false)]
    [InlineData("keycode:s", "both", true)]
    [InlineData("keycode:s", "jump", true)]
    public void KeyAndKeycode_AreTwoControls(string menu, string action, bool goesOn)
    {
        ButtonRig rig = new(Parse($"game: ~jump key:Space; ~go keycode:s; ~both key:Space or keycode:s | menu: ok {menu}"));

        rig.AssertBothViews(
            action,
            goesOn
                ? ["+Space/s", "held +1 | idle", "push menu", "held +1 | idle", "", "held | idle", "~Space/s", "held +1 | idle",
                    "pop menu", "held +1 | idle", "", "held | idle", "~Space/s", "held +1 | idle", "-Space", "idle - | idle"]
                : ["+Space/s", "held +1 | idle", "push menu", "held +1 | idle", "", "idle - | idle", "~Space/s", "idle | idle",
                    "pop menu", "idle | idle", "", "idle | idle", "~Space/s", "idle | idle", "-Space", "idle | idle"]);
        rig.AssertFrames(action, "+Space/s", "held +1", "~Space/s", "held +1", "-Space", "idle -");
    }

    [Fact]
    public void Repeats_FollowVisibility()
    {
        ButtonRig rig = new(Parse("game: ~run key:W | hud: ^~ping key:W | menu: ~up key:W"));

        rig.Call("+W");
        rig.Call("push hud");
        AssertRepeat("held +1, idle, idle");
        rig.Call("push menu");
        AssertRepeat("idle -, idle, idle");
        AssertRepeat("idle, idle, idle");
        rig.Call("-W +W");
        AssertRepeat("idle, idle, held +1");
        rig.Call("pop menu");
        AssertRepeat("idle, idle, idle -");
        rig.Call("-W +W");
        AssertRepeat("held +1, held +1, idle");

        void AssertRepeat(string expected)
        {
            rig.Frame("~W");
            Assert.Equal(expected, string.Join(", ", ((string[])["run", "ping", "up"]).Select(name => rig[name])));
        }
    }

    // Motion and wheel amounts that no step has had wait for whoever sees them at the step. Nothing about them is held.
    [Theory]
    [InlineData("modal:")]
    [InlineData(": look mouse-delta:X; scroll mouse-wheel:Y; cursor mouse-position:X")]
    public void MouseAxes_AreHidden(string menu)
    {
        ButtonRig rig = new(Parse($"game: turn mouse-delta:X; zoom mouse-wheel:Y; point mouse-position:X | menu {menu}"));

        rig.Call("move=3,0 wheel=0,2");
        AssertAxes("3, 2, 30 | 0, 0, 0");
        rig.Call("push menu");
        AssertAxes("3, 2, 30 | 0, 0, 0");
        rig.Call("step");
        AssertAxes("3, 2, 30 | 0, 0, 0");
        rig.Call("move=1,0 wheel=0,4");
        AssertAxes("0, 0, 0 | 0, 0, 0");

        rig.Call("pop menu");
        AssertAxes("0, 0, 0 | 0, 0, 0");
        rig.Call("step");
        AssertAxes("0, 0, 0 | 1, 4, 10");
        rig.Call("");
        AssertAxes("0, 0, 10 | 1, 4, 10");

        void AssertAxes(string expected) => Assert.Equal(expected, $"{Read(name => rig[name])} | {Read(rig.Fixed)}");

        static string Read(Func<string, string> view) => string.Join(", ", ((string[])["turn", "zoom", "point"]).Select(view));
    }

    // The order of the stack counts, not that of the map, and a new map has rules of its own.
    [Fact]
    public void SetMap_FollowsTheNewMap()
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:W | menu: ok key:Space"), ["game", "menu"]);
        rig.Frame("+Space +W");
        Assert.Equal(("idle", "held +1"), (rig["jump"], rig["run"]));

        rig.Service.SetMap(Parse("menu: ok key:W | game: jump key:Space; run key:W"));

        rig.Frame("-Space +Space -W +W");
        Assert.Equal(("held +1", "idle", "held +1"), (rig["jump"], rig["run"], rig["ok"]));
    }

    // The places of the contexts in the map are 0, 32, 1, 33 and so on, so a bit that wraps at 32 shows.
    [Fact]
    public void SixteenDeep_OnlyTheTopSeesTheKey()
    {
        string[] names = [.. Enumerable.Range(0, 64).Select(i => $"c{i}")];
        List<string> stack = [.. Enumerable.Range(0, 8).SelectMany(i => (string[])[names[i], names[i + 32]])];
        ButtonRig rig = new(MapOf([.. names.Select(name => Context(name, Button($"{name}.fire", "key:Space")))]), [.. stack]);

        while (stack.Count > 0)
        {
            rig.Frame("+Space");
            Assert.Equal([$"{stack[^1]}.fire"], names.Select(name => $"{name}.fire").Where(action => rig[action] == "held +1"));
            rig.Frame("-Space");
            rig.Call($"pop {stack[^1]}");
            stack.RemoveAt(stack.Count - 1);
        }
    }

    private static void AssertReads(string contexts, string events, string expected)
    {
        InputMap map = Parse(contexts);
        ButtonRig rig = new(map, [.. map.Definition.Contexts.Select(context => context.Name)]);
        string[] names = [.. map.Definition.Contexts.SelectMany(context => context.Actions).Select(action => action.Name)];

        rig.Frame(events);
        rig.Service.BeginFixedStep();

        Assert.Equal(expected, string.Join(", ", names.Select(name => $"{name} {rig[name]}")));
        Assert.Equal(expected, string.Join(", ", names.Select(name => $"{name} {rig.Fixed(name)}")));
    }
}
