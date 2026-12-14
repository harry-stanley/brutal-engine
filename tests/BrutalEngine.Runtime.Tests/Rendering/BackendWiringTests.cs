using System;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Graphics.Vulkan;
using BrutalEngine.Platform.Sdl3;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Rendering;

/// <summary>
/// The default backends' wiring (docs/design/runtime.md section 1, "Backends"): the Vulkan backend's options, and its
/// loader path handed to the default platform, seen through stand-ins for the two default factories.
/// </summary>
public sealed class BackendWiringTests
{
    private static readonly string _requested = Path.Combine(Path.GetTempPath(), "requested", "libvulkan.so.1");

    [Theory]
    [InlineData(true)] // an explicit or bundled loader the backend preloaded
    [InlineData(false)] // the system loader
    public void LoaderPath_PassedToSdlOptions(bool preloaded)
    {
        using GraphicsHarness harness = new();
        string? loaderPath = !preloaded ? null : Path.Combine(Path.GetTempPath(), "preloaded", "libvulkan.so.1");
        VulkanBackendOptions? backendOptions = null;
        SdlPlatformOptions? sdlOptions = null;
        int liveSdlRuns = 0;
        EngineOptions options = harness.Options(o => o with
        {
            Graphics = new GraphicsSettings { VulkanLoaderPath = _requested },
            Backends = new HostBackends(),
        });

        HostRunResult result = GameHost.Execute(
            new GraphicsGame(harness),
            options,
            ref liveSdlRuns,
            (platformOptions, sdl) =>
            {
                sdlOptions = sdl;
                return harness.CreatePlatform(platformOptions);
            },
            vulkan =>
            {
                backendOptions = vulkan;
                return Backend(harness, loaderPath);
            });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(loaderPath, sdlOptions?.VulkanLibraryPath);
        Assert.Equal(_requested, backendOptions?.LoaderPath);
        Assert.Equal(AppContext.BaseDirectory, backendOptions?.AppDirectory);
        Assert.Same(harness.PlatformOptions!.Logger, backendOptions?.Logger);
        Assert.Equal(0, liveSdlRuns);
    }

    [Fact]
    public void CustomPlatform_NoLoaderPath()
    {
        using GraphicsHarness harness = new();
        int sdlCreates = 0;
        int backendCreates = 0;
        int liveSdlRuns = 0;
        EngineOptions options = harness.Options(o => o with { Backends = new HostBackends { CreatePlatform = harness.CreatePlatform } });

        HostRunResult result = GameHost.Execute(
            new GraphicsGame(harness),
            options,
            ref liveSdlRuns,
            (_, _) =>
            {
                sdlCreates++;
                return new EngineError(ErrorKind.Native, "The default platform was used.");
            },
            _ =>
            {
                backendCreates++;
                return Backend(harness, Path.Combine(Path.GetTempPath(), "preloaded", "libvulkan.so.1"));
            });

        // The default backend was created, but its loader path went nowhere: the custom factory takes only PlatformOptions,
        // and no SdlPlatformOptions were built.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal((0, 1), (sdlCreates, backendCreates));
        _ = Assert.Single(harness.Journal, entry => entry == "platform");
        Assert.Equal(0, liveSdlRuns);
    }

