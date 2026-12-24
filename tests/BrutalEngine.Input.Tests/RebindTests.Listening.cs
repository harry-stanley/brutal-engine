using System;
using BrutalEngine.Platform;
using CsCheck;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

// What an operation makes of the input while it listens, and what the actions read meanwhile.
public sealed partial class RebindTests
{
    // A button for each kind of control, one with a modifier, and axes on keys and on the mouse.
    private static readonly InputMap _game = Parse(
        "game: jump key:Space; fire mouse:Left; next mouse-wheel:Y+; ~down key:Down; letter keycode:k; combo key:Lctrl key:C;"
        + "turn axis1d=key:Q,key:E; scroll mouse-wheel:Y; look vector2=mouse-delta:X,mouse-delta:Y; pan mouse-position:X"
        + "| menu: ^ok key:Space | cover modal: ^none key:F12");

    // Two settings of the request, the events, and how the operation is after them.
    public static TheoryData<string, string, string, RebindState, string> Lists => new()
    {
        { "", "", "+Escape", RebindState.Cancelled, "none" },
        { "cancel key:F1 key:F2", "", "+Escape", RebindState.Completed, "key:Escape" },
        { "cancel key:F1 key:F2", "", "+F2", RebindState.Cancelled, "none" },
        { "cancel", "", "+Escape", RebindState.Completed, "key:Escape" },
        { "cancel mouse:Right mouse-wheel:X-", "", "+mouse:Right", RebindState.Cancelled, "none" },
        { "cancel mouse:Right mouse-wheel:X-", "", "wheel=-1,0", RebindState.Cancelled, "none" },
        { "excluded key:Q", "", "+Q/q", RebindState.Listening, "none" },
        { "excluded key:F1 key:Q", "", "+Q/q +J/j", RebindState.Completed, "key:J" },
        { "excluded mouse:Left mouse-wheel:X+", "", "+mouse:Left wheel=1,1", RebindState.Completed, "mouse-wheel:Y+" },

        // By scancode and by keycode, whichever of the two is captured. A key without a keycode still cancels.
        { "cancel keycode:q", "", "+Q/q", RebindState.Cancelled, "none" },
        { "cancel key:Q", "mode 1", "+Q/q", RebindState.Cancelled, "none" },
        { "excluded keycode:q", "", "+Q/q +J/j", RebindState.Completed, "key:J" },
        { "excluded key:Q", "mode 1", "+Q/q +J/j", RebindState.Completed, "keycode:j" },
        { "", "mode 1", "+Escape", RebindState.Cancelled, "none" },

        // In both lists.
        { "cancel key:Q", "excluded key:Q", "+Q/q", RebindState.Cancelled, "none" },
        { "excluded key:Escape", "", "+Escape", RebindState.Cancelled, "none" },
    };

