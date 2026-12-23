using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class ContextStackTests
{
    private const string Look = "vector2=mouse-delta:X,mouse-delta:Y";

    // One service's ids are another's foreign ones.
    private static readonly InputMap _map = Fires("game", "menu", "hud");

    public static TheoryData<string?[], string> InvalidLists => new()
    {
        { ["game", null], "InputOptions.InitialContexts[1] is null." },
        { ["Menu"], "InputOptions.InitialContexts[0] is 'Menu', which isn't a context of input map 'map'." },
        { [""], "InputOptions.InitialContexts[0] is '', which isn't a context" },
        { ["a\nb"], "InputOptions.InitialContexts[0] is 'a\\u000Ab', which isn't a context" },
        { ["game", "hud", "game"], "InputOptions.InitialContexts[2] is 'game' again." },
        { ["hud", null, "hub", "hud"], "InputOptions.InitialContexts[1] is null." },
        { ["game", "hub", null], "InputOptions.InitialContexts[1] is 'hub'," },
        { ["game", "game", "hub"], "InputOptions.InitialContexts[1] is 'game' again." },
        { [.. Enumerable.Repeat("game", 17)], "InputOptions.InitialContexts has 17 names, and a stack holds at most 16." },
    };

    // A stack, a call on it, and what it throws: the type, the parameter and a part of the message.
    public static TheoryData<string, string, Type, string?, string> Misuses => new()
    {
        { "game menu", "push default", typeof(ArgumentException), "context", "default(InputContextId), which identifies no context" },
        { "game menu", "push foreign", typeof(ArgumentException), "context", "given out by another input service" },
        { "game menu", "push menu", typeof(InvalidOperationException), null, "context 'menu' is already in the stack" },
        { "game menu", "push game", typeof(InvalidOperationException), null, "context 'game' is already in the stack" },
        { "game menu", "pop default", typeof(ArgumentException), "expectedTop", "default(InputContextId), which identifies no context" },
        { "game menu", "pop foreign", typeof(ArgumentException), "expectedTop", "given out by another input service" },
        { "game menu", "pop game", typeof(InvalidOperationException), null, "context 'game' isn't the top of the stack, which is 'menu'" },
        { "game menu", "pop hud", typeof(InvalidOperationException), null, "context 'hud' isn't the top of the stack, which is 'menu'" },
        { "", "pop game", typeof(InvalidOperationException), null, "context 'game' isn't the top of the stack, which is empty" },
        { "game menu", "active default", typeof(ArgumentException), "context", "default(InputContextId), which identifies no context" },
        { "game menu", "active foreign", typeof(ArgumentException), "context", "given out by another input service" },
        { "game menu", "at -1", typeof(ArgumentOutOfRangeException), "depth", "-1" },
        { "game menu", "at 2", typeof(ArgumentOutOfRangeException), "depth", "2" },
        { "", "at 0", typeof(ArgumentOutOfRangeException), "depth", "0" },
    };

    [Theory]
    [InlineData(null, "game")]
    [InlineData("", "")]
    [InlineData("menu", "menu")]
    [InlineData("hud game", "hud game")]
    [InlineData("menu hud game", "menu hud game")]
    public void InitialContexts_Applied(string? names, string expected)
    {
        List<string>? list = names?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        ButtonRig rig = new(_map, list);
        list?.Clear();

        AssertStack(rig, expected);
    }

    [Theory]
    [MemberData(nameof(InvalidLists))]
    public void InitialContexts_Invalid_Throw(string?[] names, string message)
    {
        ArgumentException e = Assert.Throws<ArgumentException>(() => new ButtonRig(_map, names!));

        Assert.Equal("options", e.ParamName);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    // Every kind of input at once, on the actions of a context below the menu, of the menu, and of the menu again.
    [Fact]
    public void InactiveContext_ReadsIdle()
    {
        const string Down = "+Space +Down ~Down wheel=0,1 move=3,4";
        ButtonRig rig = new(MapOf(
            Context("game", Button("jump", "key:Space")),
            SeeThrough(
                "menu", Button("ok", "key:Space"), Button("next", "mouse-wheel:Y+"), Button("down", "key:Down") with { KeyRepeat = true },
                Axis("tabs", "axis1d=key:A,key:Space"), Axis("scroll", "mouse-wheel:Y"), Axis("look", Look),
                Axis("cursor", "vector2=mouse-position:X,mouse-position:Y"))));

        FrameAndStep(Down);
        AssertBothViews("held +1", "idle", "idle", "idle", "0", "0", "0 0", "0 0");
        FrameAndStep("-Space -Down");

        rig.Call("push menu");
        FrameAndStep(Down);
        AssertBothViews("held +1", "held +1", "idle +1 -", "held +2", "1", "1", "3 4", "30 40");
        FrameAndStep("-Space -Down");

        rig.Call("pop menu");
        FrameAndStep(Down);
        AssertBothViews("held +1", "idle", "idle", "idle", "0", "0", "0 0", "0 0");
        FrameAndStep("-Space -Down");

        rig.Call("pop game");
        FrameAndStep(Down);
        AssertBothViews("idle", "idle", "idle", "idle", "0", "0", "0 0", "0 0");

        void FrameAndStep(string events)
        {
            rig.Frame(events);
            rig.Service.BeginFixedStep();
        }

        void AssertBothViews(params string[] expected)
        {
            string[] names = ["jump", "ok", "next", "down", "tabs", "scroll", "look", "cursor"];
            Assert.Equal(expected, names.Select(name => rig[name]));
            Assert.Equal(expected, names.Select(rig.Fixed));
        }
    }

    // The button in a step before the next frame is as the last batch left it, and the axis reads the new stack already.
    [Fact]
    public void Pop_HeldAction_ReleasesNextFrame()
    {
        InputMap map = Map(Button("jump", "key:Space"), Axis("steer", "axis1d=key:A,key:Space"));

        new ButtonRig(map).AssertBothViews(
            "jump",
            "+Space", "held +1 | idle", "step", "held +1 | held +1", "pop game", "held +1 | held +1", "step", "held +1 | held",
            "", "idle - | held", "step", "idle - | idle -", "", "idle | idle -", "step", "idle | idle", "-Space +Space", "idle | idle",
            "-Space", "idle | idle", "push game", "idle | idle", "+Space", "held +1 | idle", "", "held | idle", "step", "held | held +1");
        new ButtonRig(map).AssertBothViews(
            "steer", "+Space", "1 | 0", "step", "1 | 1", "pop game", "1 | 1", "step", "1 | 0", "", "0 | 0", "step", "0 | 0");
    }

    [Theory]
    [InlineData("+Space", "held +1", "held +1", "idle - | idle -")]
    [InlineData("+Space -Space", "idle +1 -", "idle +1 -", "idle | idle")]
    public void Pop_PendingEdge_StillDelivered(string frame, string read, string firstStep, string afterNextFrame)
    {
        ButtonRig rig = new(Map(("jump", ["key:Space"])));
        rig.AssertBothViews(
            "jump", frame, $"{read} | idle", "pop game", $"{read} | idle", "step", $"{read} | {firstStep}");
        rig.Frame();
        rig.Service.BeginFixedStep();
        Assert.Equal(afterNextFrame, $"{rig["jump"]} | {rig.Fixed("jump")}");

        // With a frame between the pop and the step, the step gets the release edge as well.
        rig = new(Map(("jump", ["key:Space"])));
        rig.AssertBothViews("jump", frame, $"{read} | idle", "pop game", $"{read} | idle");
        rig.Frame();
        rig.Service.BeginFixedStep();
        Assert.Equal("idle +1 -", rig.Fixed("jump"));
    }

    // Through every kind of control that can be held. The game below goes on using them.
    [Fact]
    public void Push_HeldKey_IgnoredUntilReleased()
    {
        ButtonRig rig = new(MapOf(
            Context("game", Button("jump", "key:Space"), Button("aim", "mouse:Left"), Axis("steer", "axis1d=key:A,key:Space")),
            SeeThrough(
                "menu", Button("ok", "key:Space") with { KeyRepeat = true }, Button("cut", "keycode:c"), Button("click", "mouse:Left"),
                Axis("tabs", "axis1d=key:A,key:Space"), Axis("grab", "mouse:Left"))));
        FrameAndStep(Keys("+Space/c").Down(MouseButton.Left));
        AssertBothViews("held +1", "held +1", "1", "idle", "idle", "idle", "0", "0");

        rig.Call("push menu");
        AssertBothViews("held +1", "held +1", "1", "idle", "idle", "idle", "0", "0");
        rig.Service.BeginFixedStep();
        Assert.Equal(("held", "1", "0"), (rig.Fixed("jump"), rig.Fixed("steer"), rig.Fixed("tabs")));
        FrameAndStep(Keys("~Space/c"));
        AssertBothViews("held", "held", "1", "idle", "idle", "idle", "0", "0");
        FrameAndStep(Keys("-Space").Up(MouseButton.Left));
        AssertBothViews("idle -", "idle -", "0", "idle", "idle", "idle", "0", "0");
        FrameAndStep(Keys("+Space/c ~Space/c").Down(MouseButton.Left));
        AssertBothViews("held +1", "held +1", "1", "held +2", "held +1", "held +1", "1", "1");

        void FrameAndStep(InputBatch batch)
        {
            rig.Frame(batch);
            rig.Service.BeginFixedStep();
        }

        void AssertBothViews(params string[] expected)
        {
            string[] names = ["jump", "aim", "steer", "ok", "cut", "click", "tabs", "grab"];
            Assert.Equal(expected, names.Select(name => rig[name]));
            Assert.Equal(expected, names.Select(rig.Fixed));
        }
    }

    // W is down at the push. Z and Q have the same keycode and go down after it, so only they hold it in the menu, and only
    // their repeats count. E has another keycode.
    [Fact]
    public void Push_KeycodeOfSeveralKeys_OnlyNewPressesCount()
    {
        ButtonRig rig = new(
            MapOf(Context("game", Button("run", "keycode:w")), SeeThrough("menu", Button("up", "keycode:w") with { KeyRepeat = true })));
        rig.Call("+W/w");
        rig.Call("push menu");

        rig.AssertFrames(
            "up",
            "+E/e", "idle", "+Z/w", "held +1", "~W/w", "held", "~Z/w", "held +1", "+Q/w", "held", "-Q", "held", "-Z", "idle -");
        Assert.Equal("held", rig["run"]);
        rig.AssertFrames(
            "up",
            "~W/w", "idle", "+Z/w", "held +1", "-W", "held", "-Z", "idle -", "+W/w", "held +1", "+Z/w", "held", "-Z", "held", "-W", "idle -");
        Assert.Equal("idle -", rig["run"]);
    }

    [Fact]
    public void Push_HeldModifier_IsMasked()
    {
        ButtonRig rig = new(MapOf(
            Context("game", Button("save", "key:Lctrl key:S"), Axis("pan", "key:Lctrl mouse-delta:X")),
            SeeThrough("menu", Button("sort", "key:Lctrl key:S"), Axis("scroll", "key:Lctrl mouse-delta:X"))));
        rig.Frame("+Lctrl");

        rig.Call("push menu");

        rig.Frame("+S move=3,0");
        Assert.Equal(("held +1", "3", "idle", "0"), (rig["save"], rig["pan"], rig["sort"], rig["scroll"]));
        rig.Frame("-Lctrl +Lctrl move=3,0");
        Assert.Equal(("held +1 -", "3", "held +1", "3"), (rig["save"], rig["pan"], rig["sort"], rig["scroll"]));
    }

    // Held in a context that is popped and pushed back before the next frame: the frame can't tell it from a pop alone.
    [Fact]
    public void PopAndPush_SameFrame_ReleasesNextFrame()
    {
        ButtonRig rig = new(Map(Button("jump", "key:Space"), Axis("steer", "axis1d=key:A,key:Space")));

        rig.AssertBothViews(
            "jump",
            "+Space", "held +1 | idle", "step", "held +1 | held +1", "pop game", "held +1 | held +1", "push game", "held +1 | held +1",
            "step", "held +1 | held", "", "idle - | held", "step", "idle - | idle -", "-Space", "idle | idle -", "step", "idle | idle",
            "+Space", "held +1 | idle");
        rig.AssertBothViews("steer", "", "1 | 0", "pop game", "1 | 0", "push game", "1 | 0", "step", "1 | 0", "", "0 | 0", "-Space +Space", "1 | 0");

        // A press in that frame comes after the release.
        rig.AssertBothViews("jump", "pop game", "held +1 | held +1", "push game", "held +1 | held +1", "-Space +Space", "held +1 - | held +1");
    }

    // What the views read after the rebase, and still read after a step and after a frame: the game's button and position, then
    // the menu's.
    [Theory]
    [InlineData("game", "push menu", "idle, 30 40, idle, 30 40, 0 0")]
    [InlineData("game menu", "pop menu", "idle, 30 40, idle, 0 0, 0 0")]
    [InlineData("game menu", "pop menu, push menu", "idle, 30 40, idle, 30 40, 0 0")]
    [InlineData("game", "pop game", "idle, 0 0, idle, 0 0, 0 0")]
    public void RebaseAfterAChange_ReadsTheNewStack(string stack, string changes, string expected)
    {
        const string Position = "vector2=mouse-position:X,mouse-position:Y";
        InputMap map = MapOf(
            Context("game", Button("jump", "key:Space"), Axis("point", Position)),
            SeeThrough("menu", Button("ok", "key:Space"), Axis("cursor", Position), Axis("look", Look)));
        ButtonRig rig = new(map, stack.Split(' '));
        rig.Frame("+Space move=3,4");

        Array.ForEach(changes.Split(", "), rig.Call);
        rig.Call("rebase");

        foreach (string call in (string[])["", "step", " ", "step", "-Space", "step"])
        {
            if (call.Length > 0)
            {
                rig.Call(call);
            }

            Assert.Equal((call, expected, expected), (call, Read(name => rig[name]), Read(rig.Fixed)));
        }

        static string Read(Func<string, string> view) => string.Join(", ", ((string[])["jump", "point", "ok", "cursor", "look"]).Select(view));
    }

    // Motion, wheel and half a notch from before the push count in the menu, and don't in the game once it is popped.
    [Fact]
    public void PendingMotion_BelongsToTheDevice()
    {
        ButtonRig rig = new(MapOf(
            SeeThrough("menu", Axis("look", Look), Axis("scroll", "mouse-wheel:Y"), Button("next", "mouse-wheel:Y+")),
            Context("game", Axis("turn", Look), Axis("zoom", "mouse-wheel:Y"))), ["game"]);

        rig.Frame("move=3,4 wheel=0,0.5");
        rig.Call("push menu");
        rig.Call("step");
        AssertFixed("3 4", "0.5", "3 4", "0.5");
        rig.Frame("move=1,2 wheel=0,0.5");
        Assert.Equal("idle +1 -", rig["next"]);
        rig.Frame("move=1,2");
        rig.Call("pop menu");
        rig.Call("step");
        AssertFixed("0 0", "0", "2 4", "0.5");

        rig.Call("push menu");
        rig.Call("step");
        AssertFixed("0 0", "0", "0 0", "0");

        void AssertFixed(params string[] expected) =>
            Assert.Equal(expected, ((string[])["look", "scroll", "turn", "zoom"]).Select(rig.Fixed));
    }

    [Theory]
    [MemberData(nameof(Misuses))]
    public void Misuse_ThrowsAndChangesNothing(string stack, string call, Type type, string? parameter, string message)
    {
        ButtonRig rig = new(_map, stack.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        InputService service = rig.Service;
        (string verb, string argument) = (call[..call.IndexOf(' ', StringComparison.Ordinal)], call[(call.IndexOf(' ', StringComparison.Ordinal) + 1)..]);

        Exception e = Assert.Throws(type, () => verb switch
        {
            "push" => Do(() => service.PushContext(Id())),
            "pop" => Do(() => service.PopContext(Id())),
            "active" => service.IsContextActive(Id()),
            _ => (object)service.GetContextAt(int.Parse(argument, null)),
        });

        Assert.Equal(parameter, (e as ArgumentException)?.ParamName);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
        AssertStack(rig, stack);

        InputContextId Id() => argument switch
        {
            "default" => default,
            "foreign" => new ButtonRig(_map).Service.GetContext("hud"),
            _ => service.GetContext(argument),
        };

        static object? Do(Action action)
        {
            action();
            return null;
        }
    }

    // The last 16 of the most contexts a map can have, so their places need all 64 bits.
    [Fact]
    public void Push_SixteenDeep_Works()
    {
        string[] names = [.. Enumerable.Range(0, 64).Select(i => $"c{i}")];
        ButtonRig rig = new(Fires(names), names[48..63]);

        rig.Call("push c63");
        AssertStack(rig, string.Join(' ', names[48..]));
        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Call("push c0"));

        Assert.Contains("context 'c0' would be the 17th in the stack, which holds at most 16", e.Message, StringComparison.Ordinal);
        AssertStack(rig, string.Join(' ', names[48..]));
        AssertStack(new(Fires(names), names[48..]), string.Join(' ', names[48..]));
    }

    // The stack at the start, the contexts of the new map in its order, and the stack after it.
    [Theory]
    [InlineData("menu hud game", "game menu hud chat", "menu hud game")]
    [InlineData("menu hud game", "chat hud game menu", "menu hud game")]
    [InlineData("menu hud game", "game pause hud", "hud game")]
    [InlineData("menu hud game", "chat menu", "menu")]
    [InlineData("menu hud game", "pause chat", "pause")]
    [InlineData("chat", "pause menu game", "pause")]
    [InlineData("", "pause chat", "")]
    [InlineData("", "game menu hud chat", "")]
    public void SetMap_KeepsIdsAndStack(string stack, string contexts, string expected)
    {
        string[] old = ["game", "menu", "hud", "chat"];
        InputMap map = Fires(old);
        ButtonRig rig = new(map, stack.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        InputService service = rig.Service;
        InputContextId[] ids = [.. old.Select(service.GetContext)];
        string[] dropped = [.. old.Except(contexts.Split(' '))];

        service.SetMap(Fires(contexts.Split(' ')));

        AssertStack(rig, expected);
        Assert.Equal(old, ids.Select(service.GetName));
        Assert.Equal(ids, old.Select(service.GetContext));
        foreach (string name in dropped)
        {
            Assert.False(service.IsContextActive(service.GetContext(name)));
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => rig.Call($"push {name}"));
            Assert.Contains($"context '{name}' isn't in the current map", e.Message, StringComparison.Ordinal);
        }

        AssertStack(rig, expected);

        // The first map again: every context can be pushed, and "pause" is gone.
        service.SetMap(map);
        string back = expected == "pause" ? "game" : expected;
        AssertStack(rig, back);
        foreach (string name in dropped.Except(back.Split(' ')))
        {
            rig.Call($"push {name}");
            back = $"{back} {name}".Trim();
        }

        AssertStack(rig, back);
    }

    // The new map is refused for its action, a button in the old one. Its first context is new to the service.
    [Fact]
    public void SetMap_Refused_KeepsTheStack()
    {
        ButtonRig rig = new(_map, ["menu", "game"]);
        InputMap refused = MapOf(Context("pause"), Context("menu", Axis("game.fire", "key:Space")));

        _ = Assert.Throws<InvalidOperationException>(() => rig.Service.SetMap(refused));

        Assert.Equal("name", Assert.Throws<ArgumentException>(() => rig.Service.GetContext("pause")).ParamName);
        AssertStack(rig, "menu game");
    }

    // Up to 60 pushes and pops, three pushes to a pop, so that the stack is often full.
    [Fact]
    public void RandomStacks_MatchModel()
    {
        string[] names = [.. Enumerable.Range(0, 20).Select(i => $"c{i}")];
        InputMap map = Fires(names);
        (int full, int empty) = (0, 0);

        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 19]).Array[1, 60].Sample(steps =>
        {
            ButtonRig rig = new(map);
            List<string> model = [names[0]];
            foreach ((int kind, int pick) in steps)
            {
                string[] others = [.. names.Except(model)];
                if (kind == 0 && model.Count > 0)
                {
                    rig.Call($"pop {model[^1]}");
                    model.RemoveAt(model.Count - 1);
                }
                else if (kind != 0 && model.Count < 16)
                {
                    rig.Call($"push {others[pick % others.Length]}");
                    model.Add(others[pick % others.Length]);
                }

                AssertStack(rig, string.Join(' ', model));
                full += model.Count == 16 ? 1 : 0;
                empty += model.Count == 0 ? 1 : 0;
            }
        }, iter: 200, threads: 1);

        Assert.True(full > 100 && empty > 20, $"full {full} times, empty {empty} times");
    }

    // At most one key changes in a frame, and stack changes and rebases come between the frames. W and Z have one keycode, so the
    // second button of a context is held while a press of either counts in it.
    [Fact]
    public void RandomChanges_WithKeysHeld_MatchModel()
    {
        string[] names = ["c0", "c1", "c2"];
        InputMap map = MapOf([.. names.Select(name => SeeThrough(name, Button($"{name}.key", "key:W"), Button($"{name}.code", "keycode:w")))]);
        string[] actions = [.. names.SelectMany(name => (string[])[$"{name}.key", $"{name}.code"])];
        string[] calls = ["+W/w", "+W/w", "-W", "+Z/w", "+Z/w", "-Z", "push", "push", "push", "pop", "pop", "rebase"];
        (int pushesUnderAKey, int mixedKeycodes) = (0, 0);

        Gen.Select(Gen.Int[0, calls.Length - 1], Gen.Int[0, 2]).Array[1, 40].Sample(steps =>
        {
            ButtonRig rig = new(map);
            List<string> stack = [names[0]];
            HashSet<string> down = [];
            HashSet<(string Context, string Key)> counting = []; // the keys that are down, by the contexts they count in
            HashSet<string> popped = [];
            Dictionary<string, (bool IsPressed, string Text)> reads = actions.ToDictionary(action => action, _ => (false, "idle"));
            foreach ((int index, int pick) in steps)
            {
                string call = calls[index];
                string[] others = [.. names.Except(stack)];
                if (call == "push" && others.Length > 0)
                {
                    string pushed = others[pick % others.Length];
                    rig.Call($"push {pushed}");
                    stack.Add(pushed);
                    _ = counting.RemoveWhere(press => press.Context == pushed);
                    pushesUnderAKey += down.Count > 0 ? 1 : 0;
                }
                else if (call == "pop" && stack.Count > 0)
                {
                    rig.Call($"pop {stack[^1]}");
                    _ = popped.Add(stack[^1]);
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (call == "rebase")
                {
                    rig.Call(call);
                    counting.Clear();
                    Array.ForEach(actions, action => reads[action] = (false, "idle"));
                }
                else if (call[0] == '+')
                {
                    rig.Call(call);
                    counting.UnionWith(down.Add(call[1..2]) ? names.Select(name => (name, call[1..2])) : []);
                    Array.ForEach(actions, Read);
                    popped.Clear();
                }
                else if (call[0] == '-')
                {
                    rig.Call(call);
                    _ = down.Remove(call[1..]);
                    _ = counting.RemoveWhere(press => press.Key == call[1..]);
                    Array.ForEach(actions, Read);
                    popped.Clear();
                }

                if (call[0] is '+' or '-')
                {
                    rig.Call("step");
                    mixedKeycodes += stack.Any(name => down.Count == 2 && counting.Count(press => press.Context == name) == 1) ? 1 : 0;
                }

                Assert.Equal(actions.Select(action => (action, reads[action].Text)), actions.Select(action => (action, rig[action])));
                Assert.Equal(actions.Select(action => reads[action].Text), actions.Select(rig.Fixed));
            }

            // What the button reads after a frame. One whose context was popped since the last frame is released first.
            void Read(string action)
            {
                (string context, string button) = (action[..2], action[3..]);
                bool isPressed = stack.Contains(context) && counting.Any(press => press.Context == context && (button == "code" || press.Key == "W"));
                (bool wasPressed, _) = reads[action];
                bool isReleased = wasPressed && (popped.Contains(context) || !isPressed);
                bool isNew = isPressed && (!wasPressed || isReleased);
                reads[action] = (isPressed, Text(isPressed, isNew ? 1 : 0, isPressed ? 1 : 0, isReleased));
            }
        }, iter: 1000, threads: 1);

        Assert.True(pushesUnderAKey > 100 && mixedKeycodes > 100, $"{pushesUnderAKey} pushes under a key, {mixedKeycodes} mixed keycodes");
    }

    // A push and a pop in every round, with a key down at both, and every member that reads the stack.
    [Fact]
    public void PushAndPop_DoNotAllocate()
    {
        ButtonRig rig = new(_map);
        InputService service = rig.Service;
        InputContextId menu = service.GetContext("menu");
        ButtonAction[] fires = [service.GetButton("game.fire"), service.GetButton("menu.fire")];
        InputBatch tap = Keys("+Space -Space +Space");
        InputBatch release = Keys("-Space");
        _ = Exercise(4);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        (long presses, long names) = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // In a round there are two presses in the game alone, and two in the game and the menu.
        Assert.Equal((6000, 1000 * ("game".Length + "menu".Length + "menu".Length + 2 + 1)), (presses, names));

        (long Presses, long Names) Exercise(int frames)
        {
            (long presses, long names) = (0, 0);
            for (int i = 0; i < frames; i++)
            {
                service.BeginFrame(tap.Events, TimeSpan.Zero);
                presses += service.Frame.GetPressCount(fires[0]) + service.Frame.GetPressCount(fires[1]);
                service.PushContext(menu);
                service.BeginFrame(release.Events, TimeSpan.Zero);
                service.BeginFrame(tap.Events, TimeSpan.Zero);
                presses += service.Frame.GetPressCount(fires[0]) + service.Frame.GetPressCount(fires[1]);
                service.BeginFixedStep();
                for (int depth = 0; depth < service.ContextDepth; depth++)
                {
                    names += service.GetName(service.GetContextAt(depth)).Length;
                }

                names += service.GetName(service.GetContext("menu")).Length + service.ContextDepth + (service.IsContextActive(menu) ? 1 : 0);
                service.PopContext(menu);
                service.BeginFrame(release.Events, TimeSpan.Zero);
            }

            return (presses, names);
        }
    }

    // A context for each name, with a button on the space bar, "menu.fire", that leaves it to the contexts below.
    private static InputMap Fires(params string[] contexts) =>
        MapOf([.. contexts.Select(name => SeeThrough(name, Button($"{name}.fire", "key:Space")))]);

    // The members agree on the stack, and a press of the space bar reaches the buttons of its contexts and no others.
    private static void AssertStack(ButtonRig rig, string expected)
    {
        string[] stack = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        InputService service = rig.Service;
        string[] all = [.. service.Map.Definition.Contexts.Select(context => context.Name)];
        Assert.Equal((stack.Length, expected), (service.ContextDepth, rig.Stack));
        Assert.Equal(all.Where(stack.Contains), all.Where(name => service.IsContextActive(service.GetContext(name))));

        rig.Frame("+Space");
        Assert.Equal(all.Select(name => stack.Contains(name) ? "held +1" : "idle"), all.Select(name => rig[$"{name}.fire"]));
        rig.Frame("-Space");
    }
}
