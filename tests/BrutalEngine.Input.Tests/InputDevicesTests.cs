using System;
using System.Linq;
using System.Numerics;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

public sealed partial class InputDevicesTests
{
    private const PlatformEventKind Entered = PlatformEventKind.WindowMouseEntered;
    private const PlatformEventKind Left = PlatformEventKind.WindowMouseLeft;

    private static readonly WindowId _game = new(2);
    private static readonly WindowId _tool = new(3);

    private static readonly (MouseButton Button, MouseButtons Flag)[] _mouseButtons =
    [
        (MouseButton.Left, MouseButtons.Left), (MouseButton.Middle, MouseButtons.Middle),
        (MouseButton.Right, MouseButtons.Right), (MouseButton.X1, MouseButtons.X1), (MouseButton.X2, MouseButtons.X2),
    ];

    // Each kind that needs the input window, then the two releases, which don't. The input window is 2, or any (0).
    public static TheoryData<PlatformEventKind, uint, uint, bool> WindowRows()
    {
        TheoryData<PlatformEventKind, uint, uint, bool> rows = [];
        foreach (PlatformEventKind kind in (PlatformEventKind[])
            [
                PlatformEventKind.KeyDown, PlatformEventKind.MouseButtonDown, PlatformEventKind.MouseMotion,
                PlatformEventKind.MouseWheel, PlatformEventKind.KeyUp, PlatformEventKind.MouseButtonUp,
            ])
        {
            bool isRelease = kind is PlatformEventKind.KeyUp or PlatformEventKind.MouseButtonUp;
            rows.Add(kind, 2, 2, true);
            rows.Add(kind, 2, 0, true);
            rows.Add(kind, 2, 3, isRelease);
            rows.Add(kind, 0, 3, true);
            rows.Add(kind, 0, 0, true);
        }

        return rows;
    }

    // Every field of a motion (0 to 3) and of a wheel event (4 to 7), each with every value that isn't finite.
    public static TheoryData<int, float> NonFiniteRows()
    {
        TheoryData<int, float> rows = [];
        for (int field = 0; field < 8; field++)
        {
            rows.Add(field, float.NaN);
            rows.Add(field, float.PositiveInfinity);
            rows.Add(field, float.NegativeInfinity);
        }

        return rows;
    }

    [Fact]
    public void EveryKeyAndButton_PressAndRelease()
    {
        Scancode[] keys = [.. Enum.GetValues<Scancode>().Where(key => key != Scancode.Unknown), (Scancode)1, (Scancode)511];
        DeviceRig rig = new();

        // One at a time, then all of them down and up again one by one. The rig checks the rest of the state each time.
        Assert.All(keys, key =>
        {
            rig.Frame(new InputBatch().Down(key));
            Assert.Equal([key], rig.KeysDown);
            rig.Frame(new InputBatch().Up(key));
            Assert.Empty(rig.KeysDown);
        });
        Array.ForEach(keys, key => rig.Frame(new InputBatch().Down(key)));
        Assert.Equal(keys.Order(), rig.KeysDown);
        Assert.Equal(MouseButtons.None, rig.Buttons);

        Assert.Equal(Enum.GetValues<MouseButton>().Length - 1, _mouseButtons.Length);
        Assert.All(_mouseButtons, button =>
        {
            rig.Frame(new InputBatch().Down(button.Button));
            Assert.Equal(button.Flag, rig.Buttons);
            rig.Frame(new InputBatch().Up(button.Button));
            Assert.Equal(MouseButtons.None, rig.Buttons);
        });

        Array.ForEach(keys, key => rig.Frame(new InputBatch().Up(key)));
        Assert.Empty(rig.KeysDown);
    }