    // An action, then calls with what it reads after them in both views.
    public static TheoryData<string, string[]> Movement => new()
    {
        { "scroll", ["listen jump", "0 | 0", "wheel=0,1", "0 | 0", "step", "0 | 0", "wheel=0,2", "2 | 0", "step", "2 | 2"] },
        { "scroll", ["listen jump", "0 | 0", "wheel=0,0.5", "0 | 0", "wheel=0,0.5 wheel=0,0.25", "0.25 | 0", "step", "0.25 | 0.25"] },
        { "look", ["listen jump", "0 0 | 0 0", "move=3,4", "0 0 | 0 0", "step", "0 0 | 0 0", "+J", "0 0 | 0 0", "step", "0 0 | 0 0"] },

        // What comes after the press counts, exactly: as single precision, 0.1 + 0.2 - 0.1 isn't 0.2.
        { "look", ["listen jump", "0 0 | 0 0", "move=0.1,7 +J move=0.2,0", "0.2 0 | 0 0", "step", "0.2 0 | 0.2 0"] },
        { "look", ["listen jump", "0 0 | 0 0", "move=3,4 +Escape move=1,2", "1 2 | 0 0", "step", "1 2 | 1 2"] },
        { "look", ["listen jump", "0 0 | 0 0", "move=3,4", "0 0 | 0 0", "cancel", "0 0 | 0 0", "step", "0 0 | 0 0", "move=1,2", "1 2 | 0 0"] },

        // From before the start: a step while it listens drops it, and otherwise the next one has it.
        { "look", ["move=3,4", "3 4 | 0 0", "listen jump", "3 4 | 0 0", "move=5,6 +J", "0 0 | 0 0", "step", "0 0 | 3 4"] },
        { "look", ["move=3,4", "3 4 | 0 0", "listen jump", "3 4 | 0 0", "step", "3 4 | 0 0", "+J", "0 0 | 0 0", "step", "0 0 | 0 0"] },

        // Presses and releases from before the start reach it too, also while it listens.
        { "jump", ["+Space", "held +1 | idle", "listen jump key:Space", "held +1 | idle", "", "idle - | idle", "+J", "idle | idle", "step", "idle | idle +1 -"] },
        { "jump", ["+Space -Space", "idle +1 - | idle", "listen jump", "idle +1 - | idle", "", "idle | idle", "step", "idle | idle +1 -", "step", "idle | idle"] },

        // The position is where the mouse is, 10 times the motion here.
        { "pan", ["move=1,0", "10 | 0", "listen jump", "10 | 0", "move=3,0", "0 | 0", "step", "0 | 0", "+J", "30 | 0", "step", "30 | 30"] },
    };

    [Theory]
    [InlineData("jump 0", "", "+J/j", "key:J")]
    [InlineData("jump 0", "", "+Space", "key:Space")]
    [InlineData("jump 1", "", "+mouse:X2", "mouse:X2")]
    [InlineData("jump 2", "", "wheel=1,0", "mouse-wheel:X+")]
    [InlineData("room 15", "", "wheel=-1,0", "mouse-wheel:X-")]
    [InlineData("turn 0 Negative", "", "wheel=0,3", "mouse-wheel:Y+")]
    [InlineData("move 0 Right", "", "wheel=0,-1", "mouse-wheel:Y-")]
    [InlineData("throttle 1", "", "+G/g", "key:G")]
    [InlineData("jump 0", "mode 1", "+J/j", "keycode:j")]
    [InlineData("jump 0", "mode 1", "+mouse:Right", "mouse:Right")]
    [InlineData("jump 0", "mode 1", "wheel=0,1", "mouse-wheel:Y+")]
    [InlineData("jump 0", "mode 1", "+1/j", "keycode:j")]
    [InlineData("jump 0", "", "+J/j +K/k", "key:J")]
    [InlineData("jump 0", "", "wheel=1,1", "mouse-wheel:X+")]
    public void Press_CompletesWithItsControl(string slot, string setting, string events, string control)
    {
        ButtonRig rig = new(_map);
        RebindOperation operation = rig.Service.StartRebind(Request(rig.Service, slot, setting));

        rig.Frame();
        Assert.Equal((RebindState.Listening, default), (operation.State, operation.Control));
        rig.Frame(events);

        Assert.Equal((RebindState.Completed, control), (operation.State, operation.Control.ToString()));
        rig.Frame("+L/l wheel=0,1");
        Assert.Equal((RebindState.Completed, control), (operation.State, operation.Control.ToString()));
    }

    [Theory]
    [InlineData("jump", "+Space")]
    [InlineData("fire", "+mouse:Left")]
    [InlineData("letter", "+K/k")]
    [InlineData("down", "+Down")]
    public void CompletingPress_FiresNothing(string action, string press)
    {
        string release = press.Replace('+', '-');
        string repeat = press.Replace('+', '~');
        new ButtonRig(_game).AssertBothViews(
            action, "listen jump", "idle | idle", press, "idle | idle", "step", "idle | idle", repeat, "idle | idle", "step", "idle | idle",
            release, "idle | idle", "step", "idle | idle", press, "held +1 | idle", "step", "held +1 | held +1");
    }

