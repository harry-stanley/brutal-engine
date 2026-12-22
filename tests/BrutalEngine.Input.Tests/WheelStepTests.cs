using System;
using System.Globalization;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class WheelStepTests
{
    private static readonly string[] _directions = ["X+", "X-", "Y+", "Y-"];

    // Each frame's wheel amount along the control's axis, then what an action of the control reads after it. A flipped event
    // turns an amount of 0 into -0. A sum of 1023/1024 is a notch and leaves nothing, and the next smaller float isn't one.
    [Theory]
    [InlineData("Y+", "0.5", "idle", "0.25", "idle", "0.25", "idle +1 -", "", "idle", "0.75", "idle", "0.25", "idle +1 -")]
    [InlineData("Y+", "1", "idle +1 -", "3", "idle +3 -", "2.75", "idle +2 -", "0.5", "idle +1 -", "0.75", "idle +1 -")]
    [InlineData("Y+", "0.75", "idle", "-0.25", "idle", "0.25", "idle", "0.75", "idle +1 -")]
    [InlineData("Y+", "0.5", "idle", "0", "idle", "0.5", "idle +1 -")]
    [InlineData("Y+", "0.5", "idle", "-0", "idle", "0.5", "idle +1 -")]
    [InlineData("Y+", "0.99", "idle", "0.01", "idle +1 -")]
    [InlineData("Y+", "0.9990234375", "idle +1 -", "0.9990234", "idle")]
    [InlineData("Y-", "0.9990234375", "idle", "-0.9985", "idle", "-0.5", "idle +1 -")]
    [InlineData("Y-", "-0.9990233", "idle", "-0.001", "idle +1 -", "-2.9995", "idle +3 -")]
    [InlineData("Y+", "0.5 0.5 0.25 0.5", "idle +1 -", "0.25", "idle +1 -")]
    [InlineData("Y-", "-1", "idle +1 -", "-0.5", "idle", "0.25", "idle", "-0.5", "idle", "-0.5", "idle +1 -")]
    [InlineData("Y-", "-2.25", "idle +2 -", "-0.75", "idle +1 -", "5", "idle")]
    [InlineData("X+", "0.5", "idle", "0.75", "idle +1 -", "-1", "idle", "1", "idle +1 -")]
    [InlineData("X-", "-0.5", "idle", "-0.75", "idle +1 -", "1", "idle", "-1", "idle +1 -")]
    public void Notches_FromFractions(string direction, params string[] framesAndReads)
    {
        ButtonRig rig = new(Map(("step", [$"mouse-wheel:{direction}"])));

        for (int i = 0; i < framesAndReads.Length; i += 2)
        {
            InputBatch batch = new();
            foreach (string text in framesAndReads[i].Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                float amount = float.Parse(text, CultureInfo.InvariantCulture);
                _ = direction[0] == 'X' ? batch.Wheel(amount, 0) : batch.Wheel(0, amount);
            }

            rig.Frame(batch);
            Assert.Equal((i, framesAndReads[i + 1]), (i, rig["step"]));
        }
    }

    // Ten notches up, then ten down, an event per frame. Parts such as 1/120 aren't exact in binary, and 120 of them add up to
    // less than 1.
    [Theory]
    [InlineData(15)]
    [InlineData(40)]
    [InlineData(120)]
    public void Notches_FromEqualParts(int parts)
    {
        ButtonRig rig = new(Map(("next", ["mouse-wheel:Y+"]), ("last", ["mouse-wheel:Y-"])));
        InputBatch up = new InputBatch().Wheel(0, 1f / parts);
        InputBatch down = new InputBatch().Wheel(0, -1f / parts);

        for (int i = 1; i <= 20 * parts; i++)
        {
            bool isUp = i <= 10 * parts;
            string read = i % parts == 0 ? "idle +1 -" : "idle";
            rig.Frame(isUp ? up : down);
            Assert.Equal((i, isUp ? read : "idle", isUp ? "idle" : read), (i, rig["next"], rig["last"]));
        }
    }

    [Theory]
    [InlineData(1f, 0f, "X+")]
    [InlineData(-1f, 0f, "X-")]
    [InlineData(0f, 1f, "Y+")]
    [InlineData(0f, -1f, "Y-")]
    [InlineData(-1f, 1f, "X- Y+")]
    [InlineData(0.5f, 0.5f, "")]
    public void Notch_DrivesItsDirection(float x, float y, string driven)
    {
        ButtonRig rig = new(Map([.. _directions.Select(direction => (direction.ToLowerInvariant().Replace('+', 'p'), (string[])[$"mouse-wheel:{direction}"]))]));

        rig.Frame(new InputBatch().Wheel(x, y));

        Assert.Equal(
            _directions.Select(direction => driven.Split(' ').Contains(direction) ? "idle +1 -" : "idle"),
            _directions.Select(direction => rig[direction.ToLowerInvariant().Replace('+', 'p')]));
    }

    [Theory]
    [InlineData(1e30f)]
    [InlineData(float.MaxValue)]
    public void HugeAmount_Saturates(float amount)
    {
        ButtonRig rig = new(Map(("next", ["mouse-wheel:Y+"]), ("last", ["mouse-wheel:Y-"])));

        // Nothing is left of the amount for the next notch, and a count at its maximum stays there.
        rig.Frame(new InputBatch().Wheel(0, 0.5f).Wheel(0, amount).Wheel(0, 2));
        Assert.Equal(("idle +2147483647 -", "idle"), (rig["next"], rig["last"]));
        rig.Frame(new InputBatch().Wheel(0, 0.5f));
        Assert.Equal("idle", rig["next"]);
        rig.Frame(new InputBatch().Wheel(0, -amount));
        Assert.Equal(("idle", "idle +2147483647 -"), (rig["next"], rig["last"]));
    }

    // In the order of the events: the notch counts while the modifier is down.
    [Fact]
    public void Notch_WithModifier()
    {
        ButtonRig rig = new(Map(("zoom", ["key:Lctrl mouse-wheel:Y+"]), ("grab", ["mouse-wheel:Y+ key:G"])));

        AssertNotch(new InputBatch().Wheel(0, 1).Down(Scancode.Lctrl), "idle", "idle");
        AssertNotch(new InputBatch().Wheel(0, 1).Up(Scancode.Lctrl), "idle +1 -", "idle");
        AssertNotch(new InputBatch().Wheel(0, 1).Down(Scancode.G), "idle", "idle");
        AssertNotch(new InputBatch().Wheel(0, 2).Up(Scancode.G), "idle", "idle +2 -"); // a notch as the modifier

        void AssertNotch(InputBatch batch, string zoom, string grab)
        {
            rig.Frame(batch);
            Assert.Equal((zoom, grab), (rig["zoom"], rig["grab"]));
        }
    }

    [Fact]
    public void Notch_WhileHeld_NoEdge()
    {
        ButtonRig rig = new(Map(
            ("next", ["key:Space", "mouse-wheel:Y+"]),
            ("half", ["key:Space scale=0.25,1", "mouse-wheel:Y+"]),
            ("weak", ["key:Space scale=0.25,1", "mouse-wheel:Y+ scale=0.4,1"])));

        rig.Frame("+Space");
        Assert.Equal(("held +1", "idle 0.25", "idle 0.25"), (rig["next"], rig["half"], rig["weak"]));

        // The second action is below its threshold, so the notch presses it, and it reads what the key makes of it again.
        rig.Frame(new InputBatch().Wheel(0, 2));
        Assert.Equal(("held", "idle +2 0.25 -", "idle 0.25"), (rig["next"], rig["half"], rig["weak"]));
        rig.Frame(new InputBatch().Up(Scancode.Space).Wheel(0, 1));
        Assert.Equal(("idle +1 -", "idle +1 -", "idle"), (rig["next"], rig["half"], rig["weak"]));
    }

    [Theory]
    [InlineData("mouse-wheel:Y+", "0")]
    [InlineData("axis1d=mouse-wheel:Y-,mouse-wheel:Y+", "0")]
    [InlineData("axis1d=mouse-wheel:Y-,key:D", "1")]
    [InlineData("axis2d=mouse-wheel:Y+,mouse-wheel:Y-,key:A,key:D", "1 0")]
    [InlineData("mouse-wheel:Y+ mouse-delta:X", "0")]
    [InlineData("mouse-wheel:Y", "1")]
    public void Notch_InComposite_ReadsZero(string binding, string expected)
    {
        ButtonRig rig = new(Map(Axis("axis", binding), Button("step", "mouse-wheel:Y+")));

        rig.Frame(new InputBatch().Down(Scancode.D).Motion(5, 0).Wheel(0, 1));

        Assert.Equal((expected, "idle +1 -"), (rig["axis"], rig["step"]));
    }

    [Fact]
    public void SetMap_ForgetsThePartOfANotch()
    {
        InputMap map = Map(("next", ["mouse-wheel:Y+"]));
        ButtonRig rig = new(map);
        rig.Frame(new InputBatch().Wheel(0, 0.75f));

        rig.Service.SetMap(map);

        rig.Frame(new InputBatch().Wheel(0, 0.75f));
        Assert.Equal("idle", rig["next"]);
        rig.Frame(new InputBatch().Wheel(0, 0.25f));
        Assert.Equal("idle +1 -", rig["next"]);
    }

    [Fact]
    public void WithoutTheFocus_NothingIsGathered()
    {
        ButtonRig rig = new(Map(("next", ["mouse-wheel:Y+"])));
        InputBatch batch = new InputBatch().In(new(1)).Wheel(0, 0.5f).Add(PlatformEventKind.WindowFocusLost).Wheel(0, 0.75f);

        rig.Frame(batch.Add(PlatformEventKind.WindowFocusGained).Wheel(0, 0.25f));
        Assert.Equal("idle", rig["next"]);
        rig.Frame(new InputBatch().Wheel(0, 0.25f));
        Assert.Equal("idle +1 -", rig["next"]);
    }
}
