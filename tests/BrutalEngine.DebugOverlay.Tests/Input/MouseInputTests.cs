using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class MouseInputTests
{
    public static TheoryData<float, float> ScalesAndDensities => new()
    {
        { 1f, 1f }, { 1f, 2f }, { 1.5f, 1f }, { 1.5f, 2f }, { 2f, 1f }, { 2f, 2f },
    };

    // ImGui's numbering (imgui.h, ImGuiMouseButton): left 0, right 1, middle 2, then the two extra buttons; each at pixel
    // density 1 and 2, since the button's position is converted like the motion's.
    public static TheoryData<MouseButton, int, float> ButtonNumbers => new()
    {
        { MouseButton.Left, 0, 1f }, { MouseButton.Right, 1, 1f }, { MouseButton.Middle, 2, 1f }, { MouseButton.X1, 3, 1f }, { MouseButton.X2, 4, 1f },
        { MouseButton.Left, 0, 2f }, { MouseButton.Right, 1, 2f }, { MouseButton.Middle, 2, 2f }, { MouseButton.X1, 3, 2f }, { MouseButton.X2, 4, 2f },
    };

    [Theory]
    [MemberData(nameof(ScalesAndDensities))]
    public void MouseMotion_ReachesImGuiInContentUnits(float scale, float density)
    {
        using var fixture = new OverlayFixture(pixelDensity: density);
        using Overlay overlay = fixture.Create();
        fixture.FakeWindow.ChangeDisplayScale(scale);

        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, 300, 120));
        fixture.Frame(overlay);

        // Window coordinates × density / scale; every expected value is a whole number, so ImGui's flooring keeps it.
        Assert.Equal((300 * density / scale, 120 * density / scale), MousePos(overlay));
    }

    [Theory]
    [MemberData(nameof(ButtonNumbers))]
    public void MouseButton_ReachesImGuiByNumber(MouseButton button, int number, float density)
    {
        using var fixture = new OverlayFixture(pixelDensity: density);
        using Overlay overlay = fixture.Create();
        fixture.FakeWindow.ChangeDisplayScale(2f);
        WindowId id = fixture.FakeWindow.Id;
        fixture.Platform.Enqueue(TestEvents.Motion(id, 10, 10));
        fixture.Frame(overlay);

        // ImGui applies a position queued after a button change only in the next frame, so the position read back after
        // NewFrame is the button event's only when it was sent before the button.
        fixture.Platform.Enqueue(TestEvents.Button(id, button, true, 300, 120));
        fixture.Frame(overlay);
        Assert.Equal((150f * density, 60f * density), MousePos(overlay));
        Assert.Equal(Enumerable.Range(0, 5).Select(n => n == number), MouseDown(overlay));

        fixture.Platform.Enqueue(TestEvents.Button(id, button, false, 302, 124));
        fixture.Frame(overlay);
        Assert.Equal((151f * density, 62f * density), MousePos(overlay));
        Assert.Equal(new bool[5], MouseDown(overlay));
    }

    [Theory]
    [InlineData(MouseButton.None)]
    [InlineData((MouseButton)6)]
    public void MouseButton_None_IsSkipped(MouseButton button)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;
        fixture.Platform.Enqueue(TestEvents.Motion(id, 10, 10));
        fixture.Frame(overlay);

        fixture.Platform.Enqueue(TestEvents.Button(id, button, true, 300, 120));
        fixture.Frame(overlay);

        Assert.Equal((10f, 10f), MousePos(overlay));
        Assert.Equal(new bool[5], MouseDown(overlay));
        Assert.Equal(0, FedEvents(overlay));
    }

    [Theory]
    [InlineData(2.5f, -1.5f)]
    [InlineData(-3f, 2f)]
    public void MouseWheel_NegatesX(float x, float y)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.Platform.Enqueue(TestEvents.Wheel(fixture.FakeWindow.Id, x, y));
        fixture.Frame(overlay);

        Assert.Equal((-x, y), OverlayFixture.ReadIO(overlay, io => (io.MouseWheelH, io.MouseWheel)));
    }

    [Fact]
    public void MouseLeft_SetsNoMousePosition()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;
        fixture.Platform.Enqueue(TestEvents.Motion(id, 10, 10));
        fixture.Frame(overlay);

        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowMouseLeft));
        fixture.Frame(overlay);

        Assert.Equal((-float.MaxValue, -float.MaxValue), MousePos(overlay));
        Assert.False(OverlayFixture.ReadIO(overlay, _ => ImGui.IsMousePosValid()));
    }

    internal static (float X, float Y) MousePos(Overlay overlay) => OverlayFixture.ReadIO(overlay, io => (io.MousePos.X, io.MousePos.Y));

    internal static bool[] MouseDown(Overlay overlay) =>
        OverlayFixture.ReadIO(overlay, io => Enumerable.Range(0, 5).Select(n => (bool)io.MouseDown[n]).ToArray());

    /// <summary>How many input events ImGui processed in the current frame (its input trail).</summary>
    internal static int FedEvents(Overlay overlay) => OverlayFixture.ReadContext(overlay, context => context.InputEventsTrail.Count);
}
