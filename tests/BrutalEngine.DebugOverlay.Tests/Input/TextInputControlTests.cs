using System;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class TextInputControlTests
{
    private static readonly EngineError _refused = new(ErrorKind.Native, "the OS refused text input");

    [Fact]
    public void WantTextInput_StartsTextInput()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = Started(fixture, out ImInputString buffer);

        Assert.True(overlay.Capture.TextInput);
        Assert.Equal([true], fixture.FakeWindow.TextInputCalls);
        Assert.True(fixture.FakeWindow.IsTextInputActive);

        // Still wanted: nothing more is called.
        Widgets.TextField(overlay, buffer);
        fixture.Frame(overlay);
        Assert.True(overlay.Capture.TextInput);
        Assert.Equal([true], fixture.FakeWindow.TextInputCalls);
    }

    [Fact]
    public void WantTextInputEnds_StopsOnlyWhatOverlayStarted()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = Started(fixture, out _);

        // The field isn't drawn any more, so ImGui stops wanting text input in the next frame.
        fixture.Frame(overlay);
        Assert.False(overlay.Capture.TextInput);
        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);

        fixture.Frame(overlay);
        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
    }

    [Fact]
    public void GameStartedTextInput_IsNeverStopped()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        Assert.True(fixture.FakeWindow.StartTextInput().IsSuccess);
        fixture.Frame(overlay);
        Widgets.ActivateTextField(fixture, overlay, new ImInputString(32));
        Assert.True(overlay.Capture.TextInput);

        // Already on, so not started; then neither the end of ImGui's want nor Dispose stops it.
        fixture.Frame(overlay);
        Assert.False(overlay.Capture.TextInput);
        overlay.Dispose();

        Assert.Equal([true], fixture.FakeWindow.TextInputCalls);
        Assert.True(fixture.FakeWindow.IsTextInputActive);
    }

    [Fact]
    public void Dispose_StopsTextInputOverlayStarted()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = Started(fixture, out _);

        overlay.Dispose();
        overlay.Dispose();

        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
        Assert.Empty(fixture.Warnings());
    }

    [Fact]
    public void Minimised_StopsTextInputOverlayStarted()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = Started(fixture, out _);

        fixture.FakeWindow.ChangePixelSize(new WindowSize(0, 0));
        fixture.Frame(overlay);

        Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
    }

    [Fact]
    public void StartFailure_LogsOneWarning()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        var buffer = new ImInputString(32);
        fixture.FakeWindow.FailNext(nameof(IWindow.StartTextInput), _refused);

        Widgets.ActivateTextField(fixture, overlay, buffer);
        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("IWindow.StartTextInput", warning, StringComparison.Ordinal);
        Assert.Contains(_refused.Message, warning, StringComparison.Ordinal);
        Assert.False(fixture.FakeWindow.IsTextInputActive);

        // Retried each frame: a second failure logs nothing, then a success is remembered and later stopped.
        fixture.FakeWindow.FailNext(nameof(IWindow.StartTextInput), _refused);
        Widgets.TextField(overlay, buffer);
        fixture.Frame(overlay);
        Widgets.TextField(overlay, buffer);
        fixture.Frame(overlay);
        fixture.Frame(overlay);

        Assert.Single(fixture.Warnings());
        Assert.Equal([true, true, true, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
    }

    [Fact]
    public void StopFailure_LogsOneWarning()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = Started(fixture, out _);
        fixture.FakeWindow.FailNext(nameof(IWindow.StopTextInput), _refused);

        fixture.Frame(overlay);
        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("IWindow.StopTextInput", warning, StringComparison.Ordinal);
        Assert.Contains(_refused.Message, warning, StringComparison.Ordinal);
        Assert.True(fixture.FakeWindow.IsTextInputActive);

        // Retried each frame until it succeeds; a second failure logs nothing.
        fixture.FakeWindow.FailNext(nameof(IWindow.StopTextInput), _refused);
        fixture.Frame(overlay);
        fixture.Frame(overlay);
        fixture.Frame(overlay);

        Assert.Single(fixture.Warnings());
        Assert.Equal([true, false, false, false], fixture.FakeWindow.TextInputCalls);
        Assert.False(fixture.FakeWindow.IsTextInputActive);
    }

    [Fact]
    public void StartFailureThenStopFailure_EachLogsOneWarning()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        var buffer = new ImInputString(32);
        fixture.FakeWindow.FailNext(nameof(IWindow.StartTextInput), _refused);
        Widgets.ActivateTextField(fixture, overlay, buffer);

        // The retried start succeeds; then the field isn't drawn, and the stop fails: the start's warning doesn't hide it.
        Widgets.TextField(overlay, buffer);
        fixture.Frame(overlay);
        fixture.FakeWindow.FailNext(nameof(IWindow.StopTextInput), _refused);
        fixture.Frame(overlay);

        Assert.Collection(
            fixture.Warnings(),
            w => Assert.Contains("IWindow.StartTextInput", w, StringComparison.Ordinal),
            w => Assert.Contains("IWindow.StopTextInput", w, StringComparison.Ordinal));
        Assert.Equal([true, true, false], fixture.FakeWindow.TextInputCalls);
    }

    [Fact]
    public void Dispose_WindowDisposedFirst_DestroysContextBeforeStopThrows()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = Started(fixture, out _);
        nint context = overlay.Context;
        fixture.FakeWindow.Dispose();

        // Misuse (the window must outlive the overlay): the context is destroyed first, so the window's throw leaks nothing.
        Assert.Throws<ObjectDisposedException>(overlay.Dispose);
        Assert.Equal([context], fixture.Native.Destroyed);
        Assert.Equal(0, overlay.Context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dispose_StopFailure_LogsWarning(bool earlierStopFailed)
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = Started(fixture, out _);
        if (earlierStopFailed)
        {
            // A failed stop in a frame logs the one warning; the failure at Dispose then logs nothing more.
            fixture.FakeWindow.FailNext(nameof(IWindow.StopTextInput), _refused);
            fixture.Frame(overlay);
        }

        fixture.FakeWindow.FailNext(nameof(IWindow.StopTextInput), _refused);
        overlay.Dispose();

        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("IWindow.StopTextInput", warning, StringComparison.Ordinal);
        bool[] calls = earlierStopFailed ? [true, false, false] : [true, false];
        Assert.Equal(calls, fixture.FakeWindow.TextInputCalls);
        Assert.True(fixture.FakeWindow.IsTextInputActive);
        Assert.Equal(0, overlay.Context);
    }

    /// <summary>An overlay whose ImGui wants text input, so it started the window's: the field stays active while drawn.</summary>
    private static Overlay Started(OverlayFixture fixture, out ImInputString buffer)
    {
        Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        buffer = new ImInputString(32);
        Widgets.ActivateTextField(fixture, overlay, buffer);
        return overlay;
    }
}
