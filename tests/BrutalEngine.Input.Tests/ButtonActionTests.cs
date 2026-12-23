using System;
using System.Linq;
using System.Reflection;
using BrutalEngine.Platform;
using Xunit;
using static BrutalEngine.Input.Tests.ButtonRig;

namespace BrutalEngine.Input.Tests;

public sealed partial class ButtonActionTests
{
    // Any window: the rig's service reads them all. A window's own events have to name one.
    private static readonly WindowId _window = new(1);

    /// <summary>The members of <see cref="InputView"/>, each with the kind of the id it takes, read by reflection.</summary>
    public static TheoryData<string, ActionKind> Reads =>
        new(typeof(InputView).GetMethods().Where(TakesId).Select(method => (method.Name, KindOfId(method)!.Value)));

    // Each frame's key events, then what the action reads after it.
    [Theory]
    [InlineData("+Space -Space", "idle +1 -", "", "idle")]
    [InlineData("+Space -Space +Space -Space", "idle +2 -", "", "idle")]
    [InlineData("+Space", "held +1", "", "held", "", "held", "-Space", "idle -", "", "idle")]
    [InlineData("+Space", "held +1", "-Space +Space", "held +1 -", "", "held")]
    [InlineData("+Space", "held +1", "-Space +Space -Space", "idle +1 -", "", "idle")]
    public void Edges_WithinAndAcrossFrames(params string[] framesAndReads) =>
        new ButtonRig(Map(("fire", ["key:Space"]))).AssertFrames("fire", framesAndReads);

    [Fact]
    public void TwoBindings_OneEdgeEachWay()
    {
        ButtonRig rig = new(Map(("fire", ["key:Space", "key:Return"])));

        rig.AssertFrames(
            "fire",
            "+Space", "held +1", "+Return", "held", "-Space", "held", "-Return", "idle -",
            "+Return +Space -Return -Space", "idle +1 -");
    }

    [Theory]
    [InlineData("+Lctrl", "+S", "-Lctrl", "-S")]
    [InlineData("+Lctrl", "+S", "-S", "-Lctrl")]
    [InlineData("+S", "+Lctrl", "-Lctrl", "-S")]
    [InlineData("+S", "+Lctrl", "-S", "-Lctrl")]
    public void Modifiers_AnyOrder(string firstDown, string lastDown, string firstUp, string lastUp) =>
        new ButtonRig(Map(("save", ["key:Lctrl key:S"]))).AssertFrames(
            "save", firstDown, "idle", lastDown, "held +1", firstUp, "idle -", lastUp, "idle");

    [Fact]
    public void TwoModifiers_BothNeeded()
    {
        ButtonRig rig = new(Map(("redo", ["key:Lctrl key:Lshift key:S"])));

        // Each of the three is the one missing once.
        rig.AssertFrames(
            "redo",
            "+Lctrl +S", "idle", "+Lshift", "held +1", "-Lctrl", "idle -", "+Lctrl", "held +1", "-S", "idle -", "+S", "held +1");
    }

    [Fact]
    public void ControlNamedTwice_NeedsOneKey() =>
        new ButtonRig(Map(("fire", ["key:Space key:Space"]))).AssertFrames("fire", "+Space", "held +1", "-Space", "idle -");

    // The magnitude is the absolute value after the binding's processors, then the action's.
    [Theory]
    [InlineData("scale=0.4,0.4", "", 0.5f, "idle 0.4")]
    [InlineData("scale=0.4,0.4", "", 0.4f, "held +1 0.4")]
    [InlineData("", "scale=0.4,0.4", 0.5f, "idle 0.4")]
    [InlineData("", "scale=0.4,0.4", 0.4f, "held +1 0.4")]
    [InlineData("invert=1,0", "", 0.5f, "held +1")]
    [InlineData("scale=2,1", "invert=1,0", 1f, "held +1 2")]
    [InlineData("scale=0.25,1 deadzone=0.25,0.75", "", 0.5f, "idle")]
    [InlineData("scale=0,1", "", 0.5f, "idle")]
    public void Processors_DecideThePress(string ofBinding, string ofAction, float threshold, string expected)
    {
        InputActionDefinition fire = Button("fire", $"key:Space {ofBinding}");
        ButtonRig rig = new(Map(fire with { Processors = Processors(ofAction), PressThreshold = threshold }));

        rig.AssertFrames(
            "fire",
            "", "idle", "+Space", expected, "", expected.Replace(" +1", "", StringComparison.Ordinal),
            "-Space", expected.StartsWith("held", StringComparison.Ordinal) ? "idle -" : "idle");
    }

