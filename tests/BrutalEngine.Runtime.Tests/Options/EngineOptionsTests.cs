using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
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

        Assert.NotNull(options.Backends);
        Assert.Null(options.Backends.CreatePlatform);
        Assert.Null(options.Backends.Graphics);
        Assert.Null(options.Backends.ShowFatalError);
    }

    [Fact]
    public void Defaults_NewInstancesAreEqualButNotShared()
    {
        EngineOptions first = new() { Organization = "Acme", Application = "Rocket" };
        EngineOptions second = new() { Organization = "Acme", Application = "Rocket" };

        Assert.Equal(first, second);
        Assert.NotSame(first.Graphics, second.Graphics);
        Assert.NotSame(first.Backends, second.Backends);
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
        // Splash, Logging, CrashReports and DebugOverlay arrive with the issues that add their types.
        string[] names =
        [
            .. typeof(EngineOptions)
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(
            [
                "Allocator", "Application", "ApplicationVersion", "Backends", "CommandLine", "ContentDirectory",
                "FrameLimit", "Graphics", "Headless", "LeakCheck", "Loop", "Organization", "UserDataDirectory", "Window",
                "World",
            ],
            names);
    }
}
