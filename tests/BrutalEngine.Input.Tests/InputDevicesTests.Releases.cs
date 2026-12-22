using System.Numerics;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.Input.Tests;

// The releases the service makes itself, for the ones that never arrive.
public sealed partial class InputDevicesTests
{
    private const PlatformEventKind FocusLost = PlatformEventKind.WindowFocusLost;
    private const PlatformEventKind FocusGained = PlatformEventKind.WindowFocusGained;
    private const PlatformEventKind Restored = PlatformEventKind.WindowRestored;

    // With an input window, and with every window as one.
    [Theory]
    [InlineData(2)]
    [InlineData(0)]
    public void FocusLost_ReleasesInOrder(uint inputWindow)
    {
        DeviceRig rig = new(new(inputWindow));
        rig.Frame(new InputBatch().Down(MouseButton.X2).Down((Scancode)511).Down(Scancode.W, 'w'));

        // The keys are in the first and the last word of the bit set, and F6 (63) and 511 are the last bit of theirs.
        rig.Frame(new InputBatch().In(_game)
            .Down(Scancode.F6).Down(Scancode.A, 'a').Down(MouseButton.Left).Add(FocusLost)
            .Down(Scancode.S).Down(MouseButton.Right).Motion(1, 2, 3, 4).Wheel(1, 2).In(default).Down(Scancode.D));

        Assert.Equal(["+F6:0", "+A:97", "+Left", "-A:97", "-W:119", "-F6:0", "-511:0", "-Left", "-X2"], rig.Changes);
        Assert.Equal(default, rig.Devices.Mouse);
        Assert.Equal(Vector2.Zero, rig.Devices.Motion);
        Assert.Equal(Vector2.Zero, rig.Devices.Wheel);

        // Still unfocused in the next frame: the late releases of what is already up do nothing, and a restore doesn't give
        // the focus back. The pointer is followed all the same.
        rig.Frame(new InputBatch().In(_game).Up(Scancode.W).Up(MouseButton.Left).Add(Restored).Down(Scancode.S).Add(Entered));
        Assert.Empty(rig.Changes);
        Assert.True(rig.Devices.Mouse.IsInWindow);

        rig.Frame(new InputBatch().In(_game).Add(FocusGained)
            .Down(Scancode.S).Down(MouseButton.Right).Motion(1, 2, 3, 4).Wheel(5, 6));
        Assert.Equal(["+S:0", "+Right"], rig.Changes);
        Assert.Equal(new MouseSnapshot(new Vector2(3, 4), MouseButtons.Right, true), rig.Devices.Mouse);
        Assert.Equal(new Vector2(1, 2), rig.Devices.Motion);
        Assert.Equal(new Vector2(5, 6), rig.Devices.Wheel);
    }

