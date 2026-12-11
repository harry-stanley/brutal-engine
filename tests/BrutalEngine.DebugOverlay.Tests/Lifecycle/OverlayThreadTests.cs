using System;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Lifecycle;

public sealed class OverlayThreadTests
{
    [Fact]
    public void Create_OffDeviceThread_ThrowsWrongThread()
    {
        using var deviceThread = new OwnerThread();
        using var fixture = new OverlayFixture(deviceThread: deviceThread);

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Equal("GraphicsDevice.Statistics", e.ApiName);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_OffWindowThread_ThrowsWrongThread()
    {
        using var windowThread = new OwnerThread();
        using var fixture = new OverlayFixture(windowThread: windowThread);

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.EndsWith("State", e.ApiName, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_OffDeviceAndWindowThreads_NamesTheDeviceFirst()
    {
        using var deviceThread = new OwnerThread();
        using var windowThread = new OwnerThread();
        using var fixture = new OverlayFixture(deviceThread, windowThread);

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Equal("GraphicsDevice.Statistics", e.ApiName);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_OffWindowThreadWithDisposedLogger_ThrowsWrongThreadFirst()
    {
        using var windowThread = new OwnerThread();
        using var fixture = new OverlayFixture(windowThread: windowThread);
        fixture.Logger.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.EndsWith("State", e.ApiName, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_DeviceAndWindowOnDifferentThreads_CreatesNothing()
    {
        using var windowThread = new OwnerThread();
        using var fixture = new OverlayFixture(windowThread: windowThread);

        WrongThreadException onDeviceThread = Assert.Throws<WrongThreadException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));
        WrongThreadException onWindowThread = Assert.Throws<WrongThreadException>(
            () => windowThread.Run(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator)));

        Assert.EndsWith("State", onDeviceThread.ApiName, StringComparison.Ordinal);
        Assert.Equal("GraphicsDevice.Statistics", onWindowThread.ApiName);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Dispose_OffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(overlay.Dispose));

        Assert.Equal("Overlay.Dispose", e.ApiName);
        Assert.Empty(fixture.Native.Destroyed);
        overlay.Dispose();
        Assert.Single(fixture.Native.Destroyed);
    }

    [Fact]
    public void Dispose_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(overlay.Dispose));

        Assert.Equal("Overlay.Dispose", e.ApiName);
    }

    [Fact]
    public void EnterScope_OffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.EnterScope().Dispose()));

        Assert.Equal("Overlay.EnterScope", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }

    [Fact]
    public void EnterScope_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.EnterScope().Dispose()));

        Assert.Equal("Overlay.EnterScope", e.ApiName);
    }

    [Fact]
    public void Capture_OffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.Capture));

        Assert.Equal("Overlay.Capture", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
    }

    [Fact]
    public void Capture_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.Capture));

        Assert.Equal("Overlay.Capture", e.ApiName);
    }

    [Theory]
    [InlineData("IsVisible")]
    [InlineData("SetVisible")]
    public void Visibility_OffOwnerThread_ThrowsWrongThread(string member)
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => CallVisibility(overlay, member)));

        Assert.Equal($"Overlay.{member}", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);

        // The refused SetVisible(false) changed nothing.
        fixture.Frame(overlay);
        Assert.True(overlay.IsVisible);
    }

    [Theory]
    [InlineData("IsVisible")]
    [InlineData("SetVisible")]
    public void Visibility_DisposedOffOwnerThread_ThrowsWrongThread(string member)
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => CallVisibility(overlay, member)));

        Assert.Equal($"Overlay.{member}", e.ApiName);
    }

    /// <summary>Reads <see cref="Overlay.IsVisible"/>, or calls <see cref="Overlay.SetVisible(bool)"/> with false.</summary>
    internal static bool CallVisibility(Overlay overlay, string member)
    {
        if (member == "IsVisible")
        {
            return overlay.IsVisible;
        }

        overlay.SetVisible(false);
        return false;
    }

    [Fact]
    public void BeginFrame_OffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;

        WrongThreadException e = Assert.Throws<WrongThreadException>(
            () => other.Run(() => overlay.BeginFrame(new OverlayInput { Events = default, Delta = TimeSpan.Zero })));

        Assert.Equal("Overlay.BeginFrame", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Equal(0, OverlayFixture.ReadContext(overlay, context => context.FrameCount));
    }

    [Fact]
    public void BeginFrame_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(
            () => other.Run(() => overlay.BeginFrame(new OverlayInput { Events = default, Delta = TimeSpan.Zero })));

        Assert.Equal("Overlay.BeginFrame", e.ApiName);
    }

    [Fact]
    public void Layout_OffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        int calls = fixture.Native.Calls.Count;

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.Layout(default)));

        Assert.Equal("Overlay.Layout", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
        Assert.Equal(0, overlay.Timings.Model.Count);

        // The frame is still open: the owner's Layout finishes it.
        overlay.Layout(default);
        Assert.Equal(1, overlay.Timings.Model.Count);
    }

    [Fact]
    public void Layout_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        fixture.Frame(overlay);
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(() => other.Run(() => overlay.Layout(default)));

        Assert.Equal("Overlay.Layout", e.ApiName);
    }

    [Theory]
    [InlineData(800)]
    [InlineData(0)]
    public void Record_OffOwnerThread_ThrowsWrongThread(int width)
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        using Overlay overlay = fixture.Create();
        int calls = fixture.Native.Calls.Count;
        _ = fixture.Device.BeginFrame(out Graphics.CommandList commands);

        // The thread check comes before the target's (width 0).
        WrongThreadException e = Assert.Throws<WrongThreadException>(
            () => other.Run(() => overlay.Record(commands, new OverlayTarget(default, width, 600, Graphics.TextureFormat.Rgba8Unorm))));

        Assert.Equal("Overlay.Record", e.ApiName);
        Assert.Equal(calls, fixture.Native.Calls.Count);
        _ = fixture.Device.SubmitFrame(commands);
    }

    [Fact]
    public void Record_DisposedOffOwnerThread_ThrowsWrongThread()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        Overlay overlay = fixture.Create();
        overlay.Dispose();

        WrongThreadException e = Assert.Throws<WrongThreadException>(
            () => other.Run(() => overlay.Record(default, new OverlayTarget(default, 800, 600, Graphics.TextureFormat.Rgba8Unorm))));

        Assert.Equal("Overlay.Record", e.ApiName);
    }
}
