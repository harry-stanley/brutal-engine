using System;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Modules;

// The runner is reached through the registry's internal Start and Stop, as the host calls it.
public sealed class ModuleRunnerTests
{
    [Fact]
    public void Start_InOrder()
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("app:render,audio render:core audio:core core tools");

        Result result = fixture.Registry.Start(fixture.Context);

        Assert.True(result.IsSuccess);
        Assert.Equal("start core, start render, start audio, start app, start tools", fixture.JournalText());
        Assert.Equal("core=Started render=Started audio=Started app=Started tools=Started", fixture.Statuses());
        Assert.All(probes, probe => Assert.Same(fixture.Context, probe.StartContext));
        Assert.DoesNotContain(fixture.Log.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Fact]
    public void Start_Empty_Succeeds()
    {
        using ModuleFixture fixture = new();
        fixture.Registry.OpenConfiguration();

        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        Assert.Empty(fixture.Registry.Statuses);
    }

    [Theory]
    [InlineData("Start")]
    [InlineData("Stop")]
    public void StartOrStop_NullContext_ThrowsBeforeAnyCall(string member)
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a");
        if (member == "Stop")
        {
            Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
            fixture.Journal.Clear();
        }

        ArgumentNullException exception = member == "Start"
            ? Assert.Throws<ArgumentNullException>(() => fixture.Registry.Start(null!))
            : Assert.Throws<ArgumentNullException>(() => fixture.Registry.Stop(null!));

