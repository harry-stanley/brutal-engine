using System;
using System.Text;
using Brutal.ImGuiApi;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay.Internal;
using Xunit;

namespace BrutalEngine.DebugOverlay.Tests.Context;

public sealed class NativeLibraryTests
{
    private const string UnavailableText = "the ImGui native library couldn't be loaded";

    public static TheoryData<string> LoadFailures => ["DllNotFound", "EntryPointNotFound", "BadImageFormat"];

    [Theory]
    [MemberData(nameof(LoadFailures))]
    public void Create_LoadFailure_ReturnsUnavailable(string failure)
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.FailGetCurrentContext = LoadFailure(failure);

        Result<Overlay> result = Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.Unavailable, result.Error.Kind);
        Assert.Contains(UnavailableText, result.Error.Message, StringComparison.Ordinal);
        Assert.Equal(["GetCurrentContext"], fixture.Native.Calls);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Create_LayoutMismatch_ReturnsUnsupported()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.LayoutMatches = false;

        Result<Overlay> result = Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.Unsupported, result.Error.Kind);
        Assert.Contains($"version and data layout (ImGui {Constants.IMGUI_VERSION})", result.Error.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Native.Created);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Theory]
    [MemberData(nameof(LoadFailures))]
    public void Create_NativeFailure_LeavesNoContext(string failure)
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.FailSetOwnContext = LoadFailure(failure);

        Result<Overlay> result = Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator);

        Assert.Equal(ErrorKind.Unavailable, result.Error.Kind);
        Assert.Contains(UnavailableText, result.Error.Message, StringComparison.Ordinal);
        Assert.Single(fixture.Native.Created);
        Assert.Equal(fixture.Native.Created, fixture.Native.Destroyed);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Create_UnexpectedFailureAfterContext_DestroysContextAndThrows()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.FailSetOwnContext = new InvalidOperationException("injected");

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Equal("injected", e.Message);
        Assert.Single(fixture.Native.Created);
        Assert.Equal(fixture.Native.Created, fixture.Native.Destroyed);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Create_LoadFailureWithOwnContextCurrent_RestoresPreviousContext()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.FailAfterSetOwnContext = new EntryPointNotFoundException("injected");

        Result<Overlay> result = Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator);

        Assert.Equal(ErrorKind.Unavailable, result.Error.Kind);
        Assert.Contains(UnavailableText, result.Error.Message, StringComparison.Ordinal);
        Assert.Single(fixture.Native.Created);
        Assert.Equal(fixture.Native.Created, fixture.Native.Destroyed);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Create_UnexpectedFailureWithOwnContextCurrent_RestoresPreviousContextAndThrows()
    {
        using var fixture = new OverlayFixture();
        using var sentinel = new SentinelContext();
        fixture.Native.FailAfterSetOwnContext = new InvalidOperationException("injected");

        InvalidOperationException e = Assert.Throws<InvalidOperationException>(() => Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator));

        Assert.Equal("injected", e.Message);
        Assert.Single(fixture.Native.Created);
        Assert.Equal(fixture.Native.Created, fixture.Native.Destroyed);
        Assert.Equal(sentinel.Context, ImGuiProbe.Current);
    }

    [Fact]
    public void Create_LoadFailureThenWorkingLibrary_Succeeds()
    {
        using var fixture = new OverlayFixture();
        fixture.Native.FailGetCurrentContext = new DllNotFoundException("injected");
        Assert.True(Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator).IsFailure);

        using Overlay overlay = Overlay.Create(fixture.Options(), fixture.Native, fixture.Allocator).Value;

        Assert.NotEqual(0, overlay.Context);
    }

    [Fact]
    public void Version_IsTheBindingsImGuiVersion()
    {
        Assert.Equal(Encoding.UTF8.GetBytes(Constants.IMGUI_VERSION), ImGuiNative.Version.ToArray());
    }

    [Fact]
    public void RealLibrary_MatchesTheBindingsVersionAndLayout()
    {
        lock (ImGuiSerialisation.Lock)
        {
            Assert.True(new ImGuiNative().CheckVersionAndDataLayout());
        }
    }

    private static Exception LoadFailure(string failure) => failure switch
    {
        "DllNotFound" => new DllNotFoundException("injected"),
        "EntryPointNotFound" => new EntryPointNotFoundException("injected"),
        "BadImageFormat" => new BadImageFormatException("injected"),
        _ => throw new ArgumentOutOfRangeException(nameof(failure), failure, null),
    };
}
