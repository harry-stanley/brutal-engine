using System;
using System.Collections.Generic;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

public sealed class ModuleRegistryTests
{
    public static TheoryData<string> ClosedWindows => ["never opened", "started", "start failed", "stopped"];

    [Theory]
    [MemberData(nameof(ClosedWindows))]
    public void Add_OutsideConfigure_Throws(string when)
    {
        using ModuleFixture fixture = new();
        if (when != "never opened")
        {
            _ = fixture.AddProbes("a", failing: when == "start failed" ? "a" : "");
            _ = fixture.Registry.Start(fixture.Context);
        }

        if (when == "stopped")
        {
            fixture.Registry.Stop(fixture.Context);
        }

        ProbeModule late = new(ModuleFixture.Info("late"), fixture.Journal);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => fixture.Registry.Add(late));

        Assert.Contains("ConfigureModules", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("late", fixture.Statuses(), StringComparison.Ordinal);
    }

    [Fact]
    public void Add_OutsideConfigureWithNullModule_ThrowsInvalidOperationFirst()
    {
        using ModuleFixture fixture = new();

        _ = Assert.Throws<InvalidOperationException>(() => fixture.Registry.Add(null!));
    }

    [Fact]
    public void OpenConfiguration_AfterStart_Throws()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a");
        _ = fixture.Registry.Start(fixture.Context);

        _ = Assert.Throws<InvalidOperationException>(fixture.Registry.OpenConfiguration);
    }

    public static TheoryData<string> InvalidModules => ["null module", "null info", "duplicate name", "duplicate first of two"];

    [Theory]
    [MemberData(nameof(InvalidModules))]
    public void Add_Invalid_Throws(string kind)
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes(kind == "duplicate first of two" ? "a b" : "a");
        IEngineModule? module = kind switch
        {
            "null module" => null,
            "null info" => new NullInfoModule(),
            _ => new OtherProbeModule(ModuleFixture.Info("a"), fixture.Journal),
        };

        ArgumentException exception = kind == "null module"
            ? Assert.Throws<ArgumentNullException>(() => fixture.Registry.Add(module!))
            : Assert.Throws<ArgumentException>(() => fixture.Registry.Add(module!));

        Assert.Equal("module", exception.ParamName);
        if (kind.StartsWith("duplicate", StringComparison.Ordinal))
        {
            Assert.Contains("'a'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("already", exception.Message, StringComparison.Ordinal);
        }
        else if (kind == "null info")
        {
            Assert.Contains("Info", exception.Message, StringComparison.Ordinal);
        }

        // The registry is unchanged and still open.
        Assert.Equal(kind == "duplicate first of two" ? "a=Registered b=Registered" : "a=Registered", fixture.Statuses());
        fixture.Registry.Add(new ProbeModule(ModuleFixture.Info("c"), fixture.Journal));
    }

    [Fact]
    public void Add_NamesDifferOnlyByCase_BothAdded()
    {
        using ModuleFixture fixture = new();

        _ = fixture.AddProbes("a A");

        Assert.Equal("a=Registered A=Registered", fixture.Statuses());
    }

    [Fact]
    public void Add_ReadsInfoOnce()
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("b:a a");

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        _ = fixture.Registry.Statuses;
        fixture.Registry.Stop(fixture.Context);

        Assert.All(probes, probe => Assert.Equal(1, probe.InfoReads));
    }

    [Fact]
    public void Get_OnlyStarted()
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("a");
        OtherProbeModule other = new(ModuleFixture.Info("b?"), fixture.Journal) { StartResult = ModuleFixture.Failure("b") };
        fixture.AddAll(other);

        // Added but not started: not found.
        _ = Assert.Throws<InvalidOperationException>(fixture.Registry.Get<ProbeModule>);
        Assert.False(fixture.Registry.TryGet(out ProbeModule? beforeStart));
        Assert.Null(beforeStart);

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        // Started: found by its own type and by a type it implements. Degraded: not found.
        Assert.Same(probes[0], fixture.Registry.Get<ProbeModule>());
        Assert.Same(probes[0], fixture.Registry.Get<IEngineModule>());
        Assert.True(fixture.Registry.TryGet(out ProbeModule? started));
        Assert.Same(probes[0], started);
        InvalidOperationException degraded = Assert.Throws<InvalidOperationException>(fixture.Registry.Get<OtherProbeModule>);
        Assert.Contains(nameof(OtherProbeModule), degraded.Message, StringComparison.Ordinal);
        Assert.False(fixture.Registry.TryGet(out OtherProbeModule? notStarted));
        Assert.Null(notStarted);

        // Stopped: not found.
        fixture.Registry.Stop(fixture.Context);
        _ = Assert.Throws<InvalidOperationException>(fixture.Registry.Get<ProbeModule>);
        Assert.False(fixture.Registry.TryGet(out ProbeModule? stopped));
        Assert.Null(stopped);
    }

    [Fact]
    public void Get_SeveralOfType_FirstInStartOrder()
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("x:y y z");

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        // Start order: y x z.
        Assert.Same(probes[1], fixture.Registry.Get<ProbeModule>());
        Assert.True(fixture.Registry.TryGet(out ProbeModule? found));
        Assert.Same(probes[1], found);
    }

    [Fact]
    public void Get_OtherTypeOnly_NotFound()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a");
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        _ = Assert.Throws<InvalidOperationException>(fixture.Registry.Get<OtherProbeModule>);
        Assert.False(fixture.Registry.TryGet(out OtherProbeModule? module));
        Assert.Null(module);
    }

    [Fact]
    public void Statuses_RegistrationOrderThenStartOrder()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("c:b b:a a");
        Assert.Equal("c=Registered b=Registered a=Registered", fixture.Statuses());

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        Assert.Equal("a=Started b=Started c=Started", fixture.Statuses());
        Assert.All(fixture.Registry.Statuses, status => Assert.Null(status.Error));
    }

    [Fact]
    public void Statuses_IsSnapshot()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a");
        IReadOnlyList<ModuleStatus> before = fixture.Registry.Statuses;

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        Assert.Equal(ModuleState.Registered, Assert.Single(before).State);
    }

    public static TheoryData<string> RegistryMembers =>
        ["Add", "Get", "TryGet", "Statuses", "OpenConfiguration", "Start", "Stop"];

    [Theory]
    [MemberData(nameof(RegistryMembers))]
    public void OtherThread_Throws(string member)
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("a");
        ModuleRegistry registry = fixture.Registry;

        // Started, window closed, null arguments: every other guard is true too, so the thread check must come first.
        Assert.True(registry.Start(fixture.Context).IsSuccess);
        fixture.Journal.Clear();
        Action call = member switch
        {
            "Add" => () => registry.Add(null!),
            "Get" => () => registry.Get<ProbeModule>(),
            "TryGet" => () => registry.TryGet(out ProbeModule? _),
            "Statuses" => () => _ = registry.Statuses,
            "OpenConfiguration" => registry.OpenConfiguration,
            "Start" => () => registry.Start(null!),
            _ => () => registry.Stop(null!),
        };

        Exception? exception = ModuleFixture.RunOnOtherThread(call);

        WrongThreadException wrongThread = Assert.IsType<WrongThreadException>(exception);
        Assert.Equal("ModuleRegistry." + member, wrongThread.ApiName);
        Assert.Empty(fixture.Journal);
        Assert.Equal(1, probes[0].InfoReads);
        Assert.Equal("a=Started", fixture.Statuses());
    }
}
