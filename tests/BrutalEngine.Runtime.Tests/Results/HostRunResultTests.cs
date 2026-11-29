using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BrutalEngine.Core;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Results;

public sealed class HostRunResultTests
{
    [Fact]
    public void Defaults()
    {
        // docs/design/runtime.md section 1: only the exit code is required; no failure, no crash, empty degradations.
        HostRunResult result = new() { ExitCode = HostExitCode.RuntimeFailure };

        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Null(result.Failure);
        Assert.Null(result.CrashException);
        Assert.Null(result.CrashReportPath);
        Assert.Equal(0, result.FramesRun);
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
        Assert.Equal(0, result.SteadyStateFrames);
        Assert.NotNull(result.Degradations);
        Assert.Empty(result.Degradations);
    }

    [Fact]
    public void RequiredMembers_AreTheExitCodeOnly()
    {
        string[] required =
        [
            .. typeof(HostRunResult)
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p.IsDefined(typeof(RequiredMemberAttribute)))
                .Select(p => p.Name),
        ];

        Assert.Equal(["ExitCode"], required);
    }

    [Fact]
    public void Properties_AreTheNotes()
    {
        string[] properties =
        [
            .. typeof(HostRunResult)
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(p => p.Name)
                .Order(StringComparer.Ordinal),
        ];

        Assert.Equal(
            [
                "CrashException", "CrashReportPath", "Degradations", "ExitCode", "Failure", "FramesRun",
                "SteadyStateAllocatedBytes", "SteadyStateFrames",
            ],
            properties);
    }

    [Fact]
    public void Init_KeepsEveryValue()
    {
        HostFailure fatal = new(HostStep.Running, new EngineError(ErrorKind.Unavailable, "device lost"));
        HostFailure degraded = new(HostStep.UserData, new EngineError(ErrorKind.Io, "no user data directory"));
        InvalidOperationException crash = new("boom");

        HostRunResult result = new()
        {
            ExitCode = HostExitCode.Crashed,
            Failure = fatal,
            CrashException = crash,
            CrashReportPath = "/tmp/crash.txt",
            FramesRun = 1_000,
            SteadyStateAllocatedBytes = 24,
            SteadyStateFrames = 990,
            Degradations = [degraded],
        };

        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Equal(fatal, result.Failure);
        Assert.Same(crash, result.CrashException);
        Assert.Equal("/tmp/crash.txt", result.CrashReportPath);
        Assert.Equal(1_000, result.FramesRun);
        Assert.Equal(24, result.SteadyStateAllocatedBytes);
        Assert.Equal(990, result.SteadyStateFrames);
        Assert.Equal([degraded], result.Degradations);
    }
}
