using System;
using System.Linq;
using Brutal.ImGuiApi;
using BrutalEngine.DebugOverlay.Tests.Clipboard;
using BrutalEngine.DebugOverlay.Tests.Input;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Cursors;

public sealed class CursorTests
{
    /// <summary>The design note's table (section 2, "Clipboard and cursors"), written out from it.</summary>
    public static TheoryData<ImGuiMouseCursor, SystemCursor> Map => new()
    {
        { ImGuiMouseCursor.Arrow, SystemCursor.Default },
        { ImGuiMouseCursor.TextInput, SystemCursor.Text },
        { ImGuiMouseCursor.ResizeAll, SystemCursor.Move },
        { ImGuiMouseCursor.ResizeNS, SystemCursor.ResizeNs },
        { ImGuiMouseCursor.ResizeEW, SystemCursor.ResizeEw },
        { ImGuiMouseCursor.ResizeNESW, SystemCursor.ResizeNesw },
        { ImGuiMouseCursor.ResizeNWSE, SystemCursor.ResizeNwse },
        { ImGuiMouseCursor.Hand, SystemCursor.Pointer },
        { ImGuiMouseCursor.Wait, SystemCursor.Wait },
        { ImGuiMouseCursor.Progress, SystemCursor.Progress },
        { ImGuiMouseCursor.NotAllowed, SystemCursor.NotAllowed },
    };

    public enum Release
    {
        StopCapture,
        Dispose,
    }

    public enum ThrowingStep
    {
        DestroyContext,
        StopTextInput,
    }

    [Theory]
    [InlineData(ThrowingStep.DestroyContext)]
    [InlineData(ThrowingStep.StopTextInput)]
    public void Dispose_ThrowingStep_StillRestoresCursor(ThrowingStep step)
    {
        using var fixture = new OverlayFixture();
        var native = new RecordingImGuiNative();
        Overlay overlay = Overlay.Create(fixture.Options(), native, fixture.Allocator).Value;
        try
        {
            // The overlay's text input started and its cursor applied, so each later step has something to undo.
            var buffer = new ImInputString(32);
            fixture.Frame(overlay);
            Widgets.ActivateTextField(fixture, overlay, buffer);
            Widgets.TextField(overlay, buffer);
            fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Inside, Widgets.Inside));
            fixture.Frame(overlay);
            Assert.Equal(new OverlayCapture(true, true, true), overlay.Capture);
            Apply(overlay, ImGuiMouseCursor.TextInput);
            Assert.Equal([SystemCursor.Text], fixture.Platform.CursorCalls);

            if (step == ThrowingStep.DestroyContext)
            {
                native.FailDestroy = new InvalidOperationException("injected");
                Assert.Equal("injected", Assert.Throws<InvalidOperationException>(overlay.Dispose).Message);
            }
            else
            {
                // Misuse (the window must outlive the overlay): stopping its text input throws.
                fixture.FakeWindow.Dispose();
                _ = Assert.Throws<ObjectDisposedException>(overlay.Dispose);
            }

            overlay.Dispose();

