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

    private static OverlayOptions WithNull(OverlayOptions options, string member) => member switch
    {
        "Device" => options with { Device = null! },
        "Platform" => options with { Platform = null! },
        "Window" => options with { Window = null! },
        "Logger" => options with { Logger = null! },
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
    };
}
