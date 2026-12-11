using System;
using BrutalEngine.Core;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// The host's debug overlay module (docs/design/runtime.md section 9, docs/design/debug-overlay.md section 6): when it is
/// installed, and its start and stop.
/// </summary>
public sealed class OverlayModuleTests
{
    [Theory]
    [InlineData("on")]
    [InlineData("NoSurface")]
    [InlineData("switch off")]
    [InlineData("option off")]
    public void Installed_OnlyInDevelopmentBuildsWithGraphics(string run)
    {
        using OverlayRig rig = new() { RealOverlay = true, DevelopmentBuild = run != "switch off" };
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with
        {
            FrameLimit = 3,
            Headless = run == "NoSurface" ? HeadlessMode.NoSurface : HeadlessMode.None,
            DebugOverlay = run != "option off",
        }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        bool installed = run == "on";
        Assert.Equal(installed ? [new ModuleStatus("DebugOverlay", ModuleState.Started, null)] : [], game.Statuses);

        // The device measures pass times only for the overlay; NoSurface has no device.
        GraphicsFeatures? optional = run == "NoSurface" ? null : rig.Device.Request.OptionalFeatures;
        Assert.Equal(run == "NoSurface" ? null : installed ? GraphicsFeatures.TimestampQueries : GraphicsFeatures.None, optional);
    }

    [Fact]
    public void Start_CreatesOverlay_StopDisposesBeforeDevice()
    {
        using OverlayRig rig = new();
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 1 }));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        EngineContext context = game.Context!;
        OverlayOptions options = rig.Overlay.Options;
        Assert.Same(context.Graphics, options.Device);
        Assert.Same(context.Platform, options.Platform);
        Assert.Same(context.Window, options.Window);
        Assert.Same(context.Logger, options.Logger);
        Assert.Same(rig.LogTail, options.LogTail);
        Assert.Equal(1, rig.Overlay.Closes);
        Assert.Equal("overlay close, device live, window live", rig.Journal[^1]);
        Assert.Equal(FakeBackendOperation.Dispose, rig.Device.Calls[^1].Operation);
    }

    [Fact]
    public void StartFailure_DegradesAndExitsZero()
    {
        using OverlayRig rig = new() { RealOverlay = true };
        EngineError error = new(ErrorKind.OutOfMemory, "No room for the shader.");
        rig.Backend.Script.FailNext(FakeBackendOperation.CreateShaderModule, error);
        OverlayGame game = new();

        HostRunResult result = rig.Run(game, rig.Options(o => o with { FrameLimit = 3 }));

        Assert.Equal((HostExitCode.Success, 3L), (result.ExitCode, result.FramesRun));
        ModuleStatus status = Assert.Single(game.Statuses);
        Assert.Equal(("DebugOverlay", ModuleState.Degraded), (status.Name, status.State));
        Assert.Equal(error.Message, status.Error?.Message);
        Assert.Equal(HostStep.Modules, Assert.Single(result.Degradations).Step);
        // The one warning besides the splash's (turned off here) is the registry's.
        string warning = Assert.Single(rig.LogLines("Warning", "Runtime"), line => !line.StartsWith("The splash is turned off", StringComparison.Ordinal));
        Assert.Contains("'DebugOverlay'", warning, StringComparison.Ordinal);
        Assert.Empty(rig.LogLines("Warning", "DebugOverlay"));
    }
}
