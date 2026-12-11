using System;
using BrutalEngine.Core;
using BrutalEngine.Core.Memory;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Lifecycle;

public sealed class OverlayLifecycleTests
{
    [Fact]
    public void Create_OnFakeDevice_Succeeds()
    {
        using var fixture = new OverlayFixture();

        Result<Overlay> result = Overlay.Create(fixture.Options());

        Assert.True(result.IsSuccess, result.ToString());
        using Overlay overlay = result.Value;
        Assert.NotEqual(0, overlay.Context);
        Assert.IsType<HeapAllocator>(overlay.Allocator);
        Assert.Equal("DebugOverlay", overlay.Log.Name);
    }

    [Fact]
    public void Create_ThroughSeam_KeepsTheGivenAllocator()
    {
        using var fixture = new OverlayFixture();

        using Overlay overlay = fixture.Create();

        Assert.Same(fixture.Allocator, overlay.Allocator);
        Assert.Equal(["GetCurrentContext", "CheckVersionAndDataLayout", "CreateContext", "SetCurrentContext", "SetCurrentContext"], fixture.Native.Calls);
    }

    [Fact]
    public void Dispose_DestroysContext()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        nint context = overlay.Context;

        overlay.Dispose();

        Assert.Equal([context], fixture.Native.Created);
        Assert.Equal([context], fixture.Native.Destroyed);
        Assert.Equal(0, overlay.Context);
    }

    [Fact]
    public void Dispose_Twice_DoesNothing()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        overlay.Dispose();

        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Single(fixture.Native.Destroyed);
    }

    [Fact]
    public void EnterScope_AfterDispose_ThrowsObjectDisposed()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => overlay.EnterScope().Dispose());

        Assert.Contains(nameof(Overlay), e.ObjectName, StringComparison.Ordinal);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }

    [Fact]
    public void Capture_AfterDispose_ThrowsObjectDisposed()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => overlay.Capture);

        Assert.Equal(typeof(Overlay).FullName, e.ObjectName);
    }

    [Theory]
    [InlineData("IsVisible")]
    [InlineData("SetVisible")]
    public void Visibility_AfterDispose_ThrowsObjectDisposed(string member)
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => OverlayThreadTests.CallVisibility(overlay, member));

        Assert.Equal(typeof(Overlay).FullName, e.ObjectName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }

    [Fact]
    public void Create_DisposedDevice_ThrowsObjectDisposed()
    {
        using var fixture = new OverlayFixture();
        fixture.Device.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Contains("GraphicsDevice", e.ObjectName, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_DisposedWindow_ThrowsObjectDisposed()
    {
        using var fixture = new OverlayFixture();
        fixture.Window.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Contains("FakePlatformWindow", e.ObjectName, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_DisposedLogger_ThrowsObjectDisposedBeforeAnyNativeCall()
    {
        using var fixture = new OverlayFixture();
        fixture.Logger.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Contains("Logging.Logger", e.ObjectName, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void BeginFrame_AfterDispose_ThrowsObjectDisposed()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(
            () => overlay.BeginFrame(new OverlayInput { Events = default, Delta = TimeSpan.Zero }));

        Assert.Contains(nameof(Overlay), e.ObjectName, StringComparison.Ordinal);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }

    [Fact]
    public void BeginFrame_AfterDisposeWithDisposedWindow_ThrowsForTheOverlay()
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        fixture.Window.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(
            () => overlay.BeginFrame(new OverlayInput { Events = default, Delta = TimeSpan.Zero }));

        Assert.Equal(typeof(Overlay).FullName, e.ObjectName);
    }

    [Fact]
    public void BeginFrame_DisposedWindow_ThrowsBeforeAnyImGuiCall()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;
        fixture.Window.Dispose();

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(
            () => overlay.BeginFrame(new OverlayInput { Events = default, Delta = TimeSpan.Zero }));

        Assert.Contains("FakePlatformWindow", e.ObjectName, StringComparison.Ordinal);
        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Equal(0, OverlayFixture.ReadContext(overlay, context => context.FrameCount));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Layout_AfterDispose_ThrowsObjectDisposed(bool frameStarted)
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        if (frameStarted)
        {
            fixture.Frame(overlay);
        }

        // Without a started frame, nothing but Layout's own check can throw.
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(() => overlay.Layout(default));

        Assert.Equal(typeof(Overlay).FullName, e.ObjectName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Equal(0, overlay.Timings.Model.Count);
    }

    [Theory]
    [InlineData(800)]
    [InlineData(0)]
    public void Record_AfterDispose_ThrowsObjectDisposed(int width)
    {
        using var fixture = new OverlayFixture();
        Overlay overlay = fixture.Create();
        overlay.Dispose();
        int calls = fixture.Native.Calls.Count;

        // The disposal check comes before the target's (width 0).
        ObjectDisposedException e = Assert.Throws<ObjectDisposedException>(
            () => overlay.Record(default, new OverlayTarget(default, width, 600, Graphics.TextureFormat.Rgba8Unorm)));

        Assert.Equal(typeof(Overlay).FullName, e.ObjectName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }
}
