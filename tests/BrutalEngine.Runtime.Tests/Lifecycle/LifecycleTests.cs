using System;
using System.Collections.Generic;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Platform.Vfs;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

public sealed class LifecycleTests
{
    private const string Created = "create platform BrutalEngine/LifecycleTests NoSurface, logger alive";
    private const string Disposed = "dispose platform, world disposed, logger alive";
    private const string Wait = "wait 166667"; // a whole fixed step at the default 60 per second

    [Fact]
    public void StepOrder_RecordedByProbes()
    {
        using HostHarness harness = new();
        ProbeGame game = new(harness, new JournalModule(harness, "a"), new JournalModule(harness, "b"));

        HostRunResult result = harness.Run(game, options => options with { UserDataDirectory = Path.GetFullPath("user") });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Null(result.Failure);
        Assert.Equal(1, result.FramesRun);
        Assert.Equal(Path.GetFullPath("user"), harness.PlatformOptions!.UserDataDirectory);
        Assert.Equal(
            [
                Created, "user data", "configure modules", "start a, world alive", "start b, world alive", "initialize Starting",
                "pump", Wait, "shutdown ShuttingDown, world alive", "stop b, world alive", "stop a, world alive", Disposed,
            ],
            harness.Journal);
        Assert.Equal("disposed", harness.LoggerState());
    }

    [Fact]
    public void Schedules_BuiltAfterInitialize()
    {
        using HostHarness harness = new();
        ProbeGame game = new(harness)
        {
            // Added in another order than the host builds them, so the journal shows the host's order.
            OnInitialize = context =>
            {
                foreach (ScheduleLabel label in (ScheduleLabel[])[ScheduleLabel.PostUpdate, ScheduleLabel.Update, ScheduleLabel.FixedUpdate])
                {
                    context.World.Schedules[label].Add(new JournalSystem(harness.Journal, label.Name), new SystemOptions { Name = label.Name });
                }
            },
        };

        _ = harness.Run(game);

        int initialize = harness.Journal.IndexOf("initialize Starting");
        Assert.Equal(
            ["initialize Starting", "build FixedUpdate", "build Update", "build PostUpdate", "pump"],
            harness.Journal[initialize..(initialize + 5)]);
    }

    [Fact]
    public void World_DisposedAfterModulesStop()
    {
        using HostHarness harness = new();

        _ = harness.Run(new ProbeGame(harness, new JournalModule(harness, "a")));

        // The module stops with the world alive; the platform, disposed next, sees it disposed.
        Assert.Equal(["stop a, world alive", Disposed], harness.Journal[^2..]);
        Assert.Equal("disposed", harness.WorldState());
    }

