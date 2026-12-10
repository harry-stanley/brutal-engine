using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Clipboard;

public sealed class ClipboardTests
{
    public static TheoryData<string> Texts => ["plain ASCII", "héllo wörld ✓ 𝄞 日本語", string.Concat(Enumerable.Repeat("ab✓𝄞", 300))];

    [Theory]
    [MemberData(nameof(Texts))]
    public void Paste_ReturnsPlatformText(string text)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Assert.True(fixture.Platform.SetClipboardText(text).IsSuccess);

        Assert.Equal(text, Paste(overlay));

        // A shorter text after it reuses the buffer, NUL-terminated at its own end.
        Assert.True(fixture.Platform.SetClipboardText("ok").IsSuccess);
        Assert.Equal("ok", Paste(overlay));
    }

    [Theory]
    [MemberData(nameof(Texts))]
    public void Copy_SetsPlatformText(string text)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        Copy(overlay, text);

        Assert.Equal([text], fixture.Platform.ClipboardWrites);
        Assert.Equal(text, fixture.Platform.GetClipboardText().Value);
    }

    [Fact]
    public void FailingPlatform_PastesEmptyAndWarnsOnce()
    {
        using var fixture = new OverlayFixture();
        var platform = new ScriptedPlatform(fixture.Platform);
        using Overlay overlay = fixture.Create(fixture.Options() with { Platform = platform });
        Assert.True(fixture.Platform.SetClipboardText("earlier").IsSuccess);
        Assert.Equal("earlier", Paste(overlay));

        platform.FailClipboard = true;
        Assert.Equal(string.Empty, Paste(overlay));
        Assert.Equal(string.Empty, Paste(overlay));
        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("IPlatform.GetClipboardText", warning, StringComparison.Ordinal);
        Assert.Contains("the OS refused", warning, StringComparison.Ordinal);

        // The setter logs its own first failure once.
        Copy(overlay, "lost");
        Copy(overlay, "lost");
        Assert.Equal(["GetClipboardText", "GetClipboardText", "SetClipboardText", "SetClipboardText"], platform.Refused);
        Assert.Equal(2, fixture.Warnings().Length);
        Assert.Contains("IPlatform.SetClipboardText", fixture.Warnings()[1], StringComparison.Ordinal);
        Assert.Equal(["earlier"], fixture.Platform.ClipboardWrites);
    }

    [Fact]
    public void ThrowingPlatform_DoesNotCrossNativeBoundary()
    {
        using var fixture = new OverlayFixture();
        var platform = new ScriptedPlatform(fixture.Platform);
        using Overlay overlay = fixture.Create(fixture.Options() with { Platform = platform });
        Assert.True(fixture.Platform.SetClipboardText("earlier").IsSuccess);
        Assert.Equal("earlier", Paste(overlay));

        // An exception leaving an [UnmanagedCallersOnly] callback would end the test process here.
        platform.ThrowFromClipboard = new InvalidOperationException("clipboard exploded");
        Assert.Equal(string.Empty, Paste(overlay));
        Assert.Equal(string.Empty, Paste(overlay));
        string warning = Assert.Single(fixture.Warnings());
        Assert.Contains("clipboard exploded", warning, StringComparison.Ordinal);

        Copy(overlay, "lost");
        Copy(overlay, "lost");
        Assert.Equal(4, platform.Refused.Count);
        Assert.Equal(2, fixture.Warnings().Length);
        Assert.Contains("clipboard exploded", fixture.Warnings()[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Dispose_FreesBufferAndHandle()
    {
        using var fixture = new OverlayFixture();
        var native = new RecordingImGuiNative();

        WeakReference overlay = CreatePasteAndDispose(fixture, native);

        // Unregistered before the context went, then the buffer freed (the fixture checks for leaks) and the handle too:
        // only the handle could keep the overlay alive.
        Assert.Equal((0, 0, 0), native.AtDestroy);
        Assert.Equal(0, fixture.Allocator.LiveAllocationCount);
        Assert.False(Collected(overlay).IsAlive);
    }

    [Fact]
    public void Dispose_ThrowingDestroyContext_StillFreesBufferAndHandle()
    {
        using var fixture = new OverlayFixture();
        var native = new RecordingImGuiNative { FailDestroy = new InvalidOperationException("injected") };

        WeakReference overlay = CreatePasteAndDisposeThrowing(fixture, native);

        // The exception surfaced, yet the buffer is freed and the handle too (only it could keep the overlay alive).
        Assert.Equal(0, fixture.Allocator.LiveAllocationCount);
        Assert.False(Collected(overlay).IsAlive);
    }

    [Fact]
    public void Paste_EmptyPlatformText_ReturnsEmptyWithoutWarning()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        Assert.True(fixture.Platform.SetClipboardText("earlier").IsSuccess);
        Assert.Equal("earlier", Paste(overlay));

        Assert.True(fixture.Platform.SetClipboardText(string.Empty).IsSuccess);

        Assert.Equal(string.Empty, Paste(overlay));
        Assert.Empty(fixture.Warnings());
    }

    [Fact]
    public void Paste_LoneSurrogate_ReachesImGuiAsReplacementCharacter()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        Assert.True(fixture.Platform.SetClipboardText("a\uD800b").IsSuccess);

        Assert.Equal("a\uFFFDb", Paste(overlay));
        Assert.Empty(fixture.Warnings());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedCreate_FreesBufferAndHandle(bool throws)
    {
        using var fixture = new OverlayFixture();

        // Both fail after the buffer and the handle exist: a returned Unsupported, or a throw once the context exists.
        if (throws)
        {
            fixture.Native.FailAfterSetOwnContext = new InvalidOperationException("injected");
        }
        else
        {
            fixture.Native.LayoutMatches = false;
        }

        WeakReference allocator = CreateFailing(fixture, throws);

        Assert.Equal(1, fixture.Allocator.TotalAllocationCount);
        Assert.Equal(0, fixture.Allocator.LiveAllocationCount);
        Assert.Equal(throws ? 1 : 0, fixture.Native.Destroyed.Count);
        Assert.False(Collected(allocator).IsAlive);
    }

    internal static string Paste(Overlay overlay) =>
        OverlayFixture.ReadContext(overlay, _ => Encoding.UTF8.GetString(ImGui.GetClipboardText().AsSpan()));

    internal static void Copy(Overlay overlay, string text)
    {
        byte[] terminated = Encoding.UTF8.GetBytes(text + "\0");
        OverlayFixture.Draw(overlay, () => ImGui.SetClipboardText(new ImString((ReadOnlySpan<byte>)terminated)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreatePasteAndDispose(OverlayFixture fixture, RecordingImGuiNative native)
    {
        Overlay overlay = Overlay.Create(fixture.Options(), native, fixture.Allocator).Value;
        Assert.NotEqual((nint)0, OverlayFixture.ReadContext(overlay, context => context.PlatformIO.Platform_ClipboardUserData));
        Assert.True(fixture.Platform.SetClipboardText(new string('x', 1000)).IsSuccess);
        Assert.Equal(1000, Paste(overlay).Length);
        Assert.Equal(1, fixture.Allocator.LiveAllocationCount);
        overlay.Dispose();
        return new WeakReference(overlay);
    }

    /// <summary>Like <see cref="CreatePasteAndDispose"/>, with a <c>DestroyContext</c> that throws.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreatePasteAndDisposeThrowing(OverlayFixture fixture, RecordingImGuiNative native)
    {
        Overlay overlay = Overlay.Create(fixture.Options(), native, fixture.Allocator).Value;
        Assert.True(fixture.Platform.SetClipboardText("text").IsSuccess);
        Assert.Equal("text", Paste(overlay));
        Assert.Equal(1, fixture.Allocator.LiveAllocationCount);

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(overlay.Dispose);
        Assert.Equal("injected", e.Message);
        overlay.Dispose();
        return new WeakReference(overlay);
    }

    /// <summary>
    /// A failing <c>Create</c> with an allocator only the overlay refers to: it stays alive only if the overlay does.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference CreateFailing(OverlayFixture fixture, bool throws)
    {
        var allocator = new ForwardingAllocator(fixture.Allocator);
        if (throws)
        {
            InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Overlay.Create(fixture.Options(), fixture.Native, allocator));
            Assert.Equal("injected", e.Message);
        }
        else
        {
            Assert.Equal(ErrorKind.Unsupported, Overlay.Create(fixture.Options(), fixture.Native, allocator).Error.Kind);
        }

        return new WeakReference(allocator);
    }

    private static WeakReference Collected(WeakReference reference)
    {
        for (int i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        return reference;
    }
}
