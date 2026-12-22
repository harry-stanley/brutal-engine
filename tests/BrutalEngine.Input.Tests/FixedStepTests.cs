using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class FixedStepTests
{
    private const string Look = "vector2=mouse-delta:X,mouse-delta:Y";

    /// <summary>
    /// The rows of the table in section 3 of docs/design/input.md: the case, the action, and the calls, each with what the
    /// action reads after it in the frame's view and in that of the fixed steps.
    /// </summary>
    public static TheoryData<string, string, string[]> NoteTable => new()
    {
        { "press and release inside one frame, then one step", "jump",
            ["+Space -Space", "idle +1 - | idle", "step", "idle +1 - | idle +1 -"] },
        { "press, then several steps in the frame", "jump",
            ["+Space", "held +1 | idle", "step", "held +1 | held +1", "step", "held +1 | held", "step", "held +1 | held"] },
        { "press and release in a frame with zero steps", "jump",
            ["+Space -Space", "idle +1 - | idle", "+Space", "held +1 | idle", "step", "held +1 | held +2 -", "step", "held +1 | held"] },
        { "two frames, each a tap, with no step between", "jump",
            ["+Space -Space", "idle +1 - | idle", "+Space -Space", "idle +1 - | idle", "step", "idle +1 - | idle +2 -"] },
        { "held across frames", "jump",
            ["+Space", "held +1 | idle", "step", "held +1 | held +1", "", "held | held +1", "step", "held | held", "", "held | held"] },
        { "release then press again in one frame", "jump",
            ["+Space", "held +1 | idle", "step", "held +1 | held +1", "-Space +Space", "held +1 - | held +1", "step", "held +1 - | held +1 -"] },
        { "mouse delta over a frame with zero steps", "look",
            ["move=3,4", "3 4 | 0 0", "move=1,-6", "1 -6 | 0 0", "step", "1 -6 | 4 -2", "step", "1 -6 | 0 0", "", "0 0 | 0 0"] },
        { "Rebase while the key of a button is held, then steps in that frame", "jump",
            ["+Space", "held +1 | idle", "rebase", "idle | idle", "step", "idle | idle", "step", "idle | idle", "-Space", "idle | idle", "step", "idle | idle"] },
        { "a press and release still pending, then Rebase", "jump",
            ["+Space -Space", "idle +1 - | idle", "rebase", "idle | idle", "step", "idle | idle"] },
        { "repeats of a key held across Rebase", "menu",
            ["+Down", "held +1 | idle", "step", "held +1 | held +1", "rebase", "idle | idle", "~Down ~Down", "idle | idle", "step", "idle | idle"] },
        { "half a wheel notch before Rebase, half after", "next",
            ["wheel=0,0.5", "idle | idle", "rebase", "idle | idle", "wheel=0,0.5", "idle | idle", "step", "idle | idle"] },
        { "a key held across Rebase, released, then pressed again", "jump",
            ["+Space", "held +1 | idle", "rebase", "idle | idle", "-Space", "idle | idle", "+Space", "held +1 | idle", "step", "held +1 | held +1"] },
    };

    [Theory]
    [MemberData(nameof(NoteTable))]
    public void NoteTable_BothViews(string row, string action, string[] callsAndReads)
    {
        Assert.NotEmpty(row);
        ButtonRig rig = new(Map(
            Button("jump", "key:Space"), Button("menu", "key:Down") with { KeyRepeat = true }, Button("next", "mouse-wheel:Y+"), Axis("look", Look)));

        rig.AssertBothViews(action, callsAndReads);
    }

    // The step that gets the edges of a frame without steps gets those of its own frame too, whatever made them.
    [Fact]
    public void NoStepFrame_EdgesReachTheNextStepOnce()
    {
        ButtonRig rig = new(Map(
            Button("jump", "key:Space"), Button("menu", "key:Down") with { KeyRepeat = true }, Button("next", "mouse-wheel:Y+")));

        rig.Frame("+Space -Space +Down ~Down wheel=0,2");
        rig.Frame("+Space -Space ~Down ~Down wheel=0,1");
        AssertFixed("idle", "idle", "idle");
        rig.Service.BeginFixedStep();
        AssertFixed("idle +2 -", "held +4", "idle +3 -");
        rig.Service.BeginFixedStep();
        AssertFixed("idle", "held", "idle");
        rig.Frame("-Down");
        rig.Service.BeginFixedStep();
        AssertFixed("idle", "idle -", "idle");

        void AssertFixed(string jump, string menu, string next) =>
            Assert.Equal((jump, menu, next), (rig.Fixed("jump"), rig.Fixed("menu"), rig.Fixed("next")));
    }

    // Levels are in every step: a held button, a key in an axis and the mouse's position. Edges and movement in the first.
    [Fact]
    public void SeveralSteps_FirstGetsTheEdges()
    {
        ButtonRig rig = new(Map(
            Button("jump", "key:Space scale=0.75,1"), Axis("steer", "axis1d=key:A,key:Space"), Axis("look", Look),
            Axis("zoom", "mouse-wheel:Y"), Axis("point", "vector2=mouse-position:X,mouse-position:Y")));

        rig.Frame("+Space move=3,4 wheel=0,0.5");
        rig.Service.BeginFixedStep();
        AssertFixed("held +1 0.75", "1", "3 4", "0.5", "30 40");
        rig.Service.BeginFixedStep();
        AssertFixed("held 0.75", "1", "0 0", "0", "30 40");
        rig.Service.BeginFixedStep();
        AssertFixed("held 0.75", "1", "0 0", "0", "30 40");
        rig.Frame();
        rig.Service.BeginFixedStep();
        AssertFixed("held 0.75", "1", "0 0", "0", "30 40");

        void AssertFixed(params string[] expected) =>
            Assert.Equal(expected, ((string[])["jump", "steer", "look", "zoom", "point"]).Select(rig.Fixed));
    }

    // Each frame moves by 0.125, which is inside the dead zone, and four of them by 0.5, which the dead zone keeps. The scale
    // of the action would show a second run.
    [Theory]
    [InlineData("mouse-delta:X deadzone=0.25,0.75", "1")]
    [InlineData("mouse-wheel:X deadzone=0.25,0.75", "1")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y deadzone=0.25,0.75", "1 0")]
    public void DeltaAxis_ProcessorsRunOnTheSum(string binding, string expected)
    {
        ButtonRig rig = new(Map(Axis("axis", binding) with { Processors = Processors("scale=2,2") }));
        string zero = expected == "1" ? "0" : "0 0";

        string[] frames = [.. Enumerable.Repeat("move=0.125,0 wheel=0.125,0", 4).SelectMany(frame => (string[])[frame, $"{zero} | {zero}"])];
        rig.AssertBothViews("axis", [.. frames, "step", $"{zero} | {expected}", "step", $"{zero} | {zero}"]);
    }

    // At the step the modifier is as the last batch left it, whatever it was when the mouse moved.
    [Fact]
    public void Modifiers_AreReadAtTheStep()
    {
        ButtonRig rig = new(Map(Axis("drag", "key:Lctrl mouse-delta:X")));

        rig.AssertBothViews(
            "drag",
            "+Lctrl move=3,0", "3 | 0", "-Lctrl", "0 | 0", "step", "0 | 0",
            "move=3,0", "0 | 0", "+Lctrl", "0 | 0", "step", "0 | 3");
    }

    [Fact]
    public void BeforeTheFirstFrame_StepsReportNothing()
    {
        ButtonRig rig = new(Map(Button("jump", "key:Space"), Axis("look", Look)));
        InputView view = rig.Service.Fixed;
        Assert.Equal((0, "idle"), (rig.Service.FixedStepCount, rig.Fixed("jump")));

        rig.AssertBothViews("jump", "step", "idle | idle", "step", "idle | idle");
        Assert.Equal((0, 2, "0 0"), (rig.Service.FrameCount, rig.Service.FixedStepCount, rig.Fixed("look")));

        rig.AssertBothViews("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1");
        Assert.Equal((1, 3), (rig.Service.FrameCount, rig.Service.FixedStepCount));
        Assert.Same(view, rig.Service.Fixed);
        Assert.NotSame(view, rig.Service.Frame);
    }

    [Fact]
    public void SetMap_StartsBothViewsOver()
    {
        InputMap map = Map(Button("jump", "key:Space"), Axis("look", Look));
        ButtonRig rig = new(map);
        rig.Frame("+Space move=3,4");
        rig.Service.BeginFixedStep();
        InputView view = rig.Service.Fixed;

        rig.Service.SetMap(map);

        Assert.Equal(("idle", "0 0"), (rig.Fixed("jump"), rig.Fixed("look")));
        Assert.Same(view, rig.Service.Fixed);
        rig.Frame("-Space +Space move=1,2");
        rig.Service.BeginFixedStep();
        Assert.Equal(("held +1", "1 2"), (rig.Fixed("jump"), rig.Fixed("look")));
        Assert.Equal(2, rig.Service.FixedStepCount);
    }

    [Fact]
    public void BeginFrame_Refused_ChangesNoStep()
    {
        ButtonRig rig = new(Map(Button("jump", "key:Space"), Axis("look", Look)));
        rig.Frame("+Space move=3,4");

        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            rig.Service.BeginFrame(Keys("-Space move=1,2").Events, TimeSpan.FromTicks(-1)));

        rig.Service.BeginFixedStep();
        Assert.Equal(("held +1", "3 4"), (rig.Fixed("jump"), rig.Fixed("look")));
    }

    [Fact]
    public void BeginFixedStep_OtherThread_ChangesNothing()
    {
        ButtonRig rig = new(Map(Button("jump", "key:Space"), Axis("look", Look)));
        rig.Frame("+Space move=3,4");

        AssertRefusedOnAnotherThread(rig.Service.BeginFixedStep);

        Assert.Equal((0, "idle"), (rig.Service.FixedStepCount, rig.Fixed("jump")));
        rig.Service.BeginFixedStep();
        Assert.Equal((1, "held +1", "3 4"), (rig.Service.FixedStepCount, rig.Fixed("jump"), rig.Fixed("look")));
    }

    [Fact]
    public void Counts_StopAtTheMaximum()
    {
        ButtonRig rig = new(Map(("next", ["mouse-wheel:Y+"])));

        rig.AssertBothViews(
            "next",
            "wheel=0,1e30", "idle +2147483647 - | idle", "wheel=0,1e30", "idle +2147483647 - | idle",
            "step", "idle +2147483647 - | idle +2147483647 -", "wheel=0,1", "idle +1 - | idle +2147483647 -",
            "step", "idle +1 - | idle +1 -");
    }

    // What the service releases itself waits for a step like any other release.
    [Theory]
    [InlineData(PlatformEventKind.WindowFocusLost)]
    [InlineData(PlatformEventKind.WindowRestored)]
    [InlineData(null)]
    public void ReleasedByTheService_ReachesOneStep(PlatformEventKind? cause)
    {
        ButtonRig rig = new(Map(("jump", ["key:Space"])));
        rig.AssertBothViews("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1");
        if (cause is null)
        {
            rig.Service.MarkBatchesSkipped();
        }

        rig.Frame(cause is { } kind ? new InputBatch().In(new(1)).Add(kind) : new());

        rig.AssertBothViews("jump", "", "idle | held +1", "step", "idle | idle -", "step", "idle | idle");
    }

    // Every read on both views, over every kind of edge, delta and level, with 0 to 3 steps in a frame and a rebase after every
    // tenth, while a key is held. Every other one comes after a frame without a step, whose edges are still pending.
    [Fact]
    public void FramesAndSteps_DoNotAllocate()
    {
        ButtonRig rig = new(Map(
            Button("jump", "key:Space"), Button("menu", "key:Down") with { KeyRepeat = true }, Button("next", "mouse-wheel:Y+"),
            Button("aim", "key:W"), Axis("steer", "axis1d=key:A,key:W"), Axis("zoom", "mouse-wheel:Y scale=2,2"), Axis("look", $"{Look} normalize"),
            Axis("point", "vector2=mouse-position:X,mouse-position:Y")));
        InputService service = rig.Service;
        ButtonAction[] buttons = [.. ((string[])["jump", "menu", "next", "aim"]).Select(service.GetButton)];
        Axis1DAction[] axes = [.. ((string[])["steer", "zoom"]).Select(service.GetAxis1D)];
        Axis2DAction[] axes2D = [.. ((string[])["look", "point"]).Select(service.GetAxis2D)];
        InputBatch batch = Keys("-W +Space -Space +Down ~Down -Down wheel=0,1.5 move=3,4 +W");
        _ = Exercise(4);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        (long presses, long fixedPresses, double checksum) = Exercise(1000);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // A frame has 4 presses by keys. It has 1 or 2 notches in turn, starting over with 1 after a rebase: 1,499 in all. The
        // fixed steps get as many, but for the 50 frames before a rebase that had no step: 1 notch in the first, 2 in the others.
        Assert.Equal((4000 + 1499, 4000 + 1499 - (50 * 4) - 99), (presses, fixedPresses));
        Assert.True(checksum > 0);

        (long Presses, long FixedPresses, double Checksum) Exercise(int frames)
        {
            (long presses, long fixedPresses, double checksum) = (0, 0, 0);
            for (int i = 1; i <= frames; i++)
            {
                service.BeginFrame(batch.Events, TimeSpan.Zero);
                presses += Read(service.Frame, ref checksum);
                for (int step = i % 4; step < 3; step++)
                {
                    service.BeginFixedStep();
                    fixedPresses += Read(service.Fixed, ref checksum);
                }

                if (i % 10 == 7)
                {
                    service.Rebase();
                    presses += Read(service.Frame, ref checksum);
                    fixedPresses += Read(service.Fixed, ref checksum);
                }
            }

            return (presses, fixedPresses, checksum + service.FixedStepCount);
        }

        long Read(InputView view, ref double checksum)
        {
            long presses = 0;
            foreach (ButtonAction button in buttons)
            {
                presses += view.WasPressed(button) ? view.GetPressCount(button) : 0;
                checksum += (view.IsPressed(button) ? 1 : 0) + (view.WasReleased(button) ? 1 : 0) + view.GetMagnitude(button);
            }

            foreach (Axis1DAction axis in axes)
            {
                checksum += view.GetValue(axis);
            }

            foreach (Axis2DAction axis in axes2D)
            {
                checksum += view.GetValue(axis).Length() + (int)view.Kind;
            }

            return presses;
        }
    }
}