        Assert.Equal("context", exception.ParamName);
        Assert.Empty(fixture.Journal);
        Assert.Equal(member == "Start" ? "a=Registered" : "a=Started", fixture.Statuses());
    }

    [Fact]
    public void Start_Twice_Throws()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a");
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        _ = Assert.Throws<InvalidOperationException>(() => fixture.Registry.Start(fixture.Context));

        Assert.Equal("start a", fixture.JournalText());
    }

    [Theory]
    [InlineData("a:b b:a c", "cycle")]
    [InlineData("c a:missing", "'missing'")]
    public void Start_BadDependencies_ThrowsBeforeAnyStart(string spec, string fragment)
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes(spec);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => fixture.Registry.Start(fixture.Context));

        Assert.Contains(fragment, exception.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Journal);
    }

    [Fact]
    public void FatalFailure_StopsStartedInReverse()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a b c:a d", failing: "c");

        Result result = fixture.Registry.Start(fixture.Context);

        Assert.True(result.IsFailure);
        EngineError expected = ModuleFixture.Failure("c");
        Assert.Equal(expected.Kind, result.Error.Kind);
        Assert.Equal(expected.NativeCode, result.Error.NativeCode);
        Assert.Contains("Module 'c' failed to start", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains(expected.Message, result.Error.Message, StringComparison.Ordinal);
        Assert.Equal("start a, start b, start c, stop b, stop a", fixture.JournalText());
        Assert.Equal("a=Stopped b=Stopped c=Registered d=Registered", fixture.Statuses());

        // Nothing is left to stop.
        fixture.Registry.Stop(fixture.Context);
        Assert.Equal("start a, start b, start c, stop b, stop a", fixture.JournalText());
    }

    [Fact]
    public void FatalFailure_First_StopsNothing()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a b", failing: "a");

        Assert.True(fixture.Registry.Start(fixture.Context).IsFailure);

        Assert.Equal("start a", fixture.JournalText());
        Assert.Equal("a=Registered b=Registered", fixture.Statuses());
    }

    [Fact]
    public void DegradableFailure_CascadesToDependants()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("core audio:core? music:audio? render:core sfx:music? tools", failing: "audio");

        Result result = fixture.Registry.Start(fixture.Context);

        Assert.True(result.IsSuccess);
        Assert.Equal("start core, start audio, start render, start tools", fixture.JournalText());
        Assert.Equal(
            "core=Started audio=Degraded music=Degraded render=Started sfx=Degraded tools=Started",
            fixture.Statuses());
        EngineError error = ModuleFixture.Failure("audio");
        Assert.All(
            fixture.Registry.Statuses.Where(status => status.State == ModuleState.Degraded),
            status => Assert.Equal(error, status.Error));
        Assert.All(
            fixture.Registry.Statuses.Where(status => status.State == ModuleState.Started),
            status => Assert.Null(status.Error));

        // One warning per degraded module, naming it, in start order.
        (LogLevel Level, string Category, string Message)[] warnings = fixture.Log.Entries.Where(entry => entry.Level == LogLevel.Warning).ToArray();
        Assert.Equal(3, warnings.Length);
        Assert.Contains("'audio'", warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains(error.Message, warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("'music'", warnings[1].Message, StringComparison.Ordinal);
        Assert.Contains("'audio'", warnings[1].Message, StringComparison.Ordinal);
        Assert.Contains("'sfx'", warnings[2].Message, StringComparison.Ordinal);
        Assert.All(warnings, warning => Assert.Equal("Runtime", warning.Category));
        Assert.DoesNotContain(fixture.Log.Entries, entry => entry.Level > LogLevel.Warning);
    }

    [Fact]
    public void DegradableFailure_FatalDependant_StopsStartupInReverse()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("core audio:core? render:core music:audio tools", failing: "audio");

        Result result = fixture.Registry.Start(fixture.Context);

        Assert.True(result.IsFailure);
        Assert.Equal(ErrorKind.Unavailable, result.Error.Kind);
        Assert.Contains("'music'", result.Error.Message, StringComparison.Ordinal);
        Assert.Contains("'audio'", result.Error.Message, StringComparison.Ordinal);
        Assert.Equal("start core, start audio, stop core", fixture.JournalText());
        Assert.Equal("core=Stopped audio=Degraded render=Registered music=Registered tools=Registered", fixture.Statuses());
    }

    [Fact]
    public void StartThrows_Propagates()
    {
        using ModuleFixture fixture = new();
        InvalidCastException thrown = new("boom");
        ProbeModule[] probes = fixture.AddProbes("a");
        ProbeModule throwing = new(ModuleFixture.Info("b?"), fixture.Journal) { StartThrows = thrown };
        fixture.AddAll(throwing, new ProbeModule(ModuleFixture.Info("c"), fixture.Journal));

        InvalidCastException exception = Assert.Throws<InvalidCastException>(() => fixture.Registry.Start(fixture.Context));

        Assert.Same(thrown, exception);
        Assert.Equal("start a, start b", fixture.JournalText());
        Assert.Equal("a=Started b=Registered c=Registered", fixture.Statuses());
        Assert.Same(probes[0], fixture.Registry.Get<ProbeModule>());

        // The host's teardown still stops what started.
        fixture.Registry.Stop(fixture.Context);
        Assert.Equal("start a, start b, stop a", fixture.JournalText());
    }

    [Fact]
    public void Stop_ReverseOrder_StartedOnly()
    {
        using ModuleFixture fixture = new();
        ProbeModule[] probes = fixture.AddProbes("d:a b? c:b? a e", failing: "b");
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        fixture.Journal.Clear();

        fixture.Registry.Stop(fixture.Context);

        // Start order: b (degraded), c (degraded), a, d, e.
        Assert.Equal("stop e, stop d, stop a", fixture.JournalText());
        Assert.Equal("b=Degraded c=Degraded a=Stopped d=Stopped e=Stopped", fixture.Statuses());
        Assert.All(probes.Where(probe => probe.Name is "a" or "d" or "e"), probe => Assert.Same(fixture.Context, probe.StopContext));
    }

    [Fact]
    public void Stop_Twice_StopsOnce()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a b");
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);

        fixture.Registry.Stop(fixture.Context);
        fixture.Registry.Stop(fixture.Context);

        Assert.Equal("start a, start b, stop b, stop a", fixture.JournalText());
    }

    [Fact]
    public void Stop_BeforeStart_DoesNothing()
    {
        using ModuleFixture fixture = new();
        _ = fixture.AddProbes("a b");

        fixture.Registry.Stop(fixture.Context);

        Assert.Empty(fixture.Journal);
        Assert.Equal("a=Registered b=Registered", fixture.Statuses());
    }

    [Fact]
    public void StopThrows_LoggedAndOthersStop()
    {
        using ModuleFixture fixture = new();
        fixture.AddAll(
            new ProbeModule(ModuleFixture.Info("a"), fixture.Journal),
            new ProbeModule(ModuleFixture.Info("b"), fixture.Journal) { StopThrows = new InvalidOperationException("b broke") },
            new ProbeModule(ModuleFixture.Info("c"), fixture.Journal) { StopThrows = new FormatException("c broke") },
            new ProbeModule(ModuleFixture.Info("d"), fixture.Journal));
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        fixture.Journal.Clear();

        fixture.Registry.Stop(fixture.Context);

        Assert.Equal("stop d, stop c, stop b, stop a", fixture.JournalText());
        Assert.Equal("a=Stopped b=Stopped c=Stopped d=Stopped", fixture.Statuses());
        (LogLevel Level, string Category, string Message)[] errors = fixture.Log.Entries.Where(entry => entry.Level == LogLevel.Error).ToArray();
        Assert.Equal(2, errors.Length);
        Assert.Contains("'c'", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("c broke", errors[0].Message, StringComparison.Ordinal);
        Assert.Contains("'b'", errors[1].Message, StringComparison.Ordinal);
        Assert.Contains("b broke", errors[1].Message, StringComparison.Ordinal);
        Assert.All(errors, error => Assert.Equal("Runtime", error.Category));
    }

    [Fact]
    public void FatalFailure_StopThrows_LoggedAndOthersStop()
    {
        using ModuleFixture fixture = new();
        fixture.AddAll(
            new ProbeModule(ModuleFixture.Info("a"), fixture.Journal),
            new ProbeModule(ModuleFixture.Info("b"), fixture.Journal) { StopThrows = new InvalidOperationException("b broke") },
            new ProbeModule(ModuleFixture.Info("c"), fixture.Journal) { StartResult = ModuleFixture.Failure("c") });

        Assert.True(fixture.Registry.Start(fixture.Context).IsFailure);

        Assert.Equal("start a, start b, start c, stop b, stop a", fixture.JournalText());
        Assert.Contains(fixture.Log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("b broke", StringComparison.Ordinal));
    }
}
