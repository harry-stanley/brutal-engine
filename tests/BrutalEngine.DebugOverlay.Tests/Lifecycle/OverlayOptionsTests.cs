using System;
using BrutalEngine.Platform;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Lifecycle;

public sealed class OverlayOptionsTests
{
    public static TheoryData<string> Members => ["Device", "Platform", "Window", "Logger"];

    [Fact]
    public void Defaults_HiddenWithGraveToggle()
    {
        using var fixture = new OverlayFixture();
        var options = new OverlayOptions { Device = fixture.Device, Platform = fixture.Platform, Window = fixture.Window, Logger = fixture.Logger };

        Assert.Equal(Scancode.Grave, options.ToggleKey);
        Assert.False(options.StartVisible);
        using Overlay overlay = fixture.Create(options);
        Assert.False(overlay.IsVisible);
        Assert.Equal(Scancode.Grave, overlay.ToggleKey);
    }

    [Fact]
    public void Create_NullOptions_ThrowsArgumentNull()
    {
        using var fixture = new OverlayFixture();

        ArgumentNullException seam = Assert.Throws<ArgumentNullException>(() => Overlay.Create(null!, fixture.Native, fixture.Allocator));
        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => Overlay.Create(null!));

        Assert.Equal("options", seam.ParamName);
        Assert.Equal("options", e.ParamName);
        Assert.Empty(fixture.Native.Calls);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Create_NullRequiredMember_ThrowsNamingIt(string member)
    {
        using var fixture = new OverlayFixture();

        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => Overlay.Create(WithNull(fixture.Options(), member), fixture.Native, fixture.Allocator));

        Assert.Equal("options", e.ParamName);
        Assert.Contains($"OverlayOptions.{member}", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Theory]
    [MemberData(nameof(Members))]
    public void Create_NullMemberOffOwnerThread_ThrowsArgumentNullFirst(string member)
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        OverlayOptions options = WithNull(fixture.Options(), member);

        ArgumentNullException e = Assert.Throws<ArgumentNullException>(() => other.Run(() => Overlay.Create(options, fixture.Native, fixture.Allocator)));

        Assert.Contains($"OverlayOptions.{member}", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Theory]
    [InlineData(Scancode.Unknown)]
    [InlineData((Scancode)9999)]
    public void Create_InvalidToggleKey_ThrowsNamingIt(Scancode key)
    {
        using var fixture = new OverlayFixture();

        ArgumentException e = Assert.Throws<ArgumentException>(() => Overlay.Create(fixture.Options() with { ToggleKey = key }, fixture.Native, fixture.Allocator));

        Assert.Equal("options", e.ParamName);
        Assert.Contains("OverlayOptions.ToggleKey", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void Create_InvalidToggleKeyOffOwnerThread_ThrowsArgumentFirst()
    {
        using var fixture = new OverlayFixture();
        using var other = new OwnerThread();
        OverlayOptions options = fixture.Options() with { ToggleKey = Scancode.Unknown };

        ArgumentException e = Assert.Throws<ArgumentException>(() => other.Run(() => Overlay.Create(options, fixture.Native, fixture.Allocator)));

        Assert.Contains("OverlayOptions.ToggleKey", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Theory]
    [InlineData(Scancode.F1)]
    [InlineData(Scancode.Grave)]
    public void Create_DefinedToggleKey_IsAccepted(Scancode key)
    {
        using var fixture = new OverlayFixture();

        using Overlay overlay = fixture.Create(fixture.Options() with { ToggleKey = key });

        Assert.Equal(key, overlay.ToggleKey);
    }

    [Theory]
    [InlineData(15)]
    [InlineData(4097)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void FrameHistory_OutOfRange_Throws(int frameHistory)
    {
        using var fixture = new OverlayFixture();

        ArgumentOutOfRangeException e = ThrowsAndDisposes<ArgumentOutOfRangeException>(fixture, fixture.Options() with { FrameHistory = frameHistory });

        Assert.Equal("options", e.ParamName);
        Assert.Equal(frameHistory, e.ActualValue);
        Assert.Contains("OverlayOptions.FrameHistory", e.Message, StringComparison.Ordinal);
        Assert.Contains("16..4096", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void FrameHistory_OutOfRangeOffOwnerThread_ThrowsArgumentFirst()
    {
        using var deviceThread = new OwnerThread();
        using var fixture = new OverlayFixture(deviceThread: deviceThread);

        ArgumentOutOfRangeException e = ThrowsAndDisposes<ArgumentOutOfRangeException>(fixture, fixture.Options() with { FrameHistory = 4097 });

        Assert.Contains("OverlayOptions.FrameHistory", e.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Calls);
    }

    [Fact]
    public void FrameHistory_InvalidToggleKeyToo_ThrowsForTheToggleKeyFirst()
    {
        using var fixture = new OverlayFixture();

        ArgumentException e = Assert.Throws<ArgumentException>(
            () => Overlay.Create(fixture.Options() with { FrameHistory = 0, ToggleKey = Scancode.Unknown }, fixture.Native, fixture.Allocator));

        Assert.IsNotType<ArgumentOutOfRangeException>(e);
        Assert.Contains("OverlayOptions.ToggleKey", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(4096)]
    public void FrameHistory_Bounds_Accepted(int frameHistory)
    {
        using var fixture = new OverlayFixture();

        using Overlay overlay = fixture.Create(fixture.Options() with { FrameHistory = frameHistory });

        Assert.Equal(frameHistory, overlay.Timings.Model.Capacity);
    }

    [Fact]
    public void FrameHistory_DefaultIs240()
    {
        using var fixture = new OverlayFixture();
        var options = new OverlayOptions { Device = fixture.Device, Platform = fixture.Platform, Window = fixture.Window, Logger = fixture.Logger };

        using Overlay overlay = fixture.Create(options);

        Assert.Equal(240, options.FrameHistory);
        Assert.Equal(240, overlay.Timings.Model.Capacity);
    }

    // Asserts Create throws T; an overlay created instead is disposed, so a regression fails this row alone.
    private static T ThrowsAndDisposes<T>(OverlayFixture fixture, OverlayOptions options)
        where T : Exception
    {
        Overlay? created = null;
        try
        {
            return Assert.Throws<T>(() => created = Overlay.Create(options, fixture.Native, fixture.Allocator).Value);
        }
        finally
        {
            created?.Dispose();
        }
    }

    private static OverlayOptions WithNull(OverlayOptions options, string member) => member switch
    {
        "Device" => options with { Device = null! },
        "Platform" => options with { Platform = null! },
        "Window" => options with { Window = null! },
        "Logger" => options with { Logger = null! },
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
    };
}