    // The largest absolute value counts, and a second binding can press an action whose first is held.
    [Fact]
    public void Processors_LargestMagnitudeWins()
    {
        ButtonRig rig = new(Map(("fire", ["key:Space scale=0.25,1", "key:Return scale=-0.75,1", "key:W scale=0.5,1"])));

        rig.AssertFrames(
            "fire",
            "+Space", "idle 0.25", "+Return", "held +1 0.75", "+W", "held 0.75", "-Return", "held 0.5", "-W", "idle 0.25 -");
    }

    // The key at the place of W on a US keyboard is Z on a French one, and the layout can change while a key is held.
    [Fact]
    public void Keycode_FollowsTheStoredOne()
    {
        ButtonRig rig = new(Map(("forward", ["keycode:w"])));

        rig.AssertFrames(
            "forward",
            "+W/z", "idle", "-W/w", "idle", "+Z/w", "held +1", "-Z/z", "idle -", "+Z/z", "idle", "-Z/w", "idle");
    }

    [Fact]
    public void Keycode_TwoKeys_HeldUntilBothAreUp()
    {
        ButtonRig rig = new(Map(("forward", ["keycode:w"])));

        rig.AssertFrames(
            "forward",
            "+W/w", "held +1", "+Z/w", "held", "-W", "held", "+W/w -Z", "held", "-W", "idle -",
            "+Z/w +W/w -Z -W", "idle +1 -");
    }

    [Theory]
    [InlineData("key:W", "keycode:w")]
    [InlineData("keycode:w", "key:W")]
    [InlineData("key:W keycode:w")]
    [InlineData("keycode:w key:W")]
    public void KeyAndKeycode_OneEdge(params string[] bindings) =>
        new ButtonRig(Map(("forward", bindings))).AssertFrames(
            "forward", "+W/w", "held +1", "-W", "idle -", "+W/w -W +W/w", "held +2 -");

    // 0 is SDL's unknown key, which no binding can name.
    [Fact]
    public void Keycode_Zero_DrivesNothing()
    {
        ButtonRig rig = new(Map(("first", ["keycode:0x00000001"]), ("last", ["keycode:0xFFFFFFFF"])));

        rig.Frame("+W -W +W");

        Assert.Equal(("idle", "idle"), (rig["first"], rig["last"]));
    }

    // Code 4 is the A key, the first extra mouse button and a keycode.
    [Fact]
    public void SameCode_OfAnotherKind_IsAnotherControl()
    {
        ButtonRig rig = new(Map(("key", ["key:A"]), ("button", ["mouse:X1"]), ("keycode", ["keycode:0x00000004"])));

        rig.Frame("+A/a");
        Assert.Equal(("held +1", "idle", "idle"), (rig["key"], rig["button"], rig["keycode"]));
        rig.Frame(new InputBatch().Down(MouseButton.X1));
        Assert.Equal(("held", "held +1", "idle"), (rig["key"], rig["button"], rig["keycode"]));
        rig.Frame(new InputBatch().Up(MouseButton.X1).Up(Scancode.A).Down(Scancode.B, 4));
        Assert.Equal(("idle -", "idle -", "held +1"), (rig["key"], rig["button"], rig["keycode"]));
    }

    [Fact]
    public void MouseButtons_EachDrivesItsAction()
    {
        MouseButton[] buttons = [.. Enum.GetValues<MouseButton>().Except([MouseButton.None])];
        ButtonRig rig = new(Map([.. buttons.Select(button => ($"b{(int)button}", (string[])[$"mouse:{button}"]))]));

        foreach (MouseButton button in buttons)
        {
            rig.Frame(new InputBatch().Down(button));
            Assert.Equal([.. buttons.Select(b => b == button ? "held +1" : "idle")], buttons.Select(b => rig[$"b{(int)b}"]));
            rig.Frame(new InputBatch().Up(button));
            Assert.Equal("idle -", rig[$"b{(int)button}"]);
            rig.Frame();
        }
    }

    [Fact]
    public void SharedControl_DrivesEveryAction()
    {
        // Space drives three actions: alone, as a second binding and as a modifier.
        ButtonRig rig = new(Map(
            ("jump", ["key:Space"]), ("other", ["key:Q"]), ("climb", ["key:W", "key:Space"]), ("dash", ["key:Space key:Lshift"])));

        rig.Frame("+Lshift");
        AssertReads("idle", "idle");
        rig.Frame("+Space");
        AssertReads("held +1", "idle");
        rig.Frame("+E/e -E"); // no binding has the E key
        AssertReads("held", "idle");
        rig.Frame("-Space +Q");
        AssertReads("idle -", "held +1");

        void AssertReads(string shared, string other) =>
            Assert.Equal((shared, shared, shared, other), (rig["jump"], rig["climb"], rig["dash"], rig["other"]));
    }

