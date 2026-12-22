using System;
using System.Linq;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed class AxisActionTests
{
    // The parts in the order of their enum: negative and positive, then up, down, left and right.
    private const string Steer = "axis1d=key:A,key:D";
    private const string Move = "axis2d=key:W,key:S,key:A,key:D";

    [Theory]
    [InlineData("key:A", "+A", "1")]
    [InlineData("keycode:a", "+A/a", "1")]
    [InlineData(Steer, "+A", "-1")]
    [InlineData(Steer, "+D", "1")]
    [InlineData(Steer, "+A +D", "0")]
    [InlineData(Move, "+W", "0 -1")]
    [InlineData(Move, "+S", "0 1")]
    [InlineData(Move, "+A", "-1 0")]
    [InlineData(Move, "+D", "1 0")]
    [InlineData(Move, "+W +S", "0 0")]
    [InlineData(Move, "+A +D", "0 0")]
    [InlineData(Move, "+W +A", "-1 -1")]
    [InlineData(Move, "+W +D", "1 -1")]
    [InlineData(Move, "+S +A", "-1 1")]
    [InlineData(Move, "+S +D", "1 1")]
    [InlineData(Move, "+W +S +A +D", "0 0")]
    [InlineData(Move, "+W +S +D", "1 0")]
    public void Composites_FollowTheConvention(string binding, string keys, string expected)
    {
        InputBinding parsed = Binding(binding);
        InputBinding reordered = parsed with { Parts = [.. parsed.Parts.Reverse()] };
        InputActionDefinition action = Axis("axis", binding);
        ButtonRig rig = new(Map(action, action with { Name = "reordered", Bindings = [reordered] }));
        string idle = expected.Contains(' ', StringComparison.Ordinal) ? "0 0" : "0";

        rig.AssertFrames("axis", "", idle, keys, expected, "", expected);
        Assert.Equal(expected, rig["reordered"]);
        rig.AssertFrames("axis", keys.Replace('+', '-'), idle);
    }

    // Two motion and two wheel events in the first frame, and none in the second.
    [Theory]
    [InlineData("mouse-delta:X", "5", "0")]
    [InlineData("mouse-delta:Y", "10", "0")]
    [InlineData("mouse-wheel:X", "1.25", "0")]
    [InlineData("mouse-wheel:Y", "-2.5", "0")]
    [InlineData("mouse-position:X", "30", "30")]
    [InlineData("mouse-position:Y", "40", "40")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y", "5 10", "0 0")]
    [InlineData("vector2=mouse-wheel:Y,mouse-delta:X", "-2.5 5", "0 0")]
    [InlineData("vector2=mouse-position:X,mouse-position:Y", "30 40", "30 40")]
    [InlineData("vector2=mouse-position:Y,mouse-position:X", "40 30", "40 30")]
    public void MouseControls_ReadSumsAndPosition(string binding, string expected, string next)
    {
        ButtonRig rig = new(Map(Axis("axis", binding)));

        rig.Frame(new InputBatch().Motion(1, 2, 10, 20).Wheel(0.25f, -0.5f).Motion(4, 8, 30, 40).Wheel(1, -2));
        Assert.Equal(expected, rig["axis"]);
        rig.Frame();
        Assert.Equal(next, rig["axis"]);
    }

    [Theory]
    [InlineData("mouse-delta:X", "3")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y", "3 4")]
    public void Modifiers_AreReadAfterTheLastEvent(string binding, string expected)
    {
        ButtonRig rig = new(Map(Axis("axis", $"key:Lctrl key:Lshift {binding}")));
        string idle = expected == "3" ? "0" : "0 0";

        rig.Frame(Keys("+Lctrl +Lshift").Motion(3, 4).Up(Scancode.Lctrl));
        Assert.Equal(idle, rig["axis"]);
        rig.Frame(new InputBatch().Motion(3, 4).Down(Scancode.Lctrl));
        Assert.Equal(expected, rig["axis"]);
        rig.Frame(new InputBatch().Motion(3, 4).Up(Scancode.Lshift));
        Assert.Equal(idle, rig["axis"]);
    }

    // The dead zone takes 0.25 to 0, and leaves 1 at 1 for the scale after it.
    [Theory]
    [InlineData("scale=0.25,0.25 deadzone=0.25,0.75", "", "0")]
    [InlineData("deadzone=0.25,0.75 scale=0.25,0.25", "", "0.25")]
    [InlineData("scale=0.25,0.25", "deadzone=0.25,0.75", "0")]
    [InlineData("deadzone=0.25,0.75", "scale=0.25,0.25", "0.25")]
    [InlineData("", "scale=0.25,0.25 deadzone=0.25,0.75", "0")]
    [InlineData("", "deadzone=0.25,0.75 scale=0.25,0.25", "0.25")]
    public void Processors_RunInOrder(string ofBinding, string ofAction, string expected)
    {
        ButtonRig rig = new(Map(
            Axis("steer", $"{Steer} {ofBinding}") with { Processors = Processors(ofAction) },
            Axis("move", $"{Move} {ofBinding}") with { Processors = Processors(ofAction) }));

        rig.Frame("+D");

        Assert.Equal((expected, $"{expected} 0"), (rig["steer"], rig["move"]));
    }

    // Both keys are down in every row. Each binding of the second list would win or lose differently by its raw value, by
    // its signed value or, for a 2D one, by its larger component.
    [Theory]
    [InlineData("1", "key:A", "key:D")]
    [InlineData("1", "key:A scale=0.5,1", "key:D")]
    [InlineData("1", "key:A", "key:D scale=0.5,1")]
    [InlineData("-0.75", "key:A scale=0.5,1", "key:D scale=-0.75,1")]
    [InlineData("0.75", "key:A scale=-0.5,1", "key:D scale=0.75,1")]
    [InlineData("1", "key:A", "key:D invert=1,0")]
    [InlineData("-1", "key:A invert=1,0", "key:D")]
    [InlineData("0.75", "key:A scale=0.25,1", "key:D scale=0.75,1", "key:A scale=0.5,1")]
    [InlineData("0.75 0.75", "axis2d=key:W,key:A,key:S,key:Q", "axis2d=key:W,key:A,key:S,key:D scale=0.75,0.75")]
    [InlineData("0 1", "axis2d=key:W,key:A,key:S,key:Q", "axis2d=key:W,key:S,key:Q,key:D")]
    [InlineData("1 0", "axis2d=key:W,key:S,key:Q,key:D", "axis2d=key:W,key:A,key:S,key:Q")]
    public void LargestMagnitude_Wins(string expected, params string[] bindings)
    {
        ButtonRig rig = new(Map(Axis("axis", bindings)));

        rig.AssertFrames("axis", "+A +D", expected);
    }

    // Two amounts that each fit add up to an infinite one.
    [Theory]
    [InlineData("mouse-delta:X", "Infinity")]
    [InlineData("mouse-delta:X invert=1,0", "-Infinity")]
    [InlineData("mouse-delta:X scale=0,0", "0")]
    [InlineData("mouse-delta:X normalize", "1")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y", "Infinity 1")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y scale=0,2", "0 2")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y scale=0,2 normalize", "0 1")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y scale=0,2 deadzone=0.25,0.75", "0 1")]
    [InlineData("vector2=mouse-delta:X,mouse-delta:Y normalize", "0 0")]
    public void Overflow_IsInfiniteAndNeverNaN(string binding, string expected)
    {
        ButtonRig rig = new(Map(Axis("axis", binding)));

        rig.Frame(new InputBatch().Motion(float.MaxValue, 0).Motion(float.MaxValue, 1));

        Assert.Equal(expected, rig["axis"]);
    }

    // The square of a component has to fit a float: 1.8446744e19 is about the largest, and 2.6e-23 the smallest that isn't
    // rounded to 0.
    [Theory]
    [InlineData(1.8e19f, "normalize", "1 0")]
    [InlineData(1.8e19f, "deadzone=0.25,0.75", "1 0")]
    [InlineData(1.9e19f, "normalize", "0 0")]
    [InlineData(1.9e19f, "deadzone=0.25,0.75", "0 0")]
    [InlineData(1.9e19f, "", "1.9E+19 0")]
    [InlineData(3e-23f, "", "3E-23 0")]
    [InlineData(2e-23f, "", "0 0")]
    public void LengthOutOfRange_ReadsZero(float x, string processors, string expected)
    {
        ButtonRig rig = new(Map(Axis("axis", $"vector2=mouse-delta:X,mouse-delta:Y {processors}")));

        rig.Frame(new InputBatch().Motion(x, 0));

        Assert.Equal(expected, rig["axis"]);
    }

    // Held at SetMap: as a part, as a control of its own and as a modifier. The mouse isn't masked, and keeps its position.
    [Fact]
    public void SetMap_MasksHeldKeysOnly()
    {
        InputMap map = Map(
            Axis("steer", Steer), Axis("move", Move), Axis("lean", "key:D"), Axis("turn", "key:D mouse-delta:X"),
            Axis("look", "vector2=mouse-delta:X,mouse-delta:Y"), Axis("point", "vector2=mouse-position:X,mouse-position:Y"));
        ButtonRig rig = new(map);
        rig.Frame(Keys("+D").Motion(1, 2, 3, 4));
        AssertReads("1", "1 0", "1", "1", "1 2", "3 4");

        rig.Service.SetMap(map);

        AssertReads("0", "0 0", "0", "0", "0 0", "3 4");
        rig.Frame(new InputBatch().Motion(5, 6, 7, 8));
        AssertReads("0", "0 0", "0", "0", "5 6", "7 8");
        rig.Frame("-D");
        AssertReads("0", "0 0", "0", "0", "0 0", "7 8");
        rig.Frame(Keys("+D").Motion(5, 6, 7, 8));
        AssertReads("1", "1 0", "1", "5", "5 6", "7 8");

        void AssertReads(params string[] expected) =>
            Assert.Equal(expected, ((string[])["steer", "move", "lean", "turn", "look", "point"]).Select(name => rig[name]));
    }

    [Fact]
    public void DroppedAction_ReadsZero()
    {
        InputMap map = Map(Axis("steer", Steer), Axis("move", Move));
        ButtonRig rig = new(map);
        rig.Frame("+D");
        Assert.Equal(("1", "1 0"), (rig["steer"], rig["move"]));

        rig.Service.SetMap(Map(Axis("lean", "key:S"), Axis("move", Move)));
        rig.Frame("+S");
        Assert.Equal(("0", "0 1", "1"), (rig["steer"], rig["move"], rig["lean"]));

        rig.Service.SetMap(map);
        rig.Frame("-D +D");
        Assert.Equal(("1", "1 0", "0"), (rig["steer"], rig["move"], rig["lean"]));
    }

    [Fact]
    public void BeginFrame_Refused_KeepsTheValues()
    {
        ButtonRig rig = new(Map(Axis("steer", Steer), Axis("look", "vector2=mouse-delta:X,mouse-delta:Y")));
        rig.Frame(Keys("+D").Motion(1, 2));

        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            rig.Service.BeginFrame(Keys("-D").Motion(3, 4).Events, TimeSpan.FromTicks(-1)));

        Assert.Equal(("1", "1 2"), (rig["steer"], rig["look"]));
    }

    [Theory]
    [InlineData(PlatformEventKind.WindowFocusLost)]
    [InlineData(PlatformEventKind.WindowRestored)]
    [InlineData(null)]
    public void ReleasedByTheService_ReadsZero(PlatformEventKind? cause)
    {
        ButtonRig rig = new(Map(Axis("steer", Steer)));
        rig.Frame("+D");
        if (cause is null)
        {
            rig.Service.MarkBatchesSkipped();
            Assert.Equal("1", rig["steer"]);
        }

        rig.Frame(cause is { } kind ? new InputBatch().In(new(1)).Add(kind) : new());

        Assert.Equal("0", rig["steer"]);
    }

    // Every kind of control and composite, all four processors in both forms, and both overloads.
    [Fact]
    public void Frames_DoNotAllocate()
    {
        // Normalize before the dead zone, which leaves nothing longer than 1 for it to cut.
        const string All = "scale=2,2 invert=1,1 normalize deadzone=0.25,0.75";
        string[] scalars =
            ["key:D", "keycode:w", "mouse:Left", Steer, "mouse-delta:X", "mouse-wheel:Y", "mouse-position:X", "mouse-wheel:Y+"];
        string[] vectors = [Move, "vector2=mouse-delta:X,mouse-delta:Y", "vector2=mouse-position:X,mouse-position:Y"];
        InputActionDefinition[] actions =
        [
            .. scalars.Select((control, i) => Axis($"s{i}", $"key:Lctrl {control} {All}")),
            .. vectors.Select((control, i) => Axis($"v{i}", $"key:Lctrl {control} {All}")),
        ];
        ButtonRig rig = new(Map([.. actions.Select(action => action with { Processors = Processors(All) })]));
        Axis1DAction[] axes = [.. scalars.Select((_, i) => rig.Service.GetAxis1D($"s{i}"))];
        Axis2DAction[] axes2D = [.. vectors.Select((_, i) => rig.Service.GetAxis2D($"v{i}"))];
        InputBatch batch = Keys("+Lctrl +D +W/w").Down(MouseButton.Left).Motion(3, 4, 5, 6).Wheel(0, 1).Motion(3, 4, 5, 6);
        InputBatch releases = Keys("-D -W -Lctrl").Up(MouseButton.Left);
        _ = Exercise(1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        double checksum = Exercise(500);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // The first frame of each two: the binding's processors make -1 of a scalar and the action's make 1 of that, but for
        // the wheel step, which reads 0. A vector ends up 1 long. The second has no modifier, so everything reads 0.
        Assert.Equal(500 * (7 + 3), checksum, 0.01);

        double Exercise(int rounds)
        {
            double sum = 0;
            for (int i = 0; i < 2 * rounds; i++)
            {
                rig.Service.BeginFrame((i % 2 == 0 ? batch : releases).Events, TimeSpan.Zero);
                InputView view = rig.Service.Frame;
                foreach (Axis1DAction action in axes)
                {
                    sum += view.GetValue(action);
                }

                foreach (Axis2DAction action in axes2D)
                {
                    sum += view.GetValue(action).Length();
                }
            }

            return sum;
        }
    }
}
