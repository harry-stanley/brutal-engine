using System;
using System.IO;
using BrutalEngine.Core;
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

    private static Result<(IGraphicsBackend Backend, string? LoaderPath)> Backend(GraphicsHarness harness, string? loaderPath) =>
        (harness.Options().Backends.Graphics!, loaderPath);
}