    [Fact]
    public void DroppedAction_ReadsIdle()
    {
        InputMap map = Map(("fire", ["key:Space"]), ("jump", ["key:W"]));
        ButtonRig rig = new(map);
        InputView view = rig.Service.Frame;
        ButtonAction fire = rig.Service.GetButton("fire");
        rig.Frame("+Space -Space +Space");
        Assert.Equal("held +2 -", Read(view, fire));

        // Drops fire, whose key another action takes, and lists jump before it.
        rig.Service.SetMap(Map(("jump", ["key:W"]), ("crouch", ["key:Space"])));

        Assert.Same(view, rig.Service.Frame);
        Assert.Equal("idle", Read(view, fire));
        rig.Frame("-Space +Space +W");
        Assert.Equal(("idle", "held +1", "held +1"), (Read(view, fire), rig["crouch"], rig["jump"]));

        // The id works again once a map has the action.
        rig.Service.SetMap(map);
        rig.Frame("-Space +Space -W");
        Assert.Equal(("held +1", "idle", "idle"), (Read(view, fire), rig["crouch"], rig["jump"]));
    }

    [Theory]
    [MemberData(nameof(Reads))]
    public void InvalidIds_Throw(string member, ActionKind kind)
    {
        InputMap map = Map(Button("fire", "key:Space"), Axis("steer", "key:A"), Axis("move", "axis2d=key:W,key:S,key:A,key:D"));
        ButtonRig rig = new(map);
        MethodInfo read = typeof(InputView).GetMethods().Single(method => method.Name == member && KindOfId(method) == kind);
        Assert.NotNull(Call(IdFrom(rig.Service)));

        ArgumentException noAction = Assert.Throws<ArgumentException>(() => Call(null)); // the parameter's default
        ArgumentException foreign = Assert.Throws<ArgumentException>(() => Call(IdFrom(new ButtonRig(map).Service)));

        Assert.Equal(("action", "action"), (noAction.ParamName, foreign.ParamName));
        Assert.Contains("identifies no action", noAction.Message, StringComparison.Ordinal);
        Assert.Contains("given out by another input service", foreign.Message, StringComparison.Ordinal);

        object? Call(object? action) => read.Invoke(rig.Service.Frame, BindingFlags.DoNotWrapExceptions, null, [action], null);

        object IdFrom(InputService service) => kind switch
        {
            ActionKind.Button => service.GetButton("fire"),
            ActionKind.Axis1D => service.GetAxis1D("steer"),
            _ => (object)service.GetAxis2D("move"),
        };
    }

    [Theory]
    [InlineData("same")]
    [InlineData("other")]
    [InlineData("twice")]
    public void SetMap_MasksHeldControls(string change)
    {
        InputMap map = Map(("fire", ["key:Space", "mouse:Left"]), ("save", ["key:Lctrl key:S"]), ("jump", ["key:W"]));
        InputMap other = Map(("save", ["key:Lctrl key:S"]), ("jump", ["key:Space", "mouse:Left"]), ("fire", ["keycode:c"]));
        ButtonRig rig = new(map);
        rig.Frame(Keys("+Space +Lctrl/c").Down(MouseButton.Left));
        Assert.Equal("held +1", rig["fire"]);

        rig.Service.SetMap(change == "same" ? map : other);
        if (change == "twice")
        {
            AssertAllIdle();
            rig.Frame();
            rig.Service.SetMap(map);
        }

        // The keys and the button are still down, and drive nothing: not even as a modifier.
        AssertAllIdle();
        Assert.True(rig.Service.IsKeyDown(Scancode.Space));
        Assert.Equal(MouseButtons.Left, rig.Service.Mouse.Buttons);
        rig.Frame();
        AssertAllIdle();
        rig.Frame("+S");
        AssertAllIdle();

        // Their releases make no edge, and their next presses count.
        rig.Frame(Keys("-Space -Lctrl").Up(MouseButton.Left));
        AssertAllIdle();
        rig.Frame("+Space +Lctrl/c");
        Assert.Equal(
            change == "other" ? ("held +1", "held +1", "held +1") : ("held +1", "held +1", "idle"),
            (rig["fire"], rig["save"], rig["jump"]));

        void AssertAllIdle() => Assert.Equal(("idle", "idle", "idle"), (rig["fire"], rig["save"], rig["jump"]));
    }

