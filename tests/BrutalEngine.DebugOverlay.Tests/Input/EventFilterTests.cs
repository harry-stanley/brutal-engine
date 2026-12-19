using System;
using System.Collections.Generic;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class EventFilterTests
{
    // The kinds the overlay feeds; every other kind must reach ImGui as nothing.
    private static readonly PlatformEventKind[] _fedKinds =
    [
        PlatformEventKind.MouseMotion, PlatformEventKind.MouseButtonDown, PlatformEventKind.MouseButtonUp,
        PlatformEventKind.MouseWheel, PlatformEventKind.WindowMouseLeft, PlatformEventKind.WindowFocusGained,
        PlatformEventKind.WindowFocusLost, PlatformEventKind.KeyDown, PlatformEventKind.KeyUp, PlatformEventKind.TextInput,
    ];

    [Fact]
    public void OtherWindowEvents_AreSkipped()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;
        var other = new WindowId(id.Value + 7);

        // The overlay's own events first and last, another window's of every fed kind between them.
        fixture.Platform.Enqueue(TestEvents.Motion(id, 20, 20));
        fixture.Platform.Enqueue(TestEvents.Motion(other, 50, 50));
        fixture.Platform.Enqueue(TestEvents.Button(other, MouseButton.Left, true, 60, 60));
        fixture.Platform.Enqueue(TestEvents.Button(other, MouseButton.Right, false, 60, 60));
        fixture.Platform.Enqueue(TestEvents.Wheel(other, 1, 1));
        fixture.Platform.Enqueue(TestEvents.Plain(other, PlatformEventKind.WindowMouseLeft));
        fixture.Platform.Enqueue(TestEvents.Plain(other, PlatformEventKind.WindowFocusLost));
        fixture.Platform.EnqueueText(other, 1, "x"u8);
        fixture.Platform.Enqueue(TestEvents.Key(other, true, Scancode.A, new Keycode('a'), KeyModifiers.LeftControl));
        fixture.Platform.Enqueue(TestEvents.Key(other, false, Scancode.Tab, Keycode.FromScancode(Scancode.Tab), KeyModifiers.RightAlt));
        fixture.Platform.Enqueue(TestEvents.Button(id, MouseButton.Middle, true, 20, 20));
        fixture.Frame(overlay);

        // The press's own position repeats the motion's, so ImGui drops it: the motion and the press are fed.
        bool[] middleOnly = [false, false, true, false, false];
        Assert.Equal((20f, 20f), MouseInputTests.MousePos(overlay));
        Assert.Equal(middleOnly, MouseInputTests.MouseDown(overlay));
        Assert.False(OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));
        int fed = MouseInputTests.FedEvents(overlay);

        // ImGui holds some events back to the next frame (a text event after a move, for one): count those too.
        fixture.Frame(overlay);
        fed += MouseInputTests.FedEvents(overlay);
        Assert.Equal(2, fed);
        Assert.Equal((20f, 20f), MouseInputTests.MousePos(overlay));
        Assert.Equal(middleOnly, MouseInputTests.MouseDown(overlay));
        Assert.Equal(0f, OverlayFixture.ReadIO(overlay, io => io.MouseWheelH));
        Assert.Empty(TextInputTests.QueuedCharacters(overlay));
        Assert.Empty(OverlayFixture.KeysDown(overlay));
        Assert.False(OverlayFixture.ReadIO(overlay, io => io.KeyCtrl || io.KeyAlt));
    }

    [Fact]
    public void DefaultWindowEvents_AreFed()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.Platform.Enqueue(TestEvents.Motion(default, 30, 40));
        fixture.Platform.Enqueue(TestEvents.Button(default, MouseButton.Left, true, 30, 40));
        fixture.Frame(overlay);
        Assert.Equal((30f, 40f), MouseInputTests.MousePos(overlay));
        Assert.True(MouseInputTests.MouseDown(overlay)[0]);

        fixture.Platform.EnqueueText(default, 1, "q"u8);
        fixture.Platform.Enqueue(TestEvents.Wheel(default, 0, 1));
        fixture.Frame(overlay);
        Assert.Equal([(uint)'q'], TextInputTests.QueuedCharacters(overlay));
        Assert.Equal(1f, OverlayFixture.ReadIO(overlay, io => io.MouseWheel));

        fixture.Platform.Enqueue(TestEvents.Key(default, true, Scancode.Q, new Keycode('q'), KeyModifiers.LeftShift));
        fixture.Frame(overlay);
        Assert.Equal([(ImGuiKey.Mod_Shift, true), (ImGuiKey.Q, true)], OverlayFixture.KeyTrail(overlay));
    }

    [Fact]
    public void OtherKinds_AreIgnored()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;

        // ImGui drops an input event that repeats its current state, so each phase starts where most calls would count:
        // the mouse inside the window with the left button held and the app focused, then (second phase) a focus loss
        // sent just before.
        fixture.Platform.Enqueue(TestEvents.Motion(id, 10, 10));
        fixture.Platform.Enqueue(TestEvents.Button(id, MouseButton.Left, true, 10, 10));
        fixture.Frame(overlay);
        EnqueueEveryOtherKind(fixture, id);
        Assert.Equal(0, FeedAndCount(fixture, overlay));

        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowFocusLost));
        EnqueueEveryOtherKind(fixture, id);
        Assert.Equal(1, FeedAndCount(fixture, overlay));
    }

    /// <summary>
    /// Feeds the queued batch, asserting it holds every kind but the fed ones (besides the focus loss of the second
    /// phase), and returns how many events ImGui took in that frame and the next.
    /// </summary>
    private static int FeedAndCount(OverlayFixture fixture, Overlay overlay)
    {
        PlatformEventBatch batch = fixture.Platform.PumpEvents();
        var kinds = new HashSet<PlatformEventKind>();
        foreach (PlatformEvent e in batch.Events)
        {
            _ = kinds.Add(e.Kind);
        }

        _ = kinds.Remove(PlatformEventKind.WindowFocusLost);
        Assert.Equal(Enum.GetValues<PlatformEventKind>().Except(_fedKinds).Except([PlatformEventKind.None]).Order(), kinds.Order());
        overlay.BeginFrame(new OverlayInput { Events = batch, Delta = OverlayFixture.FrameDelta });
        int fed = MouseInputTests.FedEvents(overlay);
        fixture.Frame(overlay);
        return fed + MouseInputTests.FedEvents(overlay);
    }

    private static void EnqueueEveryOtherKind(OverlayFixture fixture, WindowId id)
    {
        FakePlatformWindowEvents(fixture);
        fixture.Platform.Enqueue(TestEvents.Plain(default, PlatformEventKind.QuitRequested));
        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowMoved));
        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowMouseEntered));
        fixture.Platform.Enqueue(PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.WindowDisplayChanged, id, 1), new DisplayId(1)));
        foreach (PlatformEventKind kind in (PlatformEventKind[])[PlatformEventKind.DisplayAdded, PlatformEventKind.DisplayRemoved, PlatformEventKind.DisplayCurrentModeChanged])
        {
            fixture.Platform.Enqueue(PlatformEvent.CreateDisplay(new PlatformEventHeader(kind, default, 1), new DisplayId(1)));
        }

        fixture.Platform.Enqueue(PlatformEvent.CreateDisplayScale(
            new PlatformEventHeader(PlatformEventKind.DisplayContentScaleChanged, default, 1), new DisplayId(1), 1.5f));

        // The gamepad kinds carry the default window, so they pass the window check and reach the kind switch.
        foreach (PlatformEventKind kind in (PlatformEventKind[])[
            PlatformEventKind.GamepadAdded, PlatformEventKind.GamepadRemoved, PlatformEventKind.GamepadRemapped,
            PlatformEventKind.GamepadButtonDown, PlatformEventKind.GamepadButtonUp, PlatformEventKind.GamepadAxisMotion])
        {
            fixture.Platform.Enqueue(TestEvents.Gamepad(kind));
        }
    }

    // The other window kinds through the fake window, as SDL would report them. Mouse focus stays off (its loss would
    // send a leave, which is fed) and input focus stays on (its changes are fed), and the window ends visible and
    // focused, as it started, so the sequence can run again.
    private static void FakePlatformWindowEvents(OverlayFixture fixture)
    {
        TestUtilities.FakePlatformWindow window = fixture.FakeWindow;
        window.ChangeSize(window.Size);
        window.ChangePixelSize(window.PixelSize);
        window.ChangeDisplayScale(1f);
        window.RequestClose();
        foreach (WindowState state in (WindowState[])[
            WindowState.Visible | WindowState.Minimized, WindowState.Visible | WindowState.Maximized, WindowState.Visible,
            WindowState.Visible | WindowState.Occluded, WindowState.None, WindowState.Visible])
        {
            window.ChangeState(state | WindowState.InputFocus);
        }
    }
}
