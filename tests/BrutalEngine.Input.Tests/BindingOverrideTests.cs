using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class BindingOverrideTests
{
    private const string FirstEight = "'a0' binding 0, 'a1' binding 0, 'a2' binding 0, 'a3' binding 0, 'a4' binding 0, 'a5' binding 0, 'a6' binding 0, 'a7' binding 0";

    // Contexts with their actions, an action, then calls with what it reads after each.
    [Theory]
    [InlineData("jump key:Space", "jump", "set jump 0 key:W", "idle", "reset jump 0", "idle", "+W", "idle", "+Space", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 0 none", "idle", "reset jump 0", "idle", "+Space", "held +1")]
    [InlineData("save key:Lctrl key:S", "save", "set save 0 key:K", "idle", "reset save 0", "idle", "+S", "idle", "-S +Lctrl", "idle", "+S", "held +1")]
    [InlineData("move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up key:J", "0 0", "set move 0 Down key:K", "0 0", "reset move 0 Up", "0 0", "+J", "0 0", "+W", "0 -1", "-W +K", "0 1")]

    // An added binding goes, and the next one takes its place. In the middle it leaves a gap, and the ones after it stay.
    [InlineData("jump key:Space", "jump", "set jump 1 key:W", "idle", "reset jump 1", "idle", "+W", "idle", "set jump 1 key:J", "idle", "+J", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 1 key:W", "idle", "set jump 2 key:J", "idle", "set jump 3 key:K", "idle", "reset jump 2", "idle", "+J", "idle", "+W", "held +1", "-W", "idle -", "+K", "held +1", "-K", "idle -", "set jump 4 key:L", "idle -", "+L", "held +1")]

    // All of them, for either action.
    [InlineData("jump key:Space; run key:R", "jump", "set jump 0 key:W", "idle", "set jump 1 key:J", "idle", "set run 0 key:L", "idle", "reset", "idle", "+W +J", "idle", "+Space", "held +1")]
    [InlineData("jump key:Space; run key:R", "run", "set jump 0 key:W", "idle", "set run 0 key:L", "idle", "reset", "idle", "+L", "idle", "+R", "held +1")]

    // Nothing to take back: a slot that nobody has changed, the one behind the last, and all of none.
    [InlineData("jump key:Space", "jump", "+Space", "held +1", "reset jump 0", "held +1", "", "held", "reset jump 1", "held", "", "held", "reset", "held", "", "held", "-Space", "idle -")]

    // What is held: the changed control, the map's, one that is both, and that of an added binding.
    [InlineData("jump key:Space", "jump", "set jump 0 key:W", "idle", "+W", "held +1", "reset jump 0", "held +1", "", "idle -", "-W +W", "idle", "+Space", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 0 key:W", "idle", "+Space", "idle", "reset jump 0", "idle", "", "idle", "-Space +Space", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 0 key:Space", "idle", "+Space", "held +1", "reset jump 0", "held +1", "", "held", "-Space", "idle -")]
    [InlineData("jump key:Space", "jump", "set jump 1 key:W", "idle", "+W", "held +1", "reset jump 1", "held +1", "", "idle -", "", "idle", "+Space", "held +1")]
    [InlineData("jump key:Space", "jump", "set jump 1 key:W", "idle", "set jump 2 key:J", "idle", "+J", "held +1", "reset jump 1", "held +1", "", "held", "-J", "idle -")]
    [InlineData("jump key:Space", "jump", "set jump 0 key:W", "idle", "+W", "held +1", "reset", "held +1", "", "idle -", "", "idle")]

    // Another action goes on.
    [InlineData("jump key:Space; run key:W", "run", "set jump 0 key:W", "idle", "+W", "held +1", "reset jump 0", "held +1", "", "held", "-W", "idle -")]
    [InlineData("jump key:Space; run key:R", "run", "set jump 0 key:W", "idle", "+R", "held +1", "reset", "held +1", "", "held", "-R", "idle -")]
    public void Reset_RestoresTheDefault(string map, string action, params string[] callsAndReads) =>
        new ButtonRig(Parse($"game: {map}")).AssertFrames(action, callsAndReads);

    // The gaps count as long as a changed binding comes after them.
    [Fact]
    public void Reset_LastAddedBinding_TakesTheGapsWithIt()
    {
        ButtonRig rig = new(Parse("game: jump key:Space"));
        Call("set jump 1 key:W", "set jump 2 key:J", "set jump 3 key:K", "reset jump 1", "reset jump 2");
        AssertLast("5", "4");

        // A gap has no change to take back, and an added binding without a control is a change.
        Call("reset jump 2", "set jump 1 none");
        AssertLast("5", "4");

        Call("reset jump 3");
        AssertLast("3", "2");

        Call("reset jump 1");
        AssertLast("2", "1");
        Call("set jump 1 key:L");
        rig.AssertFrames("jump", "+W +J +K", "idle", "+L", "held +1");

        void Call(params string[] calls) => Array.ForEach(calls, rig.Call);

        void AssertLast(string refused, string last) => Assert.Contains(
            $"expected 0 to {last} ",
            Assert.Throws<ArgumentException>(() => rig.Call($"set jump {refused} key:R")).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Reset_DuringARebind_LeavesTheOperation()
    {
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"));
        rig.Call("set run 0 key:L");
        rig.Call("set run 1 key:M");
        rig.Call("listen jump");
        rig.Call("reset run 1");
        Assert.Equal(RebindState.Listening, rig.Rebind!.State);
        rig.AssertFrames("run", "+L", "idle");

        rig.Call("reset");

        Assert.Equal((RebindState.Completed, InputControl.ForKey(Scancode.L)), (rig.Rebind.State, rig.Rebind.Control));
        rig.AssertFrames("run", "", "idle", "-L +L", "idle", "+R", "held +1");
    }

    // What the log names as dropped, a map, an action, then calls with what it reads after each.
    [Theory]

    // The same map, and one whose binding has another control and a modifier.
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:W", "idle", "set jump 1 key:J", "idle", "map game: jump key:Space", "idle", "+Space", "idle", "+W", "held +1", "-W", "idle -", "+J", "held +1")]
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:W", "idle", "map game: jump key:Lctrl key:Up", "idle", "+W", "idle", "-W +Lctrl +Up", "idle", "+W", "held +1")]
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:W", "idle", "map menu: ok key:O | game: run key:R; jump key:Up", "idle", "+Up", "idle", "+W", "held +1")]
    [InlineData("", "move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up key:J", "0 0", "map game: move axis2d=key:Up,key:Down,key:Left,key:Right", "0 0", "+Up", "0 0", "+J", "0 -1", "-J +Down", "0 1")]
    [InlineData("", "look vector2=mouse-delta:X,mouse-delta:Y", "look", "set look 0 X mouse-delta:Y", "0 0", "map game: look vector2=mouse-wheel:X,mouse-wheel:Y", "0 0", "move=3,4 wheel=1,2", "4 2")]

    // Past the bindings of the new map, with one between that has no control and counts.
    [InlineData("", "jump key:Space or key:Up or key:Down", "jump", "set jump 2 key:W", "idle", "map game: jump key:Space", "idle", "+Up +Down", "idle", "+W", "held +1", "-W", "idle -", "set jump 3 key:J", "idle -", "+J", "held +1")]
    [InlineData("", "jump " + RebindApplyTests.Sixteen, "jump", "set jump 15 key:W", "idle", "map game: jump key:Space", "idle", "+W", "held +1")]
    [InlineData("", "turn mouse-wheel:Y or key:T", "turn", "set turn 1 mouse-delta:X", "0", "map game: turn mouse-wheel:Y", "0", "move=3,4", "3")]

    // An added binding, where the new map has one of its own. That comes back with a reset.
    [InlineData("", "jump key:Space", "jump", "set jump 1 key:W", "idle", "map game: jump key:Space or key:Up", "idle", "+Up", "idle", "+W", "held +1", "-W -Up", "idle -", "reset jump 1", "idle -", "+Up", "held +1")]

    // The control that the first map has there, or the second, and none, also past the bindings of the new map.
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:W", "idle", "map game: jump key:W", "idle", "map game: jump key:Up", "idle", "+Up", "idle", "+W", "held +1")]
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:Space", "idle", "map game: jump key:Up", "idle", "+Up", "idle", "+Space", "held +1")]
    [InlineData("", "jump key:Space", "jump", "set jump 0 none", "idle", "map game: jump key:Up", "idle", "+Up +Space", "idle")]
    [InlineData("", "jump key:Space or key:Up", "jump", "set jump 1 none", "idle", "map game: jump key:Space", "idle", "set jump 2 key:W", "idle", "+W", "held +1")]

    // What is held starts over, as with every map.
    [InlineData("", "jump key:Space", "jump", "set jump 0 key:W", "idle", "+W", "held +1", "map game: jump key:Space", "idle", "", "idle", "-W +W", "held +1")]

    // Dropped for good: the action is missing, and is back later.
    [InlineData("'run' binding 0", "jump key:Space; run key:R", "run", "set run 0 key:L", "idle", "map game: jump key:Space", "idle", "map game: jump key:Space; run key:R", "idle", "+L", "idle", "+R", "held +1")]

    // The control is now the binding's own modifier, or not the sort that the part of a Vector2 has.
    [InlineData("'save' binding 0", "save key:Lctrl key:S", "save", "set save 0 key:K", "idle", "map game: save key:K key:S", "idle", "+K", "idle", "+S", "held +1")]
    [InlineData("'look' binding 0 part X", "look vector2=mouse-delta:X,mouse-delta:Y", "look", "set look 0 X mouse-wheel:X", "0 0", "map game: look vector2=mouse-position:X,mouse-position:Y", "0 0", "move=3,4", "30 40")]

    // The binding is another composite, simple, or no longer simple.
    [InlineData("'move' binding 0 part Up", "move axis2d=key:W,key:S,key:A,key:D", "move", "set move 0 Up key:J", "0 0", "map game: move vector2=mouse-delta:X,mouse-delta:Y", "0 0", "+J move=3,4", "3 4")]
    [InlineData("'steer' binding 0 part Positive", "steer axis1d=key:A,key:D", "steer", "set steer 0 Positive key:J", "0", "map game: steer mouse-wheel:Y", "0", "+J", "0", "wheel=0,2", "2")]
    [InlineData("'steer' binding 0", "steer mouse-wheel:Y", "steer", "set steer 0 key:J", "0", "map game: steer axis1d=key:A,key:D", "0", "+J", "0", "+D", "1")]

    // Past the bindings of the new map, where only a simple one can be added.
    [InlineData("'move' binding 1 part Up", "move axis2d=key:W,key:S,key:A,key:D or axis2d=key:Up,key:Down,key:Left,key:Right", "move", "set move 1 Up key:J", "0 0", "map game: move axis2d=key:W,key:S,key:A,key:D", "0 0", "+J", "0 0", "+W", "0 -1")]
    [InlineData("'steer' binding 1 part Negative", "steer mouse-wheel:Y or axis1d=key:A,key:D", "steer", "set steer 1 Negative key:J", "0", "map game: steer mouse-wheel:Y", "0", "+J", "0", "wheel=0,2", "2")]

    // One among others, which stay.
    [InlineData("'b' binding 0", "a key:A; b key:B; c key:C", "a", "set a 0 key:J", "idle", "set b 0 key:K", "idle", "set c 0 key:L", "idle", "map game: a key:A; c key:C", "idle", "+A", "idle", "+J", "held +1")]
    [InlineData("'b' binding 0", "a key:A; b key:B; c key:C", "c", "set a 0 key:J", "idle", "set b 0 key:K", "idle", "set c 0 key:L", "idle", "map game: a key:A; c key:C", "idle", "+C", "idle", "+L", "held +1")]
    public void SetMap_KeepsWhatFits(string dropped, string map, string action, params string[] callsAndReads)
    {
        RecordingSink sink = new();

        new ButtonRig(Parse($"game: {map}"), sink: sink).AssertFrames(action, callsAndReads);

        Assert.Equal(dropped == "" ? [] : [Dropped(dropped)], sink.Entries);
    }

    [Theory]
    [InlineData(1, "'a0' binding 0")]
    [InlineData(8, FirstEight)]
    [InlineData(9, FirstEight + " and 1 more")]
    [InlineData(12, FirstEight + " and 4 more")]
    public void SetMap_ManyDropped_LogsOneLine(int count, string dropped)
    {
        RecordingSink sink = new();
        ButtonRig rig = new(Parse($"game: jump key:Space; {string.Join("; ", Enumerable.Range(0, count).Select(i => $"a{i} key:A"))}"), sink: sink);
        for (int i = 0; i < count; i++)
        {
            rig.Call($"set a{i} 0 key:W");
        }

        // Each keeps its place when it changes again, and on another map that it fits.
        rig.Call("set a0 0 key:J");
        rig.Service.SetMap(rig.Service.Map);
        rig.Call("map game: jump key:Space");
        rig.Call("map game: jump key:Space");

        Assert.Equal([Dropped(dropped)], sink.Entries);
    }

    // What SetBinding lets nobody make: a name that no map can have, and a simple binding of a 2D axis.
    [Theory]
    [InlineData("a\nb", 0, @"'a\u000Ab' binding 0")]
    [InlineData("move", 1, "'move' binding 1")]
    public void SetMap_ChangeOfNoSlot_IsDropped(string action, int binding, string dropped)
    {
        RecordingSink sink = new();
        ButtonRig rig = new(Parse("game: jump key:Space"), sink: sink);
        rig.Service.UseOverrides([new(action, binding, CompositePart.None, default)]);

        rig.Call("map game: jump key:Space; move axis2d=key:W,key:S,key:A,key:D");

        Assert.Equal([Dropped(dropped)], sink.Entries);
        _ = Assert.Single(rig.Service.Bindings.Contexts[0].Actions[1].Bindings);
    }

    // A map that is null, or has an action with another kind.
    [Fact]
    public void SetMap_Refused_KeepsTheChanges()
    {
        RecordingSink sink = new();
        ButtonRig rig = new(Parse("game: jump key:Space; run key:R"), sink: sink);
        rig.Call("set jump 0 key:W");
        rig.Call("set run 1 key:J");
        InputMapDefinition bindings = rig.Service.Bindings;

        _ = Assert.Throws<ArgumentNullException>(() => rig.Service.SetMap(null!));
        _ = Assert.Throws<InvalidOperationException>(() => rig.Call("map game: jump mouse-delta:X"));

        Assert.Same(bindings, rig.Service.Bindings);
        rig.Service.SetMap(rig.Service.Map);
        rig.AssertFrames("jump", "+Space", "idle", "+W", "held +1");
        rig.AssertFrames("run", "+J", "held +1");
        Assert.Empty(sink.Entries);
    }

    // The log is the last step: when it throws, everything else is done.
    [Fact]
    public void SetMap_LogThrows_NewMapIsInUse()
    {
        RecordingSink sink = new() { Failure = new InsufficientMemoryException() };
        InputMap first = Parse("chat text: jump key:Space; run key:R");
        InputMap second = Parse("chat text: jump key:Up");
        ButtonRig rig = new(first, sink: sink);
        rig.Call("set jump 1 key:W");
        rig.Call("set run 0 key:L");
        rig.Call("listen jump");
        rig.Frame(new InputBatch().Text("typed"));
        Assert.False(rig.Service.Text.IsEmpty);

        _ = Assert.Throws<InsufficientMemoryException>(() => rig.Service.SetMap(second));

        Assert.Same(second, rig.Service.Map);
        Assert.Equal(RebindState.Cancelled, rig.Rebind!.State);
        Assert.True(rig.Service.Text.IsEmpty);
        rig.AssertFrames("jump", "+Space", "idle", "+W", "held +1", "-W +Up", "held +1 -");

        // What was dropped is gone, and isn't logged again.
        rig.Service.SetMap(first);
        rig.AssertFrames("run", "+L", "idle", "+R", "held +1");
        _ = Assert.Single(sink.Entries);
    }

    // Frames with every way to hold a control, over slots that were changed, added, left without a control and reset. Then the
    // same after SetMap, which keeps the changes.
    [Fact]
    public void Frames_DoNotAllocate()
    {
        ButtonRig rig = new(Parse("game: ~jump key:Space or key:Up; zoom mouse-wheel:X+; steer axis1d=key:A,key:D; turn mouse-wheel:Y"));
        InputService service = rig.Service;
        InputBatch[] batches = [Keys("+W/w +E/w ~E/w wheel=1,2 move=3,4 +mouse:Left"), Keys("-E/w ~W/w -W/w -mouse:Left +J"), Keys("-J")];
        foreach (string call in (string[])["listen-keycode jump", "+W/w -W/w", "apply swap", "set jump 1 none", "set jump 2 mouse:Left", "set zoom 0 mouse-wheel:Y+", "set steer 0 Positive key:J", "set turn 0 mouse-delta:X",
            "set steer 0 Negative key:J", "reset steer 0 Negative", "set jump 3 key:J", "set jump 4 key:J", "reset jump 3", "reset jump 4"])
        {
            rig.Call(call);
        }

        ButtonAction jump = service.GetButton("jump");
        ButtonAction zoom = service.GetButton("zoom");
        Axis1DAction steer = service.GetAxis1D("steer");
        Axis1DAction turn = service.GetAxis1D("turn");
        AssertDoesNotAllocate();
        service.SetMap(service.Map);
        AssertDoesNotAllocate();

        void AssertDoesNotAllocate()
        {
            _ = Exercise(4);

            // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
            GC.Collect();
            long before = GC.GetAllocatedBytesForCurrentThread();

            (int presses, float amounts) = Exercise(1000);

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(0, allocated);

            // In a round: a press and two repeats of jump, two notches for zoom, and 1 and 3 from the axes.
            Assert.Equal((5000, 4000f), (presses, amounts));
        }

        (int Presses, float Amounts) Exercise(int rounds)
        {
            (int presses, float amounts) = (0, 0f);
            for (int i = 0; i < rounds; i++)
            {
                foreach (InputBatch batch in batches)
                {
                    service.BeginFrame(batch.Events, TimeSpan.Zero);
                    service.BeginFixedStep();
                    presses += service.Fixed.GetPressCount(jump) + service.Fixed.GetPressCount(zoom);
                    amounts += service.Fixed.GetValue(steer) + service.Frame.GetValue(turn);
                }
            }

            return (presses, amounts);
        }
    }

    private static string Dropped(string names) => $"Information Input: Dropped the changed bindings that input map 'map' can't take: {names}.";
}