    // One key with the keycode is masked and the other isn't, so only the second one holds the control.
    [Fact]
    public void SetMap_MaskedKey_DoesNotHoldASharedKeycode()
    {
        InputMap map = Map(("forward", ["keycode:w"]));
        ButtonRig rig = new(map);
        rig.Frame("+W/w");
        rig.Service.SetMap(map);

        rig.AssertFrames("forward", "+Z/w", "held +1", "-W", "held", "-Z", "idle -", "+W/w", "held +1", "-W", "idle -");
    }

    // The key is held through all three maps, the middle one of which has no action.
    [Fact]
    public void SetMap_WithoutActions_ForgetsThem()
    {
        InputMap map = Map(("fire", ["key:Space"]));
        ButtonRig rig = new(map);
        rig.Frame("+Space");

        rig.Service.SetMap(Map(Array.Empty<InputActionDefinition>()));
        rig.AssertFrames("fire", "", "idle", "-Space +Space", "idle");
        rig.Service.SetMap(map);

        rig.AssertFrames("fire", "", "idle", "-Space", "idle", "+Space", "held +1");
    }

    [Fact]
    public void SetMap_WithASkipPending_ReleasesWithoutAnEdge()
    {
        InputMap map = Map(("fire", ["key:Space"]));
        ButtonRig rig = new(map);
        rig.Frame("+Space");
        rig.Service.MarkBatchesSkipped();

        rig.Service.SetMap(map);

        // The skip still releases the key, so its next press counts.
        rig.AssertFrames("fire", "", "idle", "+Space", "held +1");
    }

    [Fact]
    public void SetMap_WithoutTheFocus_StillIgnoresPresses()
    {
        InputMap map = Map(("fire", ["key:Space"]));
        ButtonRig rig = new(map);
        rig.Frame(new InputBatch().In(_window).Add(PlatformEventKind.WindowFocusLost));

        rig.Service.SetMap(map);

        rig.AssertFrames("fire", "+Space", "idle");
        rig.Frame(new InputBatch().In(_window).Add(PlatformEventKind.WindowFocusGained).Down(Scancode.Space));
        Assert.Equal("held +1", rig["fire"]);
    }

    [Fact]
    public void SetMap_Refused_ChangesNothing()
    {
        ButtonRig rig = new(Map(("fire", ["key:Space"])));
        rig.Frame("+Space");
        InputActionDefinition fireAsAxis = new() { Name = "fire", Kind = ActionKind.Axis1D };
        InputMap refused = InputMap.Create(new() { Name = "refused", Contexts = [new() { Name = "game", Actions = [fireAsAxis] }] }).Value;

        _ = Assert.Throws<ArgumentNullException>(() => rig.Service.SetMap(null!));
        _ = Assert.Throws<InvalidOperationException>(() => rig.Service.SetMap(refused));

        Assert.Equal("held +1", rig["fire"]);
        rig.AssertFrames("fire", "", "held", "-Space", "idle -");
    }

    [Fact]
    public void BeginFrame_Refused_KeepsTheView()
    {
        ButtonRig rig = new(Map(("fire", ["key:Space"])));
        rig.Frame("-Space +Space -Space +Space");

        _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
            rig.Service.BeginFrame(Keys("-Space").Events, TimeSpan.FromTicks(-1)));

