using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core.Logging;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Options;

public sealed class EngineOptionsTests
{
    [Fact]
    public void Defaults_MatchNote()
    {
        // docs/design/runtime.md section 1. Literals, so a changed default fails here rather than moving both sides.
        EngineOptions options = new() { Organization = "Acme", Application = "Rocket" };

        Assert.Equal("Acme", options.Organization);
        Assert.Equal("Rocket", options.Application);
        Assert.Null(options.ApplicationVersion);
        Assert.NotNull(options.CommandLine);
        Assert.Empty(options.CommandLine);
        Assert.Equal(HeadlessMode.None, options.Headless);
        Assert.Null(options.FrameLimit);
        Assert.Null(options.UserDataDirectory);
        Assert.Null(options.ContentDirectory);
        Assert.Null(options.LeakCheck);
        Assert.True(options.DebugOverlay);
        Assert.Null(options.Allocator);

        // The nested records start at their own types' defaults.
        Assert.Equal(new WindowOptions(), options.Window);
        Assert.Equal(new FrameLoopOptions(), options.Loop);
        Assert.Equal(new WorldOptions(), options.World);

        Assert.NotNull(options.Graphics);
        Assert.Equal(AdapterSelection.Auto, options.Graphics.Adapter);
        Assert.Null(options.Graphics.Validation);
        Assert.Equal(PresentMode.Fifo, options.Graphics.PresentMode);
        Assert.Equal(2, options.Graphics.FramesInFlight);
        Assert.Null(options.Graphics.VulkanLoaderPath);
        Assert.Equal(GraphicsFeatures.None, options.Graphics.OptionalFeatures);

        Assert.NotNull(options.Logging);
        Assert.Equal(LogLevel.Information, options.Logging.MinimumLevel);
        Assert.True(options.Logging.Console);
        Assert.True(options.Logging.File);
        Assert.Equal(1000, options.Logging.MemoryTailEntries);
        Assert.Equal(256 * 1024, options.Logging.MemoryTailBytes);
        Assert.NotNull(options.Logging.AdditionalSinks);
        Assert.Empty(options.Logging.AdditionalSinks);

        Assert.NotNull(options.Backends);
        Assert.Null(options.Backends.CreatePlatform);
        Assert.Null(options.Backends.Graphics);
        Assert.Null(options.Backends.ShowFatalError);

        Assert.NotNull(options.Splash);
        Assert.True(options.Splash.Enabled);
        Assert.Equal(TimeSpan.FromSeconds(2), options.Splash.BrutalLogoDuration);
        Assert.NotNull(options.Splash.GameLogos);
        Assert.Empty(options.Splash.GameLogos);
        Assert.Equal(TimeSpan.FromSeconds(2), options.Splash.GameLogoDuration);

        Assert.NotNull(options.CrashReports);
        Assert.True(options.CrashReports.Enabled);
        Assert.Equal(10, options.CrashReports.MaxReports);
        Assert.True(options.CrashReports.ShowMessageBox);
    }

    [Fact]
    public void Defaults_NewInstancesAreEqualButNotShared()
    {
        EngineOptions first = new() { Organization = "Acme", Application = "Rocket" };
        EngineOptions second = new() { Organization = "Acme", Application = "Rocket" };

        Assert.Equal(first, second);
        Assert.NotSame(first.Graphics, second.Graphics);
        Assert.NotSame(first.Backends, second.Backends);
        Assert.NotSame(first.Logging, second.Logging);
        Assert.NotSame(first.Splash, second.Splash);
        Assert.NotSame(first.CrashReports, second.CrashReports);
    }

    [Fact]
    public void RequiredMembers_AreTheTwoNames()
    {
        string[] required =
        [
            .. typeof(EngineOptions)
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.IsDefined(typeof(RequiredMemberAttribute)))
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(["Application", "Organization"], required);
        Assert.DoesNotContain(typeof(GraphicsSettings).GetProperties(), p => p.IsDefined(typeof(RequiredMemberAttribute)));
        Assert.DoesNotContain(typeof(HostBackends).GetProperties(), p => p.IsDefined(typeof(RequiredMemberAttribute)));
    }

    [Fact]
    public void Properties_AreTheNotesWithoutLaterOnes()
    {
        string[] names =
        [
            .. typeof(EngineOptions)
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(
            [
                "Allocator", "Application", "ApplicationVersion", "Backends", "CommandLine", "ContentDirectory", "CrashReports",
                "DebugOverlay", "FrameLimit", "Graphics", "Headless", "LeakCheck", "Logging", "Loop", "Organization", "Splash", "UserDataDirectory",
                "Window", "World",
            ],
            names);
    }
}
