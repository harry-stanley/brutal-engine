using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class FocusInputTests
{
    [Fact]
    public void Focus_GainedAndLost_ReachImGui()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        WindowId id = fixture.FakeWindow.Id;

        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowFocusLost));
        fixture.Frame(overlay);
        Assert.True(AppFocusLost(overlay));

        // ImGui clears AppFocusLost when a frame ends, so the lost event is sent again: only a gained event after it
        // leaves the flag clear.
        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowFocusLost));
        fixture.Platform.Enqueue(TestEvents.Plain(id, PlatformEventKind.WindowFocusGained));
        fixture.Frame(overlay);
        Assert.False(AppFocusLost(overlay));
        Assert.Equal(2, MouseInputTests.FedEvents(overlay));
    }

    private static bool AppFocusLost(Overlay overlay) => OverlayFixture.ReadIO(overlay, io => io.AppFocusLost);
}
