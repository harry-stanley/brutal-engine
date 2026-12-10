using System.Linq;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using BrutalEngine.DebugOverlay.Internal;
using BrutalEngine.DebugOverlay.Tests.Input;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Visibility;

public sealed class VisibilityTests
{
    public enum HideBy
    {
        SetVisible,
        ToggleKeyMidBatch,
    }

    [Fact]
    public void StartVisibleFalse_StartsHidden()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { StartVisible = false });

        Assert.False(overlay.IsVisible);
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, 300, 120));
        fixture.Frame(overlay);

        // Still hidden: no frame started and the motion never reached ImGui.
        Assert.False(overlay.IsVisible);
        Assert.Equal((0, -1, false), FrameState(overlay));
        Assert.Equal(0, QueuedEvents(overlay));
    }

    [Fact]
    public void StartVisibleTrue_StartsShown()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { StartVisible = true });

        Assert.True(overlay.IsVisible);
        fixture.Frame(overlay);

        Assert.True(overlay.IsVisible);
        Assert.Equal((1, -1, true), FrameState(overlay));
    }

    [Fact]
    public void SetVisible_TakesEffectAtNextBeginFrame()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);

        overlay.SetVisible(false);
        Assert.True(overlay.IsVisible);
        fixture.Frame(overlay);
        Assert.False(overlay.IsVisible);
        Assert.Equal((1, 1, false), FrameState(overlay));

        overlay.SetVisible(true);
        Assert.False(overlay.IsVisible);
        fixture.Frame(overlay);
        Assert.True(overlay.IsVisible);
        Assert.Equal((2, 1, true), FrameState(overlay));

        // The last call before the frame wins.
        overlay.SetVisible(false);
        overlay.SetVisible(true);
        fixture.Frame(overlay);
        Assert.True(overlay.IsVisible);
        Assert.Equal((3, 2, true), FrameState(overlay));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(Scancode.Grave)]
    [InlineData(Scancode.F1)]
    public void ToggleKey_AnyThreadAndAfterDispose_ReturnsOption(Scancode? key)
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = key });

        Assert.Equal(key, overlay.ToggleKey);
        Assert.Equal(key, other.Run(() => overlay.ToggleKey));
        overlay.Dispose();
        Assert.Equal(key, overlay.ToggleKey);
        Assert.Equal(key, other.Run(() => overlay.ToggleKey));
    }

    [Fact]
    public void Hidden_TouchesNoImGuiState()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = Scancode.F1 });
        WindowId id = fixture.FakeWindow.Id;
        fixture.Frame(overlay);
        Widgets.Window(overlay);
        fixture.Platform.Enqueue(TestEvents.Motion(id, Widgets.Inside, Widgets.Inside));
        fixture.Frame(overlay);
        Assert.True(overlay.Capture.Mouse);
        overlay.SetVisible(false);
        fixture.Frame(overlay);
        (int, int, bool) frames = FrameState(overlay);
        (float, float) mouse = MouseInputTests.MousePos(overlay);
        int calls = fixture.Native.Calls.Count;

        for (int frame = 0; frame < 3; frame++)
        {
            fixture.Platform.Enqueue(TestEvents.Motion(id, 300, 120));
            fixture.Platform.Enqueue(TestEvents.Key(id, true, Scancode.A, new Keycode('a')));
            fixture.Platform.Enqueue(TestEvents.Key(id, true, Scancode.F1, Keycode.FromScancode(Scancode.F1), repeat: true));
            fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowFocusLost));
            fixture.Frame(overlay);

            // Not one native call: the overlay's context was never made current.
            Assert.Equal(calls, fixture.Native.Calls.Count);
            Assert.Equal(OverlayCapture.None, overlay.Capture);
            Assert.False(overlay.IsVisible);
        }

        Assert.Equal(frames, FrameState(overlay));
        Assert.Equal(mouse, MouseInputTests.MousePos(overlay));
        Assert.Equal(0, QueuedEvents(overlay));
        Assert.False(OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));
    }

    [Theory]
    [InlineData(HideBy.SetVisible)]
    [InlineData(HideBy.ToggleKeyMidBatch)]
    public void HidingFrame_ReportsNoCaptureAndStopsTextInput(HideBy hideBy)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { StartVisible = true, ToggleKey = Scancode.Grave });
        var buffer = new ImInputString(32);
        fixture.Frame(overlay);
        Widgets.ActivateTextField(fixture, overlay, buffer);
        Widgets.TextField(overlay, buffer);
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Inside, Widgets.Inside));
        fixture.Frame(overlay);
        Assert.Equal(new OverlayCapture(true, true, true), overlay.Capture);
        Assert.Equal([true], fixture.FakeWindow.TextInputCalls);

        if (hideBy == HideBy.SetVisible)
        {
            overlay.SetVisible(false);
        }
        else
        {
            fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
            fixture.EnqueueKey(true, Scancode.Grave, new Keycode('`'));
            fixture.EnqueueKey(true, Scancode.B, new Keycode('b'));
        }

        fixture.Frame(overlay);

        // The single frame that hides already reports nothing captured and stops the text input the overlay started.
        Assert.False(overlay.IsVisible);
        Assert.Equal(OverlayCapture.None, overlay.Capture);
        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Showing_ClearsInputAndSendsFocusFirst(bool focused)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;
        fixture.Platform.Enqueue(TestEvents.Motion(id, 300, 120));
        fixture.Frame(overlay);

        // ImGui takes a press after a move in the next frame, so the press gets a batch of its own.
        fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
        fixture.Platform.Enqueue(TestEvents.Button(id, MouseButton.Left, true, 300, 120));
        fixture.Frame(overlay);
        Assert.True(OverlayFixture.IsKeyDown(overlay, ImGuiKey.A));
        Assert.True(MouseInputTests.MouseDown(overlay)[0]);
        overlay.SetVisible(false);
        fixture.Frame(overlay);

        // The releases happen while hidden, so ImGui never sees them.
        fixture.EnqueueKey(false, Scancode.A, new Keycode('a'));
        fixture.Platform.Enqueue(TestEvents.Button(id, MouseButton.Left, false, 300, 120));
        if (!focused)
        {
            fixture.FakeWindow.ChangeState(WindowState.Visible);
        }

        fixture.Frame(overlay);
        overlay.SetVisible(true);
        fixture.Platform.Enqueue(TestEvents.Motion(id, 200, 150));
        fixture.Frame(overlay);

        Assert.Empty(OverlayFixture.KeysDown(overlay));
        Assert.Equal(new bool[5], MouseInputTests.MouseDown(overlay));
        Assert.Equal(!focused, OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));

        // The focus, when it changed, comes before the batch's motion; ImGui drops input on a focus loss, the motion too.
        (ImGuiInputEventType, float)[] expected = focused
            ? [(ImGuiInputEventType.MousePos, 200f)]
            : [(ImGuiInputEventType.Focus, 0f), (ImGuiInputEventType.MousePos, 200f)];
        Assert.Equal(expected, Trail(overlay));
        Assert.Equal(focused ? (200f, 150f) : (InputFeeder.NoMouse, InputFeeder.NoMouse), MouseInputTests.MousePos(overlay));
    }

    [Fact]
    public void Showing_PutsTheMouseAtNoMouse()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, 300, 120));
        fixture.Frame(overlay);
        overlay.SetVisible(false);
        fixture.Frame(overlay);

        overlay.SetVisible(true);
        fixture.Frame(overlay);

        // The mouse may have left while hidden: ImGui has no position until the next motion.
        Assert.Equal((InputFeeder.NoMouse, InputFeeder.NoMouse), MouseInputTests.MousePos(overlay));
    }

    [Fact]
    public void Hiding_StopsOverlayTextInputAndRestoresCursor()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        var buffer = new ImInputString(32);
        fixture.Frame(overlay);
        Widgets.ActivateTextField(fixture, overlay, buffer);
        Widgets.TextField(overlay, buffer);
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Inside, Widgets.Inside));
        fixture.Frame(overlay);
        Assert.Equal(new OverlayCapture(true, true, true), overlay.Capture);
        Cursors.CursorTests.Apply(overlay, ImGuiMouseCursor.TextInput);
        Assert.Equal([true], fixture.FakeWindow.TextInputCalls);
        Assert.Equal([SystemCursor.Text], fixture.Platform.CursorCalls);

        overlay.SetVisible(false);
        fixture.Frame(overlay);

        // Restored in the frame that hides, not a frame later.
        Assert.Equal([SystemCursor.Text, SystemCursor.Default], fixture.Platform.CursorCalls);
        Assert.Equal([true], fixture.Platform.CursorVisibleCalls);
        fixture.Frame(overlay);

        // Each once, however many hidden frames follow.
        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
        Assert.Equal([SystemCursor.Text, SystemCursor.Default], fixture.Platform.CursorCalls);
        Assert.Equal([true], fixture.Platform.CursorVisibleCalls);
    }

    [Fact]
    public void Showing_DropsEventsQueuedBeforeHiding()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = Scancode.Grave });
        fixture.Frame(overlay);

        // Fed before the toggle hides the overlay, so queued without a frame to take them.
        fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
        fixture.EnqueueKey(true, Scancode.Grave, new Keycode('`'));
        fixture.Frame(overlay);
        Assert.False(overlay.IsVisible);
        Assert.Equal(1, QueuedEvents(overlay));

        fixture.EnqueueKey(true, Scancode.Grave, new Keycode('`'));
        fixture.Frame(overlay);

        Assert.True(overlay.IsVisible);
        Assert.Empty(OverlayFixture.KeysDown(overlay));
    }

    internal static (int Count, int Ended, bool Open) FrameState(Overlay overlay) =>
        OverlayFixture.ReadContext(overlay, context => (context.FrameCount, context.FrameCountEnded, context.WithinFrameScope));

    internal static int QueuedEvents(Overlay overlay) => OverlayFixture.ReadContext(overlay, context => context.InputEventsQueue.Count);

    /// <summary>The last <c>NewFrame</c>'s processed events: each type, with the focus as 0 or 1 and a position's X.</summary>
    private static (ImGuiInputEventType Type, float X)[] Trail(Overlay overlay) => OverlayFixture.ReadContext(overlay, context =>
        context.InputEventsTrail.Span.ToArray()
            .Select(e => (e.Type, e.Type == ImGuiInputEventType.Focus ? ((bool)e.AppFocused.Focused ? 1f : 0f) : e.MousePos.PosX))
            .ToArray());
}