    // 33 and 37 are Left and X2 to a shift that wraps at 32 bits.
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(33)]
    [InlineData(37)]
    [InlineData(255)]
    public void UnknownButton_TouchesNoKnownOne(byte value)
    {
        DeviceRig rig = new();
        var unknown = (MouseButton)value;

        rig.Frame(new InputBatch().Down(unknown));
        Assert.Equal(MouseButtons.None, rig.Buttons);
        Assert.Empty(rig.Changes);

        InputBatch all = new();
        Array.ForEach(_mouseButtons, button => _ = all.Down(button.Button));
        rig.Frame(all);
        rig.Frame(new InputBatch().Up(unknown));

        Assert.Equal((MouseButtons)31, rig.Buttons);
        Assert.Empty(rig.Changes);
    }

    [Fact]
    public void Repeat_ChangesNothing()
    {
        DeviceRig rig = new();

        rig.Frame(new InputBatch().Down(Scancode.W, 'w').Down(MouseButton.Left));
        Assert.Equal(["+W:119", "+Left"], rig.Changes);

        rig.Frame(new InputBatch().Down(Scancode.W, 'z', isRepeat: true).Down(Scancode.W, 'z').Down(MouseButton.Left));
        Assert.Empty(rig.Changes);
        Assert.Equal(new Keycode('w'), rig.Devices.KeycodeOf(Scancode.W));

        // A repeat of a key that is up doesn't press it, and a release that comes twice counts once.
        rig.Frame(new InputBatch()
            .Up(Scancode.W, 'w').Up(Scancode.W, 'w').Down(Scancode.W, 'w', isRepeat: true).Up(MouseButton.Left).Up(MouseButton.Left));
        Assert.Equal(["-W:119", "-Left"], rig.Changes);
        Assert.Empty(rig.KeysDown);
    }

    [Fact]
    public void Release_OtherKeycode_LiftsTheStoredOne()
    {
        DeviceRig rig = new();

        rig.Frame(new InputBatch().Down(Scancode.W, 'w').Down(Scancode.Z, 'z'));
        Assert.Equal(new Keycode('w'), rig.Devices.KeycodeOf(Scancode.W));

        // The layout changed in between: the W key's release carries the keycode the Z key is held under.
        rig.Frame(new InputBatch().Up(Scancode.W, 'z'));

        Assert.Equal(["-W:119"], rig.Changes);
        Assert.Equal([Scancode.Z], rig.KeysDown);
        Assert.Equal(default, rig.Devices.KeycodeOf(Scancode.W));
        Assert.Equal(new Keycode('z'), rig.Devices.KeycodeOf(Scancode.Z));

        // The next press stores its own keycode.
        rig.Frame(new InputBatch().Down(Scancode.W, 'z'));
        Assert.Equal(["+W:122"], rig.Changes);
    }

    // At their place among the changes, each repeat under the keycode of the press.
    [Fact]
    public void RepeatsAndTurns_AreReported()
    {
        DeviceRig rig = new();

        rig.Frame(new InputBatch().Down(Scancode.W, 'w', isRepeat: true).Wheel(0.25f, -1).Down(Scancode.W, 'w')
            .Down(Scancode.W, 'z', isRepeat: true).Down(Scancode.W, 'w', isRepeat: true).Down(MouseButton.Left).Wheel(0, 0)
            .Down(Scancode.W, 'w').Up(Scancode.W).Down(Scancode.W, 'w', isRepeat: true));

        Assert.Equal(["wheel 0.25 -1", "1: ~W:119", "1: ~W:119", "2: wheel 0 0"], rig.Others);
        rig.Frame(new());
        Assert.Empty(rig.Others);
    }

    [Fact]
    public void Changes_KeepBatchOrder_SameControlIncluded()
    {
        DeviceRig rig = new();
        rig.Frame(new InputBatch().Down(Scancode.Z, 'z'));

        rig.Frame(new InputBatch()
            .Down(MouseButton.X2).Up(Scancode.Z).Down(Scancode.A, 'a').Up(Scancode.A).Up(MouseButton.X2).Down(Scancode.A, 'q')
            .Down(MouseButton.X2).Up(Scancode.A));

        Assert.Equal(["+X2", "-Z:122", "+A:97", "-A:97", "-X2", "+A:113", "+X2", "-A:113"], rig.Changes);
        Assert.Equal(MouseButtons.X2, rig.Buttons);
    }

    [Theory]
    [MemberData(nameof(WindowRows))]
    public void WindowFilter_FollowsTheNote(PlatformEventKind kind, uint inputWindow, uint eventWindow, bool counts)
    {
        DeviceRig rig = new(new(inputWindow));
        rig.Frame(new InputBatch().Down(Scancode.E).Down(MouseButton.Right));
        InputBatch batch = new InputBatch().In(new(eventWindow));

        rig.Frame(kind switch
        {
            PlatformEventKind.KeyDown => batch.Down(Scancode.W),
            PlatformEventKind.KeyUp => batch.Up(Scancode.E),
            PlatformEventKind.MouseButtonDown => batch.Down(MouseButton.Left),
            PlatformEventKind.MouseButtonUp => batch.Up(MouseButton.Right),
            PlatformEventKind.MouseMotion => batch.Motion(3, 4, 5, 6),
            _ => batch.Wheel(3, 4),
        });

        string[] changes = kind switch
        {
            PlatformEventKind.KeyDown => ["+W:0"],
            PlatformEventKind.KeyUp => ["-E:0"],
            PlatformEventKind.MouseButtonDown => ["+Left"],
            PlatformEventKind.MouseButtonUp => ["-Right"],
            _ => [],
        };
        Assert.Equal(counts ? changes : [], rig.Changes);
        bool moved = counts && kind == PlatformEventKind.MouseMotion;
        Assert.Equal(moved ? new Vector2(3, 4) : Vector2.Zero, rig.Devices.Motion);
        Assert.Equal(moved ? new Vector2(5, 6) : Vector2.Zero, rig.Devices.Mouse.Position);
        Assert.Equal(counts && kind == PlatformEventKind.MouseWheel ? new Vector2(3, 4) : Vector2.Zero, rig.Devices.Wheel);
    }

    [Fact]
    public void Sums_ResetEachFrame()
    {
        DeviceRig rig = new();
        Assert.Equal(default, rig.Devices.Mouse);

        rig.Frame(new InputBatch().Motion(1.5f, -2, 10, 20).Wheel(0.25f, -1).Motion(3, 0.5f, 13, 20.5f).Wheel(0.5f, -2));
        Assert.Equal(new Vector2(4.5f, -1.5f), rig.Devices.Motion);
        Assert.Equal(new Vector2(0.75f, -3), rig.Devices.Wheel);
        Assert.Equal(new Vector2(13, 20.5f), rig.Devices.Mouse.Position);

        // Only motion moves the position, not the places that button and wheel events carry.
        rig.Frame(new InputBatch().Down(MouseButton.Left, 90, 91).Wheel(1, 0, 92, 93).Up(MouseButton.Left, 94, 95));
        Assert.Equal(Vector2.Zero, rig.Devices.Motion);
        Assert.Equal(new Vector2(1, 0), rig.Devices.Wheel);
        Assert.Equal(new Vector2(13, 20.5f), rig.Devices.Mouse.Position);

        rig.Frame(new InputBatch());
        Assert.Equal(Vector2.Zero, rig.Devices.Wheel);
        Assert.Equal(new Vector2(13, 20.5f), rig.Devices.Mouse.Position);
    }

    [Theory]
    [MemberData(nameof(NonFiniteRows))]
    public void NonFiniteAmounts_Ignored(int field, float value)
    {
        DeviceRig rig = new();
        float[] v = [3, 4, 5, 6, 3, 4, 5, 6];
        v[field] = value;
        InputBatch batch = new InputBatch().Motion(1, 2, 10, 20).Wheel(0.5f, 1);

        rig.Frame(field < 4 ? batch.Motion(v[0], v[1], v[2], v[3]) : batch.Wheel(v[4], v[5], v[6], v[7]));

        Assert.Equal(new Vector2(1, 2), rig.Devices.Motion);
        Assert.Equal(new Vector2(0.5f, 1), rig.Devices.Wheel);
        Assert.Equal(new Vector2(10, 20), rig.Devices.Mouse.Position);
    }

    // A release must not get lost over a position nothing reads.
    [Fact]
    public void Button_NonFinitePosition_Counts()
    {
        DeviceRig rig = new();

        rig.Frame(new InputBatch().Down(MouseButton.Left, float.NaN, 1).Up(MouseButton.Left, 1, float.PositiveInfinity));

        Assert.Equal(["+Left", "-Left"], rig.Changes);
    }

    // Events as (window, kind) pairs; the last one of the input window decides.
    [Fact]
    public void IsInWindow_FollowsTheInputWindow()
    {
        DeviceRig rig = new(_game);
        (WindowId Window, PlatformEventKind Kind, bool Expected)[] steps =
        [
            (_tool, Entered, false), (_game, Entered, true), (_tool, Left, true), (_game, Left, false), (_tool, Entered, false),
        ];

        Assert.False(rig.Devices.Mouse.IsInWindow);
        Assert.All(steps, step =>
        {
            rig.Frame(new InputBatch().In(step.Window).Add(step.Kind));
            Assert.Equal(step.Expected, rig.Devices.Mouse.IsInWindow);
            rig.Frame(new InputBatch());
            Assert.Equal(step.Expected, rig.Devices.Mouse.IsInWindow);
        });

        DeviceRig any = new();
        any.Frame(new InputBatch().In(_game).Add(Entered).Add(Left).In(_tool).Add(Entered));
        Assert.True(any.Devices.Mouse.IsInWindow);
        any.Frame(new InputBatch().In(_game).Add(Left));
        Assert.False(any.Devices.Mouse.IsInWindow);
    }

    // 1,028 is the A key (4) to an index that wraps at 512.
    [Theory]
    [InlineData(0)]
    [InlineData(512)]
    [InlineData(1028)]
    [InlineData(65535)]
    public void UntrackedScancodes_Ignored(ushort value)
    {
        DeviceRig rig = new();
        rig.Frame(new InputBatch().Down(Scancode.A, 'a'));

        rig.Frame(new InputBatch().Down((Scancode)value, 'u').Up((Scancode)value, 'u').Down((Scancode)value, 'u'));

        Assert.Empty(rig.Changes);
        Assert.Equal([Scancode.A], rig.KeysDown);
        Assert.False(rig.Devices.IsKeyDown((Scancode)value));
        Assert.Equal(default, rig.Devices.KeycodeOf((Scancode)value));
    }
}
