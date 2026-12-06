using System;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Input;

public sealed class DisplayScaleTests
{
    [Theory]
    [InlineData(1f)]
    [InlineData(1.5f)]
    [InlineData(2f)]
    public void BeginFrame_SetsDisplaySizeAndScale(float scale)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        // Changed after Create, so a value read once at creation would be stale. Odd sides keep the quotients fractional.
        fixture.FakeWindow.ChangePixelSize(new WindowSize(1001, 601));
        fixture.FakeWindow.ChangeDisplayScale(scale);
        fixture.Frame(overlay);

        (float width, float height, float scaleX, float scaleY) = OverlayFixture.ReadIO(
            overlay, io => (io.DisplaySize.X, io.DisplaySize.Y, io.DisplayFramebufferScale.X, io.DisplayFramebufferScale.Y));
        Assert.Equal(1001f / scale, width);
        Assert.Equal(601f / scale, height);
        Assert.Equal(scale, scaleX);
        Assert.Equal(scale, scaleY);
    }

    [Fact]
    public void BeginFrame_ScaleChangedBetweenFrames_ReadsTheNewScale()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();
        fixture.FakeWindow.ChangePixelSize(new WindowSize(1000, 600));
        fixture.Frame(overlay);

        fixture.FakeWindow.ChangeDisplayScale(2f);
        fixture.Frame(overlay);

        Assert.Equal((500f, 300f, 2f), OverlayFixture.ReadIO(overlay, io => (io.DisplaySize.X, io.DisplaySize.Y, io.DisplayFramebufferScale.X)));
    }

    [Fact]
    public void BeginFrame_ZeroDelta_ClampsDeltaTime()
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.Frame(overlay, TimeSpan.Zero);

        Assert.Equal(0.0001f, OverlayFixture.ReadIO(overlay, io => io.DeltaTime));
    }

    [Theory]
    [InlineData(250_000, 0.025f)]
    [InlineData(2, 0.0001f)]
    [InlineData(1_001, 0.0001001f)]
    [InlineData(-10_000, 0.0001f)]
    public void BeginFrame_Delta_SetsDeltaTimeInSeconds(long ticks, float expected)
    {
        using var fixture = new OverlayFixture();
        using Overlay overlay = fixture.Create();

        fixture.Frame(overlay, TimeSpan.FromTicks(ticks));

        Assert.Equal(expected, OverlayFixture.ReadIO(overlay, io => io.DeltaTime));
    }
}