        Assert.Equal("held +2 -", rig["fire"]);
    }

    // What the service releases itself comes up like any other key: here before a press of the same key in the same batch.
    // No event says that a batch was skipped.
    [Theory]
    [InlineData(PlatformEventKind.WindowFocusLost)]
    [InlineData(PlatformEventKind.WindowFocusGained)]
    [InlineData(PlatformEventKind.WindowRestored)]
    [InlineData(null)]
    public void ReleasedByTheService_MakesAnEdge(PlatformEventKind? cause)
    {
        ButtonRig rig = new(Map(("fire", ["key:Space", "mouse:Left"]), ("save", ["key:Lctrl key:S"])));
        rig.Frame(Keys("+Space +Lctrl +S").Down(MouseButton.Left));

        rig.Frame(ReleaseBy(rig, cause).Down(Scancode.Space));
        Assert.Equal(("held +1 -", "idle -"), (rig["fire"], rig["save"]));

        // The releases that arrive late make no second edge.
        rig.Frame(Keys("-Lctrl -S").Up(MouseButton.Left));
        Assert.Equal(("held", "idle"), (rig["fire"], rig["save"]));

        // Without the focus a press does nothing, until a skipped batch may have held the event that gave it back.
        rig.Frame(new InputBatch().In(_window).Add(PlatformEventKind.WindowFocusLost).Down(Scancode.Space));
        Assert.Equal("idle -", rig["fire"]);
        rig.Service.MarkBatchesSkipped();
        rig.AssertFrames("fire", "+Space", "held +1");
    }

    // The key is still down after the release, which its repeats show, and has to be pressed again.
    [Theory]
    [InlineData(PlatformEventKind.WindowFocusLost)]
    [InlineData(PlatformEventKind.WindowFocusGained)]
    [InlineData(PlatformEventKind.WindowRestored)]
    [InlineData(null)]
    public void ReleasedByTheService_Masked_MakesNoEdge(PlatformEventKind? cause)
    {
        InputMap map = Map(("fire", ["key:Space"]));
        ButtonRig rig = new(map);
        rig.Frame("+Space");
        rig.Service.SetMap(map);

        rig.Frame(ReleaseBy(rig, cause).Down(Scancode.Space, isRepeat: true));

        Assert.Equal("idle", rig["fire"]);
        Assert.False(rig.Service.IsKeyDown(Scancode.Space));
        rig.AssertFrames("fire", "-Space", "idle", "+Space", "held +1", "-Space", "idle -");
    }

    // Through every kind of control, as an action's own and as a modifier, and a release while another key has the keycode.
    [Fact]
    public void Frames_DoNotAllocate()
    {
        ButtonRig rig = new(Map(("fire", ["key:Space", "keycode:w"]), ("save", ["key:Lctrl key:S"]), ("aim", ["mouse:Left mouse:Right"])));
        ButtonAction[] actions = [.. ((string[])["fire", "save", "aim"]).Select(rig.Service.GetButton)];
        InputBatch batch = Keys("+Space +Z/w +W/w -W -Space -Z +Space -Space +Lctrl +S -Lctrl -S +E/e -E")
            .Down(MouseButton.Left).Down(MouseButton.Right).Up(MouseButton.Left).Down(MouseButton.Left)
            .Up(MouseButton.Left).Up(MouseButton.Right).Down(Scancode.Lctrl).Down(Scancode.S);
        InputBatch releases = Keys("-Lctrl -S");
        _ = Exercise(1);

        // A collection between warm-up and the window rebuilds any cache that only a weak handle keeps.
        GC.Collect();
        long before = GC.GetAllocatedBytesForCurrentThread();

        long checksum = Exercise(500);

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);

        // The first frame of each two: every action was pressed twice (4) and released (8), and save is held (1 + 16).
        // The second: save was released (8).
        Assert.Equal(500 * ((3 * (4 + 8)) + 17 + 8), checksum);

        long Exercise(int rounds)
        {
            long sum = 0;
            for (int i = 0; i < 2 * rounds; i++)
            {
                rig.Service.BeginFrame((i % 2 == 0 ? batch : releases).Events, TimeSpan.Zero);
                InputView view = rig.Service.Frame;
                foreach (ButtonAction action in actions)
                {
                    sum += view.IsPressed(action) ? 1 : 0;
                    sum += view.WasPressed(action) ? view.GetPressCount(action) * 2 : 0;
                    sum += view.WasReleased(action) ? 8 : 0;
                    sum += (long)(view.GetMagnitude(action) * 16);
                }
            }

            return sum;
        }
    }

    // A batch that releases everything held, for a cause or for a skipped batch, and leaves the window with the focus.
    private static InputBatch ReleaseBy(ButtonRig rig, PlatformEventKind? cause)
    {
        if (cause is not { } kind)
        {
            rig.Service.MarkBatchesSkipped();
            return new();
        }

        InputBatch batch = new InputBatch().In(_window).Add(kind);
        return kind == PlatformEventKind.WindowFocusLost ? batch.Add(PlatformEventKind.WindowFocusGained) : batch;
    }

    private static bool TakesId(MethodInfo method) => KindOfId(method) is not null;

    private static ActionKind? KindOfId(MethodInfo method) => method.GetParameters() switch
    {
        [{ ParameterType: { } type }] when type == typeof(ButtonAction) => ActionKind.Button,
        [{ ParameterType: { } type }] when type == typeof(Axis1DAction) => ActionKind.Axis1D,
        [{ ParameterType: { } type }] when type == typeof(Axis2DAction) => ActionKind.Axis2D,
        _ => null,
    };
}
