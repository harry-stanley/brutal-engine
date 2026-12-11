using System;
using BrutalEngine.TestUtilities;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

public sealed class GameHostTests
{
    public static TheoryData<string, bool> MisuseRows()
    {
        TheoryData<string, bool> rows = [];
        foreach (string row in (string[])["null options", "null game", "bad organization", "frame limit 0"])
        {
            rows.Add(row, false);
            rows.Add(row, true);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(MisuseRows))]
    public void Misuse_ThrowsBeforeStart(string row, bool customPlatform)
    {
        using HostHarness harness = new();
        EngineOptions options = harness.Options(o => customPlatform ? o : o with { Backends = new HostBackends() });
        EngineOptions? given = row switch
        {
            "null options" => null,
            "bad organization" => options with { Organization = "Acme/Rocket" },
            "frame limit 0" => options with { FrameLimit = 0 },
            _ => options,
        };
        IGame? game = row == "null game" ? null : new ProbeGame(harness);
        int liveSdlRuns = 0;
        int sdlCreates = 0;

        Exception? exception = Record.Exception(() => GameHost.Execute(game!, given!, ref liveSdlRuns, _ => HostHarness.Error("SDL " + ++sdlCreates)));

        (Type type, string parameter, string text) = row switch
        {
            "null options" => (typeof(ArgumentNullException), "options", "options"),
            "null game" => (typeof(ArgumentNullException), "game", "game"),
            "bad organization" => (typeof(ArgumentException), "options", "EngineOptions.Organization"),
            _ => (typeof(ArgumentOutOfRangeException), "options", "EngineOptions.FrameLimit"),
        };
        Assert.IsType(type, exception);
        Assert.Equal(parameter, ((ArgumentException)exception!).ParamName);
        Assert.Contains(text, exception.Message, StringComparison.Ordinal);

        // Nothing started: no platform of either kind, and the live-run count is untouched.
        Assert.Empty(harness.Journal);
        Assert.Equal((0, 0), (sdlCreates, liveSdlRuns));
    }

    [Fact]
    public void SecondSdlHost_Throws()
    {
        using HostHarness harness = new();
        EngineOptions options = harness.Options(o => o with { Backends = new HostBackends() });
        int liveSdlRuns = 1;
        int sdlCreates = 0;

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => GameHost.Execute(new ProbeGame(harness), options, ref liveSdlRuns, _ => HostHarness.Error("SDL " + ++sdlCreates)));

        Assert.Contains("default SDL 3 platform", exception.Message, StringComparison.Ordinal);
        Assert.Equal((0, 1), (sdlCreates, liveSdlRuns));
        Assert.Empty(harness.Journal);
    }

    [Theory]
    [InlineData("succeeds")]
    [InlineData("fails")]
    [InlineData("throws")]
    public void SdlHost_IsCountedWhileItRuns(string outcome)
    {
        using HostHarness harness = new();
        EngineOptions options = harness.Options(o => o with { Backends = new HostBackends() });
        InvalidOperationException thrown = new("The game broke.");
        ProbeGame game = new(harness) { OnInitialize = _ => throw thrown };
        int liveSdlRuns = 0;
        int countWhileLive = -1;
        FakePlatform? platform = null;

        try
        {
            HostRunResult? result = null;
            Exception? exception = Record.Exception(() => result = GameHost.Execute(
                outcome == "throws" ? game : new ProbeGame(harness),
                options,
                ref liveSdlRuns,
                _ =>
                {
                    countWhileLive = liveSdlRuns;
                    platform = new FakePlatform(new FakePlatformOptions());
                    return outcome == "fails" ? HostHarness.Error("SDL") : platform;
                }));

            // A throwing game is a crash: the run returns 70 with the exception instead of throwing, and still releases the count.
            Assert.Null(exception);
            HostExitCode code = outcome switch { "succeeds" => HostExitCode.Success, "fails" => HostExitCode.StartupFailed, _ => HostExitCode.Crashed };
            Assert.Equal(code, result!.ExitCode);
            Assert.Same(outcome == "throws" ? thrown : null, result.CrashException);
            Assert.Equal((1, 0), (countWhileLive, liveSdlRuns));
        }
        finally
        {
            platform?.Dispose();
            harness.Context?.World.Dispose();
        }
    }

    [Fact]
    public void CustomPlatformRun_IgnoresTheSdlCount()
    {
        using HostHarness harness = new();
        int liveSdlRuns = 1;

        HostRunResult result = GameHost.Execute(new ProbeGame(harness), harness.Options(), ref liveSdlRuns, _ => HostHarness.Error("SDL"));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(1, liveSdlRuns);
    }
}