    // A notch of the wheel is over at once, a key can be a modifier or a part of an axis.
    [Fact]
    public void CompletingPress_OfOtherUses_FiresNothing()
    {
        new ButtonRig(_game).AssertBothViews(
            "next", "listen jump", "idle | idle", "wheel=0,1", "idle | idle", "step", "idle | idle", "wheel=0,1", "idle +1 - | idle");
        new ButtonRig(_game).AssertBothViews(
            "combo", "listen jump", "idle | idle", "+Lctrl", "idle | idle", "+C", "idle | idle", "-Lctrl -C +Lctrl +C", "held +1 | idle");
        new ButtonRig(_game).AssertBothViews(
            "turn", "listen jump", "0 | 0", "+Q", "0 | 0", "step", "0 | 0", "", "0 | 0", "-Q +Q", "-1 | 0");
    }

    [Theory]
    [InlineData("jump", "+J +Space", "held +1", "held")]
    [InlineData("jump", "+J +Space -Space", "idle +1 -", "idle")]
    [InlineData("jump", "+Space -Space +Space", "held +1", "held")]
    [InlineData("jump", "+Escape +Space", "held +1", "held")]
    [InlineData("letter", "+Space +K/k", "held +1", "held")]
    [InlineData("next", "wheel=0,1 wheel=0,2", "idle +2 -", "idle")]
    [InlineData("next", "wheel=1,1", "idle", "idle")]
    [InlineData("turn", "+J +E", "1", "1")]
    public void LaterPress_SameBatch_ReachesActions(string action, string batch, string reads, string later)
    {
        ButtonRig rig = new(_game);
        rig.Call("listen jump");

        rig.AssertFrames(action, batch, reads, "", later);
    }

    [Theory]
    [InlineData("+Space")]
    [InlineData("+mouse:Left")]
    [InlineData("+F5")]
    public void HeldAtStart_IgnoredUntilReleased(string press)
    {
        ButtonRig rig = new(_game);
        rig.Frame(press);
        rig.Call("listen jump");

        foreach (string events in new[] { "", press, press.Replace('+', '~'), press.Replace('+', '-') })
        {
            rig.Frame(events);
            Assert.Equal((events, RebindState.Listening), (events, rig.Rebind!.State));
        }

        rig.Frame(press);
        Assert.Equal(RebindState.Completed, rig.Rebind!.State);
    }

    [Fact]
    public void Listening_ActionsReadIdle()
    {
        // The views keep what they read until the next frame, which has the release edge, as after a push.
        ButtonRig rig = new(_game);
        rig.AssertBothViews(
            "jump", "+Space", "held +1 | idle", "listen jump key:Space key:E", "held +1 | idle", "step", "held +1 | held +1",
            "", "idle - | held +1", "step", "idle - | idle -", "-Space +Space", "idle | idle -", "step", "idle | idle");
        Assert.True(rig.Service.IsKeyDown(Scancode.Space));
        rig.Frame("-Space");
        Assert.False(rig.Service.IsKeyDown(Scancode.Space));

        // After it is cancelled, what is still held stays masked, and a new press counts.
        rig.AssertBothViews(
            "jump", "+Space", "idle | idle", "cancel", "idle | idle", "", "idle | idle", "~Space", "idle | idle", "-Space", "idle | idle",
            "+Space", "held +1 | idle");
        new ButtonRig(_game).AssertBothViews(
            "turn", "+E", "1 | 0", "listen jump key:E", "1 | 0", "step", "1 | 0", "", "0 | 0", "cancel", "0 | 0", "", "0 | 0", "-E +E", "1 | 0");
    }

    // The stack changes as always, and the one at the end counts.
    [Fact]
    public void ContextChanges_WhileListening_CountAfterwards()
    {
        ButtonRig rig = new(_game);
        rig.AssertBothViews(
            "ok", "listen jump key:Space", "idle | idle", "push menu", "idle | idle", "+Space", "idle | idle", "cancel", "idle | idle",
            "", "idle | idle", "-Space +Space", "held +1 | idle");
        Assert.Equal(("game menu", "held +1"), (rig.Stack, rig["jump"]));

        // The operation is over: a push doesn't end it a second time.
        rig.AssertBothViews(
            "jump", "listen jump key:Space", "held +1 | idle", "pop menu", "held +1 | idle", "", "idle - | idle", "-Space +J", "idle | idle",
            "+Space", "held +1 | idle", "push menu", "held +1 | idle", "", "held | idle");
    }

