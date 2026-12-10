using Brutal.ImGuiApi;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Visibility;

public sealed class FocusResyncTests
{
    private const WindowState Focused = WindowState.Visible | WindowState.InputFocus;

    [Fact]
    public void DroppedBatches_HeldKeyReadsReleased()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
        fixture.Frame(overlay);
        Assert.True(OverlayFixture.IsKeyDown(overlay, ImGuiKey.A));

        // The focus events, and any release, are in batches the host never passes; a BeginFrame still runs while the
        // window reads unfocused, which the resync needs (a loss and regain with no BeginFrame between goes unseen).
        fixture.FakeWindow.ChangeState(WindowState.Visible);
        _ = fixture.Platform.PumpEvents();
        fixture.Frame(overlay);
        fixture.FakeWindow.ChangeState(Focused);
        _ = fixture.Platform.PumpEvents();
        fixture.Frame(overlay);

        Assert.False(OverlayFixture.IsKeyDown(overlay, ImGuiKey.A));
        Assert.False(OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));
    }

    [Fact]
    public void FocusGained_ClearsKeysBeforeTheBatch()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.FakeWindow.ChangeState(WindowState.Visible);
        _ = fixture.Platform.PumpEvents();
        fixture.Frame(overlay);
        Assert.True(OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));
        fixture.Frame(overlay);

        // A press ImGui takes while it believes the window unfocused stays held: only the gain clears it.
        fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
        fixture.Frame(overlay);
        Assert.True(OverlayFixture.IsKeyDown(overlay, ImGuiKey.A));
        fixture.FakeWindow.ChangeState(Focused);
        _ = fixture.Platform.PumpEvents();
        fixture.EnqueueKey(true, Scancode.B, new Keycode('b'));
        fixture.Frame(overlay);

        Assert.Equal([ImGuiKey.B], OverlayFixture.KeysDown(overlay));
    }

    [Fact]
    public void UnchangedFocus_SendsNothing()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.Frame(overlay);
        fixture.Frame(overlay);

        Assert.Equal(0, Input.MouseInputTests.FedEvents(overlay));
        Assert.False(OverlayFixture.ReadIO(overlay, io => io.AppFocusLost));
    }
}
