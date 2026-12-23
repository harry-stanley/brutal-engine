using System;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class BindingOverrideTests
{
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

    // Frames with every way to hold a control, over slots that were changed, added, left without a control and reset.
    [Fact]
    public void Frames_DoNotAllocate()
    {
        ButtonRig rig = new(Parse("game: ~jump key:Space or key:Up; zoom mouse-wheel:X+; steer axis1d=key:A,key:D; turn mouse-wheel:Y"));
        InputService service = rig.Service;
        InputBatch[] batches = [Keys("+W/w +E/w ~E/w wheel=1,2 move=3,4 +mouse:Left"), Keys("-E/w ~W/w -W/w -mouse:Left +J"), Keys("-J")];
        foreach (string call in (string[])["set jump 0 keycode:w", "set jump 1 none", "set jump 2 mouse:Left", "set zoom 0 mouse-wheel:Y+", "set steer 0 Positive key:J", "set turn 0 mouse-delta:X",
            "set steer 0 Negative key:J", "reset steer 0 Negative", "set jump 3 key:J", "set jump 4 key:J", "reset jump 3", "reset jump 4"])
        {
            rig.Call(call);
        }

        ButtonAction jump = service.GetButton("jump");
        ButtonAction zoom = service.GetButton("zoom");
        Axis1DAction steer = service.GetAxis1D("steer");
        Axis1DAction turn = service.GetAxis1D("turn");
        _ = Exercise(4);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        (int presses, float amounts) = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // In a round: a press and two repeats of jump, two notches for zoom, and 1 and 3 from the axes.
        Assert.Equal((5000, 4000f), (presses, amounts));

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
}