    [Theory]
    [InlineData(HostStep.Platform)]
    [InlineData(HostStep.Modules)]
    [InlineData(HostStep.GameInitialize)]
    public void FatalFailure_AtEachStep_UndoesCompletedInReverse(HostStep failing)
    {
        EngineError error = HostHarness.Error(failing.ToString());
        using HostHarness harness = new() { PlatformFailure = failing == HostStep.Platform ? error : null };
        ProbeGame game = new(
            harness,
            new JournalModule(harness, "a"),
            new JournalModule(harness, "b", failing == HostStep.Modules ? Result.Failure(error) : null),
            new JournalModule(harness, "c"))
        {
            InitializeResult = failing == HostStep.GameInitialize ? Result.Failure(error) : Result.Success,
        };

        HostRunResult result = harness.Run(game);

        // The registry names the module in its failure and keeps the kind and the native code.
        EngineError reported = failing == HostStep.Modules
            ? new EngineError(error.Kind, "Module 'b' failed to start: " + error.Message, error.NativeCode)
            : error;
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(new HostFailure(failing, reported), result.Failure);
        Assert.Equal(0, result.FramesRun);
        Assert.Empty(result.Degradations);
        List<string> expected = failing switch
        {
            HostStep.Platform => [Created],
            HostStep.Modules =>
            [
                Created, "user data", "configure modules", "start a, world alive", "start b, world alive", "stop a, world alive",
                Disposed,
            ],
            _ =>
            [
                Created, "user data", "configure modules", "start a, world alive", "start b, world alive", "start c, world alive",
                "initialize Starting", "stop c, world alive", "stop b, world alive", "stop a, world alive", Disposed,
            ],
        };
        Assert.Equal(expected, harness.Journal);
        Assert.Equal("disposed", harness.LoggerState());
        if (harness.Context is not null)
        {
            (LogLevel level, string category, string message) = harness.LogTail()[^1];
            Assert.Equal((LogLevel.Critical, "Runtime"), (level, category));
            Assert.Contains($"{failing} step", message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PlatformFailure_IsLoggedAtCritical()
    {
        using HostHarness harness = new() { PlatformFailure = HostHarness.Error("Platform") };
        EngineOptions options = harness.Options();
        HostRun run = new(new ProbeGame(harness), options, options.Backends.CreatePlatform!);

        _ = run.Run();

        // No context exists after a platform failure, so the memory tail is read from the run itself.
        Assert.Contains(
            harness.LogTail(run.LogTail),
            entry => entry is (LogLevel.Critical, "Runtime", string message) && message.Contains("Platform step", StringComparison.Ordinal));
    }

    [Fact]
    public void UserDataFailure_Degrades()
    {
        EngineError error = new(ErrorKind.Io, "no profile directory", 5);
        using HostHarness harness = new() { Setup = platform => platform.Inner.FailNextGetUserDataDirectory(error) };
        (bool User, bool Res) mounted = default;
        ProbeGame game = new(harness) { OnInitialize = context => mounted = (context.Files.IsMounted("user"), context.Files.IsMounted("res")) };

        HostRunResult result = harness.Run(game);

        HostFailure degradation = new(HostStep.UserData, error);
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([degradation], result.Degradations);
        Assert.Equal([degradation], harness.Context!.Degradations);
        Assert.Equal((false, true), mounted);
        Assert.Contains(
            harness.LogTail(),
            entry => entry is (LogLevel.Warning, "Runtime", string message) && message.Contains("user://") && message.Contains(error.Message));
    }

    [Fact]
    public void UserData_MissingDirectory_IsCreatedAndMounted()
    {
        using HostHarness harness = new() { Setup = platform => platform.UserDataDirectory = Path.Join(platform.BaseDirectory, "new", "user") };
        (Result Write, bool OnDisk) saved = default;
        ProbeGame game = new(harness)
        {
            OnInitialize = context => saved = (
                context.Files.WriteAllBytes(VfsPath.Parse("user://save.bin"), [1, 2, 3]),
                File.Exists(Path.Join(harness.Platform!.UserDataDirectory, "save.bin"))),
        };

        HostRunResult result = harness.Run(game);

        Assert.True(saved.Write.IsSuccess, saved.Write.ToString());
        Assert.True(saved.OnDisk);
        Assert.Empty(result.Degradations);
    }

    [Fact]
    public void UserData_DirectoryCannotBeCreated_Degrades()
    {
        string? directory = null;
        using HostHarness harness = new()
        {
            Setup = platform =>
            {
                string file = Path.Join(platform.BaseDirectory, "file");
                File.WriteAllBytes(file, []);
                platform.UserDataDirectory = directory = Path.Join(file, "user");
            },
        };
        bool userMounted = true;
        ProbeGame game = new(harness) { OnInitialize = context => userMounted = context.Files.IsMounted("user") };

        HostRunResult result = harness.Run(game);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        HostFailure degradation = Assert.Single(result.Degradations);
        Assert.Equal((HostStep.UserData, ErrorKind.Io), (degradation.Step, degradation.Error.Kind));
        Assert.Contains(directory!, degradation.Error.Message, StringComparison.Ordinal);
        Assert.NotEqual(0, degradation.Error.NativeCode);
        Assert.False(userMounted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResMount_IsReadOnlyContent(bool contentDirectory)
    {
        DirectoryInfo content = Directory.CreateTempSubdirectory("LifecycleTests-");
        try
        {
            File.WriteAllBytes(Path.Join(content.FullName, "a.bin"), [7]);
            using HostHarness harness = new() { Setup = platform => File.WriteAllBytes(Path.Join(platform.BaseDirectory, "a.bin"), [9]) };
            (byte[] Read, ErrorKind Write) access = default;
            ProbeGame game = new(harness)
            {
                OnInitialize = context => access = (
                    context.Files.ReadAllBytes(VfsPath.Parse("res://a.bin")).Value,
                    context.Files.WriteAllBytes(VfsPath.Parse("res://b.bin"), [1]).Error.Kind),
            };

            _ = harness.Run(game, options => contentDirectory ? options with { ContentDirectory = content.FullName } : options);

            Assert.Equal(contentDirectory ? [7] : [9], access.Read);
            Assert.Equal(ErrorKind.Unsupported, access.Write);
        }
        finally
        {
            content.Delete(recursive: true);
        }
    }

    [Fact]
    public void World_UsesTheOptionsWithTheEngineAllocatorAndThePlatformClock()
    {
        TrackingAllocator allocator = new(new HeapAllocator(), "engine");
        using HostHarness harness = new();
        (string Name, int LiveAllocations, TimeSpan Elapsed) seen = default;
        ProbeGame game = new(harness)
        {
            OnInitialize = context =>
            {
                // A system that takes 3 ms of the platform's clock: the world times it with that clock.
                Schedule update = context.World.Schedules[ScheduleLabel.Update];
                update.Add(
                    new JournalSystem(harness.Journal, "timed") { OnRun = _ => harness.Platform!.Inner.Clock.Advance(TimeSpan.FromMilliseconds(3)) },
                    new SystemOptions { Name = "timed" });
                context.World.RunSchedule(ScheduleLabel.Update, TimeSpan.Zero);
                var timings = new SystemTiming[1];
                _ = update.GetTimings(timings);
                seen = (context.World.Name, allocator.LiveAllocationCount, timings[0].Elapsed);
            },
        };

        HostRunResult result = harness.Run(game, options => options with { Allocator = allocator, World = new WorldOptions { Name = "Arena" } });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal("Arena", seen.Name);
        Assert.True(seen.LiveAllocations > 0, "The world allocated nothing from the engine allocator.");
        Assert.Equal(TimeSpan.FromMilliseconds(3), seen.Elapsed);
        allocator.ThrowIfLeaks();
    }

    [Fact]
    public void DegradableModuleFailure_IsADegradation()
    {
        EngineError error = HostHarness.Error("audio");
        using HostHarness harness = new();

        HostRunResult result = harness.Run(new ProbeGame(harness, new JournalModule(harness, "audio", Result.Failure(error), degradable: true)));

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([new HostFailure(HostStep.Modules, error)], result.Degradations);
        Assert.Equal([new HostFailure(HostStep.Modules, error)], harness.Context!.Degradations);
    }

    [Fact]
    public void Game_Defaults_RunAndSucceed()
    {
        using HostHarness harness = new();

        HostRunResult result = GameHost.Execute<DefaultGame>(harness.Options());

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([Created, "user data", "pump", Wait, "dispose platform, world none, logger alive"], harness.Journal);
    }

    [Fact]
    public void Run_ReturnsTheExitCode()
    {
        using HostHarness succeeding = new();
        using HostHarness failing = new() { PlatformFailure = HostHarness.Error("platform") };

        Assert.Equal(0, GameHost.Run<DefaultGame>(succeeding.Options()));
        Assert.Equal(3, GameHost.Run<DefaultGame>(failing.Options()));
    }

    [Fact]
    public void Exception_FromTheGame_Exit70AndOnlyLoggingStops()
    {
        InvalidOperationException thrown = new("The game broke.");
        using HostHarness harness = new();
        ProbeGame game = new(harness, new JournalModule(harness, "a")) { OnInitialize = _ => throw thrown };

        HostRunResult result = harness.Run(game);

        // Nothing that touches game state or the platform runs after a crash: no stop, no world or platform disposal.
        Assert.Equal([Created, "user data", "configure modules", "start a, world alive", "initialize Starting"], harness.Journal);

        // The run crashed: exit 70 with the exception, and a report in the user data directory's crashes folder.
        Assert.Equal(HostExitCode.Crashed, result.ExitCode);
        Assert.Same(thrown, result.CrashException);
        Assert.Null(result.Failure);
        Assert.Equal(Path.Join(harness.Platform!.Inner.GetUserDataDirectory().Value, "crashes"), Path.GetDirectoryName(result.CrashReportPath));
        Assert.True(File.Exists(result.CrashReportPath));
        Assert.Equal(("alive", "disposed"), (harness.WorldState(), harness.LoggerState()));
        harness.Context!.World.Dispose();
    }

    private sealed class DefaultGame : Game
    {
    }
}