    // The game's request, whether the run installs the debug overlay (a development build, as tests run), and what the
    // device must be asked for: the union of the two.
    [Theory]
    [InlineData(GraphicsFeatures.SamplerAnisotropy | GraphicsFeatures.TextureCompressionAstc, false, GraphicsFeatures.SamplerAnisotropy | GraphicsFeatures.TextureCompressionAstc)] // settings only
    [InlineData(GraphicsFeatures.SamplerAnisotropy, true, GraphicsFeatures.SamplerAnisotropy | GraphicsFeatures.TimestampQueries)] // with the overlay
    [InlineData(GraphicsFeatures.TimestampQueries, true, GraphicsFeatures.TimestampQueries)] // both ask for timestamps
    [InlineData(GraphicsFeatures.None, true, GraphicsFeatures.TimestampQueries)] // the overlay only
    [InlineData(GraphicsFeatures.None, false, GraphicsFeatures.None)] // the default
    public void OptionalFeatures_PassedToDevice(GraphicsFeatures requested, bool overlay, GraphicsFeatures expected)
    {
        using GraphicsHarness harness = new();
        EngineOptions options = harness.Options(o => o with
        {
            DebugOverlay = overlay,
            Graphics = requested == GraphicsFeatures.None ? new GraphicsSettings() : new GraphicsSettings { OptionalFeatures = requested },
        });

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness), options);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        BackendDeviceRequest request = harness.Backend.LastDevice!.Request;
        Assert.Equal((expected, GraphicsFeatures.None), (request.OptionalFeatures, request.RequiredFeatures));
    }

    [Fact]
    public void OptionalFeature_Unsupported_RunContinues()
    {
        // The fake adapter has no optional features (FakeBackendScript.DefaultCapabilities).
        using GraphicsHarness harness = new();
        EngineOptions options = harness.Options(o => o with
        {
            FrameLimit = 3,
            DebugOverlay = false,
            Graphics = new GraphicsSettings { OptionalFeatures = GraphicsFeatures.TimestampQueries },
        });

        (HostRunResult result, _) = harness.Execute(new GraphicsGame(harness), options);

        // Asked for, not enabled, and the run reached its frames; the game reads what the device has.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(GraphicsFeatures.TimestampQueries, harness.Backend.LastDevice!.Request.OptionalFeatures);
        Assert.Equal(GraphicsFeatures.None, harness.Context!.Graphics!.Capabilities.Features);
    }

    [Fact]
    public void OptionalFeatures_NotAMember_ThrowsBeforeAnyBackend()
    {
        // The default backends, so both factories would be called if the run got that far.
        using GraphicsHarness harness = new();
        int sdlCreates = 0;
        int backendCreates = 0;
        int liveSdlRuns = 0;
        EngineOptions options = harness.Options(o => o with
        {
            Graphics = new GraphicsSettings { OptionalFeatures = GraphicsFeatures.SamplerAnisotropy | (GraphicsFeatures)(1L << 40) },
            Backends = new HostBackends(),
        });

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => GameHost.Execute(
            new GraphicsGame(harness),
            options,
            ref liveSdlRuns,
            (platformOptions, _) =>
            {
                sdlCreates++;
                return harness.CreatePlatform(platformOptions);
            },
            _ =>
            {
                backendCreates++;
                return Backend(harness, null);
            }));

        Assert.Equal("options", thrown.ParamName);
        Assert.Contains("EngineOptions.Graphics.OptionalFeatures", thrown.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0, 0), (sdlCreates, backendCreates, liveSdlRuns));
        Assert.Empty(harness.Journal);
        Assert.Null(harness.Backend.LastDevice);
    }

    [Fact]
    public void PresentMode_NotAMember_ThrowsBeforeAnyBackend()
    {
        // The default backends, so both factories would be called if the run got that far.
        using GraphicsHarness harness = new();
        int sdlCreates = 0;
        int backendCreates = 0;
        int liveSdlRuns = 0;
        EngineOptions options = harness.Options(o => o with
        {
            Graphics = new GraphicsSettings { PresentMode = (PresentMode)4 },
            Backends = new HostBackends(),
        });

        ArgumentOutOfRangeException thrown = Assert.Throws<ArgumentOutOfRangeException>(() => GameHost.Execute(
            new GraphicsGame(harness),
            options,
            ref liveSdlRuns,
            (platformOptions, _) =>
            {
                sdlCreates++;
                return harness.CreatePlatform(platformOptions);
            },
            _ =>
            {
                backendCreates++;
                return Backend(harness, null);
            }));

        Assert.Equal("options", thrown.ParamName);
        Assert.Contains("EngineOptions.Graphics.PresentMode", thrown.Message, StringComparison.Ordinal);
        Assert.Equal((0, 0, 0), (sdlCreates, backendCreates, liveSdlRuns));
        Assert.Empty(harness.Journal);
        Assert.Null(harness.Backend.LastDevice);
    }

    private static Result<(IGraphicsBackend Backend, string? LoaderPath)> Backend(GraphicsHarness harness, string? loaderPath) =>
        (harness.Options().Backends.Graphics!, loaderPath);
}
