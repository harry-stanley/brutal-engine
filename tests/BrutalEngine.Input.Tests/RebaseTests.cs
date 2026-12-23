using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class RebaseTests
{
    // Every kind of control that can be held: as an action's own, as a modifier and in an axis.
    [Fact]
    public void HeldControls_AreMasked()
    {
        ButtonRig rig = new(Map(
            Button("fire", "key:Space"), Button("cut", "keycode:c"), Button("aim", "mouse:Left"), Button("save", "key:Lctrl key:S"),
            Axis("steer", "axis1d=key:A,key:Space"), Axis("drag", "mouse:Left mouse-delta:X")));
        rig.Frame(Keys("+Space/c +Lctrl move=3,4").Down(MouseButton.Left));
        rig.Service.BeginFixedStep();
        AssertBothViews(isDown: true, "held +1", "held +1", "held +1", "idle", "1", "3");

        rig.Service.Rebase();
        AssertBothViews(isDown: true, "idle", "idle", "idle", "idle", "0", "0");
        rig.Service.BeginFixedStep();
        AssertBothViews(isDown: true, "idle", "idle", "idle", "idle", "0", "0");
        rig.Frame("+S ~Space/c move=3,4");
        rig.Service.BeginFixedStep();
        AssertBothViews(isDown: true, "idle", "idle", "idle", "idle", "0", "0");

        // Their releases make no edge, and their next presses count.
        rig.Frame(Keys("-Space -Lctrl -S").Up(MouseButton.Left));
        rig.Service.BeginFixedStep();
        AssertBothViews(isDown: false, "idle", "idle", "idle", "idle", "0", "0");
        rig.Frame(Keys("+Space/c +Lctrl +S move=3,4").Down(MouseButton.Left));
        rig.Service.BeginFixedStep();
        AssertBothViews(isDown: true, "held +1", "held +1", "held +1", "held +1", "1", "3");

        void AssertBothViews(bool isDown, params string[] expected)
        {
            string[] names = ["fire", "cut", "aim", "save", "steer", "drag"];
            Assert.Equal(expected, names.Select(name => rig[name]));
            Assert.Equal(expected, names.Select(rig.Fixed));
            Assert.Equal(
                (isDown, isDown ? MouseButtons.Left : MouseButtons.None),
                (rig.Service.IsKeyDown(Scancode.Space), rig.Service.Mouse.Buttons));
        }
    }

    // All parts of a notch but one before the call, and the same again after it. 1/40 and 1/120 aren't exact in binary.
    [Theory]
    [InlineData(2, 1)]
    [InlineData(40, 1)]
    [InlineData(120, -1)]
    public void WheelFraction_IsDropped(int parts, int direction)
    {
        ButtonRig rig = new(Map(("next", [direction > 0 ? "mouse-wheel:Y+" : "mouse-wheel:Y-"])));
        InputBatch part = new InputBatch().Wheel(0, (float)direction / parts);
        for (int i = 1; i < parts; i++)
        {
            rig.Frame(part);
        }

        rig.Service.Rebase();

        for (int i = 1; i <= parts; i++)
        {
            rig.Frame(part);
            rig.Service.BeginFixedStep();
            string expected = i == parts ? "idle +1 -" : "idle";
            Assert.Equal((i, expected, expected), (i, rig["next"], rig.Fixed("next")));
        }
    }

    [Fact]
    public void Counters_Stay()
    {
        InputMap map = Map(("jump", ["key:Space"]));
        ButtonRig rig = new(map);
        InputService service = rig.Service;
        (InputView frame, InputView step) = (service.Frame, service.Fixed);
        service.Rebase();
        Assert.Equal((0, 0), (service.FrameCount, service.FixedStepCount));
        rig.AssertBothViews("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1", "step", "held +1 | held");

        service.Rebase();
        service.Rebase();

        Assert.Equal((1, 2), (service.FrameCount, service.FixedStepCount));
        Assert.Same(map, service.Map);
        Assert.Same(frame, service.Frame);
        Assert.Same(step, service.Fixed);
    }

    // The releases that the skip still owes come in the next frame, and take the masks off.
    [Fact]
    public void SkippedBatches_StillRelease()
    {
        ButtonRig rig = new(Map(("jump", ["key:Space"])));
        rig.AssertBothViews("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1");

        rig.Service.MarkBatchesSkipped();
        rig.Service.Rebase();

        Assert.True(rig.Service.IsKeyDown(Scancode.Space));
        rig.AssertBothViews("jump", "", "idle | idle", "step", "idle | idle");
        Assert.False(rig.Service.IsKeyDown(Scancode.Space));
        rig.AssertBothViews("jump", "+Space", "held +1 | idle", "step", "held +1 | held +1", "-Space", "idle - | held +1", "step", "idle - | idle -");
    }

    // Only a skipped batch can have held the event that gave the focus back.
    [Theory]
    [InlineData(false, "idle")]
    [InlineData(true, "held +1")]
    public void WithoutTheFocus_DoesNotGiveItBack(bool isSkipped, string expected)
    {
        ButtonRig rig = new(Map(("jump", ["key:Space"])));
        rig.Frame(new InputBatch().In(new(1)).Add(PlatformEventKind.WindowFocusLost));
        if (isSkipped)
        {
            rig.Service.MarkBatchesSkipped();
        }

        rig.Service.Rebase();

        rig.Frame("+Space");
        Assert.Equal(expected, rig["jump"]);
    }

    [Fact]
    public void OtherThread_ChangesNothing()
    {
        ButtonRig rig = new(Map(("jump", ["key:Space"])));
        rig.Frame("+Space");

        AssertRefusedOnAnotherThread(rig.Service.Rebase);

        rig.AssertBothViews("jump", "step", "held +1 | held +1");
    }

    // At the call, and in a step before the next frame, and through the processors.
    [Fact]
    public void Position_IsReadAtOnce()
    {
        InputMap map = Map(Axis("point", "vector2=mouse-position:X,mouse-position:Y scale=2,1"));
        ButtonRig rig = new(map);
        rig.AssertBothViews("point", "move=3,4", "60 40 | 0 0", "rebase", "60 40 | 60 40", "step", "60 40 | 60 40", "move=1,2", "20 20 | 60 40");

        rig.Service.SetMap(map);
        Assert.Equal(("20 20", "20 20"), (rig["point"], rig.Fixed("point")));
        rig.AssertBothViews("point", "step", "20 20 | 20 20", "", "20 20 | 20 20");

        rig.Service.SetMap(Map(Axis("height", "mouse-position:Y")));
        Assert.Equal(("0 0", "0 0"), (rig["point"], rig.Fixed("point")));
        Assert.Equal(("20", "20"), (rig["height"], rig.Fixed("height")));
    }

    [Fact]
    public void PendingEdgesAndAmounts_AreDropped() => AssertDropsWhatIsPending(service => service.Rebase());

    [Fact]
    public void SetMap_DropsPendingEdges() => AssertDropsWhatIsPending(service => service.SetMap(service.Map));

    private static void AssertDropsWhatIsPending(Action<InputService> call)
    {
        ButtonRig rig = new(Map(
            Button("jump", "key:Space"), Button("next", "mouse-wheel:Y+"), Button("half", "mouse-wheel:X+"),
            Axis("look", "vector2=mouse-delta:X,mouse-delta:Y"), Axis("zoom", "mouse-wheel:Y")));
        rig.Frame("+Space -Space wheel=1,1 move=3,4");
        rig.Service.BeginFixedStep();
        AssertFixed("idle +1 -", "idle +1 -", "idle +1 -", "3 4", "1");
        rig.Frame("+Space -Space wheel=0.5,1 move=3,4");

        call(rig.Service);

        AssertFixed("idle", "idle", "idle", "0 0", "0");
        rig.Service.BeginFixedStep();
        AssertFixed("idle", "idle", "idle", "0 0", "0");
        rig.Frame("+Space wheel=0.5,2 move=1,2");
        rig.Service.BeginFixedStep();
        AssertFixed("held +1", "idle +2 -", "idle", "1 2", "2");

        void AssertFixed(params string[] expected) =>
            Assert.Equal(expected, ((string[])["jump", "next", "half", "look", "zoom"]).Select(rig.Fixed));
    }
}