    // The usual order when the player switches to another window.
    [Fact]
    public void IsInWindow_FollowsWhileUnfocused()
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().In(_game).Add(Entered).Add(FocusLost));
        Assert.True(rig.Devices.Mouse.IsInWindow);

        rig.Frame(new InputBatch().In(_game).Add(Left));

        Assert.False(rig.Devices.Mouse.IsInWindow);
    }

    [Fact]
    public void FocusLost_OtherWindow_Ignored()
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().Down(Scancode.W, 'w').Down(MouseButton.Left));

        rig.Frame(new InputBatch().In(_tool).Add(FocusLost).Add(Restored).Add(FocusGained).In(_game).Down(Scancode.S));
        Assert.Equal(["+S:0"], rig.Changes);

        // Another window's gain doesn't give the input window its focus back.
        rig.Frame(new InputBatch().In(_game).Add(FocusLost).In(_tool).Add(FocusGained).In(_game).Down(Scancode.D));
        Assert.Equal(["-S:0", "-W:119", "-Left"], rig.Changes);
    }

    // The batch with the releases and the focus loss never arrived: the window coming back is all there is to see.
    [Theory]
    [InlineData(FocusGained)]
    [InlineData(Restored)]
    public void WindowBack_ReleasesHeldControls(PlatformEventKind kind)
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().Down(Scancode.W, 'w').Down(Scancode.A, 'a').Down(MouseButton.Right));

        rig.Frame(new InputBatch().In(_game).Down(Scancode.D, 'd').Add(kind).Down(Scancode.W, 'z').Down(MouseButton.Left));

        Assert.Equal(["+D:100", "-A:97", "-D:100", "-W:119", "-Right", "+W:122", "+Left"], rig.Changes);
        Assert.Equal([Scancode.W], rig.KeysDown);
        Assert.Equal(MouseButtons.Left, rig.Buttons);

        // The release that does arrive later belongs to the new press.
        rig.Frame(new InputBatch().Up(Scancode.W).Up(Scancode.A).Up(MouseButton.Right));
        Assert.Equal(["-W:122"], rig.Changes);
    }

    [Fact]
    public void MarkBatchesSkipped_ReleasesOnce()
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().Down(Scancode.W, 'w').Down(Scancode.A, 'a').Down(MouseButton.Left));

        rig.Devices.MarkSkipped();
        rig.Devices.MarkSkipped();
        Assert.Equal([Scancode.A, Scancode.W], rig.KeysDown);

        rig.Frame(new InputBatch().Down(Scancode.W, 'z').Up(Scancode.A));
        Assert.Equal(["-A:97", "-W:119", "-Left", "+W:122"], rig.Changes);
        Assert.Equal([Scancode.W], rig.KeysDown);

        rig.Frame(new InputBatch());
        Assert.Empty(rig.Changes);
        Assert.Equal([Scancode.W], rig.KeysDown);
    }

    // What a listener may rely on: at a report the mouse and the sums have the events before the change and none after it.
    [Fact]
    public void Changes_SeeTheMouseAsItWasThen()
    {
        DeviceRig rig = new(_game);

        rig.Frame(new InputBatch().In(_game)
            .Motion(1, 1, 10, 20).Down(MouseButton.Left)
            .Motion(2, 2, 30, 40).Wheel(0, 1).Add(Entered).Down(Scancode.W)
            .Motion(4, 4, 50, 60));
        Assert.Equal(["+Left", "+W:0"], rig.Changes);
        Assert.Equal(
            [
                (new(new(10, 20), MouseButtons.Left, false), new(1, 1), Vector2.Zero),
                (new(new(30, 40), MouseButtons.Left, true), new(3, 3), new(0, 1)),
            ],
            rig.MouseAtChanges);

        // The releases of a skip belong to the new frame: its sums are zero by then, and its events are still to come.
        rig.Devices.MarkSkipped();
        rig.Frame(new InputBatch().In(_game).Motion(8, 8, 70, 80));
        Assert.Equal(["-W:0", "-Left"], rig.Changes);
        Assert.Equal(
            [
                (new(new(50, 60), MouseButtons.Left, true), Vector2.Zero, Vector2.Zero),
                (new(new(50, 60), MouseButtons.None, true), Vector2.Zero, Vector2.Zero),
            ],
            rig.MouseAtChanges);
        Assert.Equal(new Vector2(8, 8), rig.Devices.Motion);
    }

    // The skipped batch may have held the focus gain. The last focus event that did arrive is a loss, each time.
    [Fact]
    public void MarkBatchesSkipped_AssumesFocus_LeavesPointer()
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().In(_game).Add(Entered).Motion(1, 1, 3, 4).Add(FocusLost).Down(Scancode.S));
        Assert.Empty(rig.Changes);

        rig.Devices.MarkSkipped();
        rig.Frame(new InputBatch().In(_game).Down(Scancode.W, 'w').Wheel(5, 6));
        Assert.Equal(["+W:119"], rig.Changes);
        Assert.Equal(new Vector2(5, 6), rig.Devices.Wheel);
        Assert.Equal(new MouseSnapshot(new Vector2(3, 4), MouseButtons.None, true), rig.Devices.Mouse);

        // The assumption holds after that frame too, until the next loss.
        rig.Frame(new InputBatch().In(_game).Down(Scancode.D, 'd').Add(FocusLost));
        Assert.Equal(["+D:100", "-D:100", "-W:119"], rig.Changes);

        rig.Devices.MarkSkipped();
        rig.Frame(new InputBatch().In(_game).Motion(1, 2, 7, 8));
        Assert.Equal(new Vector2(1, 2), rig.Devices.Motion);
        Assert.Equal(new Vector2(7, 8), rig.Devices.Mouse.Position);
    }

    [Fact]
    public void MarkBatchesSkipped_ThenFocusLost_LosesFocus()
    {
        DeviceRig rig = new(_game);
        rig.Frame(new InputBatch().In(_game).Add(FocusLost));

        rig.Devices.MarkSkipped();
        rig.Frame(new InputBatch().In(_game).Down(Scancode.A, 'a').Add(FocusLost).Down(Scancode.S).Motion(1, 2, 3, 4));
        Assert.Equal(["+A:97", "-A:97"], rig.Changes);
        Assert.Equal(Vector2.Zero, rig.Devices.Motion);

        rig.Frame(new InputBatch().In(_game).Down(Scancode.S));
        Assert.Empty(rig.Changes);
    }
}