    [Theory]
    [MemberData(nameof(Movement))]
    public void WhatMovedWhileListening_ReachesNoAxis(string action, string[] callsAndReads) =>
        new ButtonRig(_game).AssertBothViews(action, callsAndReads);

    // Its parts belong to the mouse: those from before count, and those from meanwhile stay.
    [Fact]
    public void WheelParts_GoOnThroughListening()
    {
        ButtonRig rig = new(_game);
        rig.AssertBothViews("next", "wheel=0,0.5", "idle | idle", "listen jump", "idle | idle", "wheel=0,0.75", "idle | idle");
        Assert.Equal((RebindState.Completed, "mouse-wheel:Y+"), (rig.Rebind!.State, rig.Rebind.Control.ToString()));

        rig.AssertBothViews("next", "wheel=0,0.5", "idle | idle", "wheel=0,0.25", "idle +1 - | idle");
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public void CancelAndExcludedControls(string first, string second, string events, RebindState state, string control)
    {
        ButtonRig rig = new(_map);
        RebindOperation operation = rig.Service.StartRebind(With(Request(rig.Service, Jump, first), second));

        rig.Frame(events);

        Assert.Equal((state, control), (operation.State, operation.Control.ToString()));
    }

    [Theory]
    [InlineData("", "move=3,4", "wheel=0,0.5", "wheel=0.25,0.25", "wheel=0,-0.5")]
    [InlineData("mode 1", "+J", "-J")]
    [InlineData("", "+1/x", "-1/x", "+600/x")]
    [InlineData("", "lost", "+J/j", "+mouse:Left", "wheel=0,1", "gained")]
    [InlineData("", "skip", "", "rebase", "step", "text", "push menu", "pop menu")]
    public void OtherInput_DoesNotComplete(string setting, params string[] calls)
    {
        ButtonRig rig = new(_game);
        RebindOperation operation = rig.Service.StartRebind(Request(rig.Service, Jump, setting));
        foreach (string call in calls)
        {
            switch (call)
            {
                case "lost":
                    rig.Frame(new InputBatch().In(new(1)).Add(PlatformEventKind.WindowFocusLost));
                    break;
                case "gained":
                    rig.Frame(new InputBatch().In(new(1)).Add(PlatformEventKind.WindowFocusGained));
                    break;
                case "text":
                    rig.Frame(new InputBatch().Text("j"));
                    break;
                case "skip":
                    rig.Service.MarkBatchesSkipped();
                    break;
                default:
                    rig.Call(call);
                    break;
            }

            Assert.Equal((call, RebindState.Listening), (call, operation.State));
        }

        rig.Frame("+K/k");
        Assert.Equal((RebindState.Completed, setting.Length > 0 ? "keycode:k" : "key:K"), (operation.State, operation.Control.ToString()));
    }

    // Only the end of listening gives the actions their controls back: later changes of the operation leave what is held.
    [Fact]
    public void AfterTheEnd_HeldControlsGoOn()
    {
        ButtonRig rig = new(_game);
        rig.AssertBothViews(
            "jump", "listen jump", "idle | idle", "+J", "idle | idle", "+Space", "held +1 | idle", "cancel", "held +1 | idle", "", "held | idle",
            "cancel", "held | idle", "", "held | idle", "move=1,1", "held | idle");

        // The actions stay idle when an operation from before is cancelled once more.
        RebindOperation old = rig.Rebind!;
        rig.Call("listen jump key:Space");
        old.Cancel();
        rig.AssertBothViews("jump", "", "idle - | idle", "-Space +Space", "idle | idle");

        rig.Service.SetMap(_game);

        Assert.Equal(RebindState.Cancelled, rig.Rebind!.State);
        Assert.Equal(("10", "10"), (rig["pan"], rig.Fixed("pan")));
        rig.AssertBothViews("jump", "", "idle | idle", "-Space +Space", "held +1 | idle");
    }

    // Under a modal context the actions read what they read here, when it is popped right after the press that decides. Only
    // axes on the mouse differ, whose motion under a context waits for the next step.
    [Fact]
    public void RandomListening_MatchesACoveringContext()
    {
        string[] frames =
        [
            "+Space", "-Space", "+Space -Space", "+K/k", "-K/k", "+K/k -K/k", "+Q", "-Q", "+E", "-E", "+Lctrl", "-Lctrl", "+C", "-C", "+Down",
            "~Down", "-Down", "+mouse:Left", "-mouse:Left", "wheel=0,0.5", "wheel=0,1", "+Escape", "-Escape", "",
        ];
        string[] actions = ["jump", "fire", "next", "down", "letter", "combo", "turn"];
        int ends = 0;
        int endsWithHeldKeys = 0;
        Gen.Int[0, 999].Array[80].Sample(
            numbers =>
            {
                ButtonRig rig = new(_game);
                ButtonRig covered = new(_game);
                bool isListening = false;
                foreach (int number in numbers)
                {
                    string call = (number % 10) switch
                    {
                        0 when isListening => "cancel",
                        0 => "listen jump key:Space mouse:Left keycode:k",
                        1 => "step",
                        _ => frames[number / 10 % frames.Length],
                    };
                    rig.Call(call);
                    covered.Call(call == "cancel" ? "pop cover" : call.StartsWith("listen", StringComparison.Ordinal) ? "push cover" : call);
                    bool wasListening = isListening;
                    isListening = rig.Rebind?.State == RebindState.Listening;
                    if (wasListening && !isListening && call != "cancel")
                    {
                        covered.Call("pop cover");
                        ends++;
                        endsWithHeldKeys += rig.Service.IsKeyDown(Scancode.Space) ? 1 : 0;
                    }

                    foreach (string action in actions)
                    {
                        Assert.Equal((action, covered[action], covered.Fixed(action)), (action, rig[action], rig.Fixed(action)));
                    }
                }
            },
            iter: 300,
            threads: 1);

        Assert.True(ends > 100 && endsWithHeldKeys > 20, $"{ends} ends, {endsWithHeldKeys} with a held key");
    }

    // Listening, the frame that completes, and Cancel. Only StartRebind allocates.
    [Fact]
    public void ListeningFrames_DoNotAllocate()
    {
        ButtonRig rig = new(_game);
        InputService service = rig.Service;
        InputContextId menu = service.GetContext("menu");
        InputBatch ignored = Keys("+Space ~Space -Space +K/k -K/k +mouse:Left -mouse:Left move=1,2 wheel=0,0.25 wheel=0,-0.25");
        InputBatch press = Keys("+J/j -J/j move=1,2");
        _ = Listen(4);

        Assert.Equal((0, 0, 0), Listen(1000));

        (long Frames, long Completing, long Cancelling) Listen(int rounds)
        {
            rig.Call("listen jump key:Space keycode:k mouse:Left");

            // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
            GC.Collect();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < rounds; i++)
            {
                service.PushContext(menu);
                service.BeginFrame(ignored.Events, TimeSpan.Zero);
                service.BeginFixedStep();
                service.PopContext(menu);
            }

            long afterFrames = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(RebindState.Listening, rig.Rebind!.State);
            long beforePress = GC.GetAllocatedBytesForCurrentThread();
            service.BeginFrame(press.Events, TimeSpan.Zero);
            long completing = GC.GetAllocatedBytesForCurrentThread() - beforePress;
            Assert.Equal((RebindState.Completed, "key:J"), (rig.Rebind.State, rig.Rebind.Control.ToString()));

            // Cancelled while it listens, and once more after that.
            rig.Call("listen jump");
            RebindOperation operation = rig.Rebind;
            long beforeCancel = GC.GetAllocatedBytesForCurrentThread();
            operation.Cancel();
            operation.Cancel();
            long cancelling = GC.GetAllocatedBytesForCurrentThread() - beforeCancel;
            Assert.Equal(RebindState.Cancelled, operation.State);
            return (afterFrames - start, completing, cancelling);
        }
    }
}
