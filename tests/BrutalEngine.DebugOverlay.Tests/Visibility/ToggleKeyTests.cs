using System.Linq;
using Brutal.ImGuiApi;
using Brutal.ImGuiApi.Internal;
using BrutalEngine.DebugOverlay.Tests.Input;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Visibility;

public sealed class ToggleKeyTests
{
    private static readonly Keycode _grave = new('`');

    [Fact]
    public void ToggleMidBatch_FeedsOnlyLaterEvents()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(Hidden(fixture));

        fixture.EnqueueKey(true, Scancode.A, new Keycode('a'));
        fixture.EnqueueKey(true, Scancode.Grave, _grave);
        fixture.EnqueueKey(true, Scancode.B, new Keycode('b'));
        fixture.Frame(overlay);

        Assert.True(overlay.IsVisible);
        Assert.Equal([ImGuiKey.B], OverlayFixture.KeysDown(overlay));

        // Hiding mid-batch: the press after the toggle isn't fed, so it waits in no queue.
        fixture.EnqueueKey(true, Scancode.Grave, _grave);
        fixture.EnqueueKey(true, Scancode.D, new Keycode('d'));
        fixture.Frame(overlay);

        Assert.False(overlay.IsVisible);
        Assert.DoesNotContain(ImGuiKey.D, QueuedKeys(overlay));
    }

    [Fact]
    public void ToggleKeyEvents_NeverReachImGui()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = Scancode.Grave });

        // A repeat and a release don't toggle, and still aren't fed.
        fixture.EnqueueKey(true, Scancode.Grave, _grave, repeat: true);
        fixture.EnqueueKey(false, Scancode.Grave, _grave);
        fixture.Frame(overlay);
        Assert.True(overlay.IsVisible);
        Assert.Empty(OverlayFixture.KeyTrail(overlay));

        fixture.EnqueueKey(true, Scancode.Grave, _grave);
        fixture.Frame(overlay);
        Assert.False(overlay.IsVisible);
        Assert.Equal(0, VisibilityTests.QueuedEvents(overlay));

        fixture.EnqueueKey(true, Scancode.Grave, _grave);
        fixture.EnqueueKey(false, Scancode.Grave, _grave);
        fixture.Frame(overlay);
        Assert.True(overlay.IsVisible);
        Assert.DoesNotContain(OverlayFixture.KeyTrail(overlay), e => e.Key == ImGuiKey.GraveAccent);
        Assert.Empty(OverlayFixture.KeysDown(overlay));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Repeat_IsIgnored(bool visible)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(Hidden(fixture) with { StartVisible = visible });

        fixture.EnqueueKey(true, Scancode.Grave, _grave, repeat: true);
        fixture.Frame(overlay);

        Assert.Equal(visible, overlay.IsVisible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OtherWindow_IsIgnored(bool visible)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(Hidden(fixture) with { StartVisible = visible });
        using IWindow other = fixture.Platform.CreateWindow(new WindowOptions { Surface = WindowSurface.None }).Value;

        fixture.Platform.Enqueue(TestEvents.Key(other.Id, true, Scancode.Grave, _grave));
        fixture.Frame(overlay);

        Assert.Equal(visible, overlay.IsVisible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NullToggleKey_TogglesNothing(bool visible)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = null, StartVisible = visible });

        fixture.EnqueueKey(true, Scancode.Grave, _grave);
        fixture.Frame(overlay);

        Assert.Equal(visible, overlay.IsVisible);
        if (visible)
        {
            // With no toggle key, the key is an ordinary one.
            Assert.Equal([ImGuiKey.GraveAccent], OverlayFixture.KeysDown(overlay));
        }
    }

    /// <summary>The overlay's defaults: hidden, toggled by <see cref="Scancode.Grave"/>.</summary>
    private static OverlayOptions Hidden(OverlayFixture fixture) =>
        fixture.Options() with { StartVisible = false, ToggleKey = Scancode.Grave };

    private static ImGuiKey[] QueuedKeys(Overlay overlay) => OverlayFixture.ReadContext(overlay, context =>
        context.InputEventsQueue.Span.ToArray().Where(e => e.Type == ImGuiInputEventType.Key).Select(e => e.Key.Key).ToArray());
}