            Assert.Equal([SystemCursor.Text, SystemCursor.Default], fixture.Platform.CursorCalls);
            Assert.Equal([true], fixture.Platform.CursorVisibleCalls);
            if (step == ThrowingStep.DestroyContext)
            {
                // The window is alive here: the overlay's text input is still stopped after the throw.
                Assert.Equal([true, false], fixture.FakeWindow.TextInputCalls);
            }
        }
        finally
        {
            overlay.Dispose();
        }
    }

    [Theory]
    [MemberData(nameof(Map))]
    public void Cursor_MapsToSystemCursor(ImGuiMouseCursor cursor, SystemCursor expected)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Capture(fixture, overlay);

        Apply(overlay, cursor);

        Assert.Equal([expected], fixture.Platform.CursorCalls);
        Assert.Empty(fixture.Platform.CursorVisibleCalls);
    }

    [Fact]
    public void Map_CoversEveryCursorButNone()
    {
        ImGuiMouseCursor[] mapped = Map.Select(row => row.Data.Item1).Order().ToArray();

        Assert.Equal(Enum.GetValues<ImGuiMouseCursor>().Where(c => c is not ImGuiMouseCursor.None and not ImGuiMouseCursor.COUNT).Order(), mapped);
    }

    [Fact]
    public void None_HidesCursor()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Capture(fixture, overlay);

        Apply(overlay, ImGuiMouseCursor.None);
        Assert.Equal([false], fixture.Platform.CursorVisibleCalls);
        Assert.Empty(fixture.Platform.CursorCalls);

        // A shape after None shows the cursor again.
        Apply(overlay, ImGuiMouseCursor.Hand);
        Assert.Equal([false, true], fixture.Platform.CursorVisibleCalls);
        Assert.Equal([SystemCursor.Pointer], fixture.Platform.CursorCalls);
    }

    [Fact]
    public void AppliedOnlyWhileCapturingMouseAndOnChange()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        Assert.False(overlay.Capture.Mouse);

        Apply(overlay, ImGuiMouseCursor.TextInput);
        Assert.Empty(fixture.Platform.CursorCalls);
        Assert.Empty(fixture.Platform.CursorVisibleCalls);

        Capture(fixture, overlay);
        Apply(overlay, ImGuiMouseCursor.TextInput);
        Assert.Equal([SystemCursor.Text], fixture.Platform.CursorCalls);

        // Unchanged, in this frame and the next: nothing more.
        Apply(overlay, ImGuiMouseCursor.TextInput);
        Widgets.Window(overlay);
        fixture.Frame(overlay);
        Assert.True(overlay.Capture.Mouse);
        Apply(overlay, ImGuiMouseCursor.TextInput);
        Assert.Equal([SystemCursor.Text], fixture.Platform.CursorCalls);

        Apply(overlay, ImGuiMouseCursor.ResizeEW);
        Assert.Equal([SystemCursor.Text, SystemCursor.ResizeEw], fixture.Platform.CursorCalls);
        Assert.Empty(fixture.Platform.CursorVisibleCalls);
    }

    [Theory]
    [InlineData(Release.StopCapture)]
    [InlineData(Release.Dispose)]
    public void StopCapture_RestoresDefaultOnce(Release release)
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();

        // The finally keeps a failed assertion from being replaced by the fixture's leak check (the overlay's buffer).
        try
        {
            Capture(fixture, overlay);
            Apply(overlay, ImGuiMouseCursor.None);
            Assert.Equal([false], fixture.Platform.CursorVisibleCalls);

            if (release == Release.StopCapture)
            {
                Widgets.Window(overlay);
                fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Outside, Widgets.Outside));
                fixture.Frame(overlay);
                Assert.False(overlay.Capture.Mouse);
                Apply(overlay, ImGuiMouseCursor.Hand);

                // Restored by the first cursor step after the capture ends.
                Assert.Equal([SystemCursor.Default], fixture.Platform.CursorCalls);
                Assert.Equal([false, true], fixture.Platform.CursorVisibleCalls);
                Apply(overlay, ImGuiMouseCursor.Hand);
                fixture.Frame(overlay);
                overlay.UpdateCursor();

                // Restored as soon as the capture ends, not only by the Dispose below.
                Assert.Equal([SystemCursor.Default], fixture.Platform.CursorCalls);
                Assert.Equal([false, true], fixture.Platform.CursorVisibleCalls);
            }

            overlay.Dispose();
            overlay.Dispose();

            Assert.Equal([SystemCursor.Default], fixture.Platform.CursorCalls);
            Assert.Equal([false, true], fixture.Platform.CursorVisibleCalls);
        }
        finally
        {
            overlay.Dispose();
        }
    }

    [Fact]
    public void Dispose_UnchangedCursor_LeavesItAlone()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        try
        {
            Capture(fixture, overlay);

            overlay.Dispose();

            Assert.Empty(fixture.Platform.CursorCalls);
            Assert.Empty(fixture.Platform.CursorVisibleCalls);
        }
        finally
        {
            overlay.Dispose();
        }
    }

    [Fact]
    public void FailedCursorCall_LogsOnce()
    {
        using var fixture = new OverlayFixture();
        var platform = new ScriptedPlatform(fixture.Platform) { FailCursor = true };
        using Overlay overlay = fixture.Create(fixture.Options() with { Platform = platform });
        Capture(fixture, overlay);
        Assert.Empty(fixture.Warnings());

        Apply(overlay, ImGuiMouseCursor.TextInput);
        Apply(overlay, ImGuiMouseCursor.None);
        Apply(overlay, ImGuiMouseCursor.Hand);

        Assert.Equal(["SetCursor", "SetCursorVisible", "SetCursorVisible", "SetCursor"], platform.Refused);
        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("IPlatform.SetCursor", warning, StringComparison.Ordinal);
        Assert.Contains("the OS refused", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void UpdateCursor_OffOwnerThreadOrDisposed_Throws()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        try
        {
            Assert.Equal("Overlay.EnterScope", Assert.Throws<Core.WrongThreadException>(() => other.Run(overlay.UpdateCursor)).ApiName);
            overlay.Dispose();
            _ = Assert.Throws<ObjectDisposedException>(overlay.UpdateCursor);
            Assert.Empty(fixture.Platform.CursorCalls);
        }
        finally
        {
            overlay.Dispose();
        }
    }

    /// <summary>Hovers a window with the mouse, so the frame that starts captures it.</summary>
    internal static void Capture(OverlayFixture fixture, Overlay overlay)
    {
        fixture.Frame(overlay);
        Widgets.Window(overlay);
        fixture.Platform.Enqueue(TestEvents.Motion(fixture.FakeWindow.Id, Widgets.Inside, Widgets.Inside));
        fixture.Frame(overlay);
        Assert.True(overlay.Capture.Mouse);
    }

    /// <summary>Sets ImGui's cursor in the open frame, then runs the overlay's cursor step.</summary>
    internal static void Apply(Overlay overlay, ImGuiMouseCursor cursor)
    {
        OverlayFixture.Draw(overlay, () => ImGui.SetMouseCursor(cursor));
        overlay.UpdateCursor();
    }
}
