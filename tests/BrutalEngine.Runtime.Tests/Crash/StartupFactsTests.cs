using System;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Crash;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Crash;

public sealed class StartupFactsTests
{
    private static GraphicsAdapterInfo Adapter { get; } = new()
    {
        Index = 0,
        Name = "Test GPU",
        Type = AdapterType.Discrete,
        Driver = "1.2.3",
        ApiVersion = "1.3.280",
        RejectionReasons = [],
    };

    [Fact]
    public void CapturedOnce()
    {
        StartupFacts facts;
        WindowSize created;
        using (var platform = new FakePlatform(new FakePlatformOptions { Headless = HeadlessMode.None }))
        {
            var window = (FakePlatformWindow)platform.CreateWindow(new WindowOptions { ContentSize = new(640, 360) }).Value;
            created = window.PixelSize;
            facts = StartupFacts.CaptureProcess().WithPlatform(platform).WithWindow(window).WithAdapter(Adapter);

            // A later change to the window doesn't reach the snapshot.
            window.ChangePixelSize(new WindowSize(1920, 1080));
            window.Dispose();
        }

        // The platform and window are gone (reading them now throws), yet every fact still reads its captured value.
        Assert.Equal(new WindowSize(640, 360), created);
        Assert.Equal("fake", facts.VideoDriver);
        Assert.Equal(created, facts.WindowPixelSize);
        Assert.Same(Adapter, facts.Adapter);
        Assert.Equal(RuntimeInformation.OSDescription, facts.OSDescription);
        Assert.Equal(RuntimeInformation.OSArchitecture.ToString(), facts.OSArchitecture);
        Assert.Equal(RuntimeInformation.FrameworkDescription, facts.FrameworkDescription);
        Assert.Equal(Environment.ProcessorCount, facts.ProcessorCount);
        string? version = typeof(StartupFacts).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.False(string.IsNullOrEmpty(version));
        Assert.Equal(version, facts.EngineVersion);
    }

    [Fact]
    public void With_LeavesTheOriginalUnchanged()
    {
        using var platform = new FakePlatform(new FakePlatformOptions());
        var original = StartupFacts.CaptureProcess();

        StartupFacts withPlatform = original.WithPlatform(platform);
        StartupFacts withAdapter = withPlatform.WithAdapter(Adapter);

        Assert.Null(original.VideoDriver); // the process capture has no platform, window or adapter facts
        Assert.Null(original.WindowPixelSize);
        Assert.Null(original.Adapter);
        Assert.Null(withPlatform.Adapter);
        Assert.Equal("fake", withAdapter.VideoDriver);
        Assert.Equal(original.OSDescription, withAdapter.OSDescription);
    }

    [Fact]
    public void WithPlatform_Null_Throws()
    {
        var facts = StartupFacts.CaptureProcess();

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => facts.WithPlatform(null!));

        Assert.Equal("platform", exception.ParamName);
    }

    [Fact]
    public void WithWindow_Null_Throws()
    {
        var facts = StartupFacts.CaptureProcess();

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => facts.WithWindow(null!));

        Assert.Equal("window", exception.ParamName);
    }

    [Fact]
    public void WithAdapter_Null_Throws()
    {
        var facts = StartupFacts.CaptureProcess();

        ArgumentNullException exception = Assert.Throws<ArgumentNullException>(() => facts.WithAdapter(null!));

        Assert.Equal("adapter", exception.ParamName);
    }

    // The snapshot holds values, never a live platform, window or device a report would have to call.
    [Fact]
    public void Facts_HoldNoPlatformWindowOrDevice()
    {
        Type[] live = [typeof(IPlatform), typeof(IWindow), typeof(GraphicsDevice), typeof(IDisposable)];
        FieldInfo[] fields = typeof(StartupFacts).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.NotEmpty(fields);
        Assert.DoesNotContain(fields, f => live.Any(t => t.IsAssignableFrom(Nullable.GetUnderlyingType(f.FieldType) ?? f.FieldType)));
    }
}
