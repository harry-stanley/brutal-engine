using Brutal.ImGuiApi;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class CaptureTests
{
    public enum Scenario
    {
        MouseOverWindow,
        HeldButton,
        ActiveTextField,
    }

    [Theory]
    [InlineData(Scenario.MouseOverWindow, false, true, false)]
    [InlineData(Scenario.HeldButton, true, true, false)]
    [InlineData(Scenario.ActiveTextField, true, false, true)]
    public void Capture_FollowsImGuiAfterNewFrame(Scenario scenario, bool keyboard, bool mouse, bool textInput)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        var buffer = new ImInputString(32);

        switch (scenario)
        {
            case Scenario.MouseOverWindow:
                // ImGui finds the hovered window in NewFrame: before it, its flag still says the mouse is elsewhere.
                Widgets.Window(overlay);
                fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Inside, Widgets.Inside));
                fixture.Frame(overlay);
                break;
            case Scenario.HeldButton:
                Widgets.HoldButton(fixture, overlay);
                break;
            default:
                Widgets.ActivateTextField(fixture, overlay, buffer);
                break;
        }

        var expected = new OverlayCapture(keyboard, mouse, textInput);
        Assert.Equal(expected, overlay.Capture);
        Assert.Equal(expected, ImGuiFlags(overlay));
    }

    [Fact]
    public void Capture_DescribesTheLastBatch()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;
        fixture.Frame(overlay);
        Widgets.Window(overlay);
        fixture.Platform.Enqueue(TestEvents.Motion(id, Widgets.Inside, Widgets.Inside));
        fixture.Frame(overlay);
        Assert.True(overlay.Capture.Mouse);

        // The batch that moves the mouse off the window clears it in the same frame.
        Widgets.Window(overlay);
        fixture.Platform.Enqueue(TestEvents.Motion(id, Widgets.Outside, Widgets.Outside));
        fixture.Frame(overlay);

        Assert.Equal(OverlayCapture.None, overlay.Capture);
    }

    [Fact]
    public void Capture_BeforeFirstFrame_IsNone()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        Assert.Equal(OverlayCapture.None, overlay.Capture);
    }

    [Theory]
    [InlineData(0, 600)]
    [InlineData(800, 0)]
    public void Capture_Minimised_IsNone(int width, int height)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        Widgets.HoldButton(fixture, overlay);
        Assert.Equal(new OverlayCapture(true, true, false), overlay.Capture);
        Widgets.Window(overlay, () => ImGui.Button("hold"u8, new Brutal.Numerics.float2(80f, 30f)));

        fixture.FakeWindow.ChangePixelSize(new WindowSize(width, height));
        fixture.Frame(overlay);
        Assert.Equal(OverlayCapture.None, overlay.Capture);

        // Restored, ImGui's flags come back: the button is still held.
        fixture.FakeWindow.ChangePixelSize(new WindowSize(800, 600));
        fixture.Frame(overlay);
        Assert.Equal(new OverlayCapture(true, true, false), overlay.Capture);
    }

    [Fact]
    public void None_IsAllFalse()
    {
        Assert.Equal(new OverlayCapture(false, false, false), OverlayCapture.None);
        Assert.Equal(default, OverlayCapture.None);
        Assert.False(OverlayCapture.None.Keyboard);
        Assert.False(OverlayCapture.None.Mouse);
        Assert.False(OverlayCapture.None.TextInput);
    }

    private static OverlayCapture ImGuiFlags(Overlay overlay) =>
        OverlayFixture.ReadIO(overlay, io => new OverlayCapture(io.WantCaptureKeyboard, io.WantCaptureMouse, io.WantTextInput));
}
