using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class FrameStateTests
{
    [Theory]
    [InlineData(0, 600)]
    [InlineData(800, 0)]
    public void Minimised_FeedsEventsWithoutFrame(int width, int height)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        int before = FrameCount(overlay);

        fixture.FakeWindow.ChangePixelSize(new WindowSize(width, height));
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, 300, 120));
        fixture.Frame(overlay);

        // No frame: the count stays, and the motion waits in ImGui's queue for the next NewFrame.
        Assert.Equal(before, FrameCount(overlay));
        Assert.Equal(1, OverlayFixture.ReadContext(overlay, context => context.InputEventsQueue.Count));

        fixture.FakeWindow.ChangePixelSize(new WindowSize(800, 600));
        fixture.Frame(overlay);
        Assert.Equal(before + 1, FrameCount(overlay));
        Assert.Equal((300f, 120f), MouseInputTests.MousePos(overlay));
    }

    [Fact]
    public void BeginFrameWithoutLayout_KeepsFramesBalanced()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Assert.Equal((0, -1, false), FrameState(overlay));

        for (int frame = 1; frame <= 100; frame++)
        {
            fixture.Frame(overlay);

            // One frame further, open, and every earlier frame ended: ImGui records the number of the last frame ended,
            // -1 until one has.
            Assert.Equal((frame, frame == 1 ? -1 : frame - 1, true), FrameState(overlay));
        }
    }

    [Fact]
    public void TogglingWithoutLayout_KeepsFramesBalanced()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = Scancode.Grave });
        (int Count, int Ended, bool Open) expected = (0, -1, false);

        for (int frame = 1; frame <= 100; frame++)
        {
            if (frame % 3 == 0)
            {
                fixture.EnqueueKey(true, Scancode.Grave, new Keycode('`'));
            }

            if (frame % 7 == 0)
            {
                overlay.SetVisible(!overlay.IsVisible);
            }

            fixture.Frame(overlay);

            // A frame left open is ended first; a visible overlay then starts the next one.
            expected = expected.Open ? (expected.Count, expected.Count, false) : expected;
            expected = overlay.IsVisible ? (expected.Count + 1, expected.Ended, true) : expected;
            Assert.Equal(expected, FrameState(overlay));
        }

        Assert.True(expected.Count is > 30 and < 70, $"{expected.Count} frames started: the toggles didn't alternate.");
    }

    private static int FrameCount(Overlay overlay) => OverlayFixture.ReadContext(overlay, context => context.FrameCount);

    private static (int Count, int Ended, bool Open) FrameState(Overlay overlay) =>
        OverlayFixture.ReadContext(overlay, context => (context.FrameCount, context.FrameCountEnded, context.WithinFrameScope));
}
