using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using BrutalEngine.Core.Memory;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.World.Commands;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Lifecycle;

/// <summary>
/// The allocator leak check (docs/design/runtime.md section 2): with <see cref="EngineOptions.LeakCheck"/> on, the engine
/// allocator is wrapped in a tracking allocator that the world uses, and memory still allocated after the world is
/// disposed is logged at Error and ends the run with exit code 4.
/// </summary>
public sealed class LeakCheckTests
{
    [Fact]
    public void Leak_Exit4()
    {
        using HostHarness harness = new();
        TrackingAllocator engine = new(new HeapAllocator(), "test");
        LeakingModule module = new();

        HostRunResult result = harness.Run(new ProbeGame(harness, module), options => options with { LeakCheck = true, Allocator = engine });
        module.Release();

        // The command buffer's stream came from the world's allocator, the tracking wrapper around the engine allocator,
        // and was never freed. It is reported once, at Error, after the world was disposed.
        Assert.Equal(HostExitCode.RuntimeFailure, result.ExitCode);
        Assert.Null(result.Failure);
        Assert.Equal(1, result.FramesRun);
        (LogLevel level, string category, string message) = Assert.Single(harness.LogTail(), entry => entry.Level >= LogLevel.Error);
        Assert.Equal((LogLevel.Error, "Runtime"), (level, category));
        Assert.Contains("leak check", message, StringComparison.Ordinal);
        Assert.Contains("CommandStream.cs", message, StringComparison.Ordinal);
        Assert.Equal(0, engine.LiveAllocationCount);
    }

    [Fact]
    public void Leak_AfterStartupFailure_KeepsExit3()
    {
        using HostHarness harness = new();
        LeakingModule module = new();
        ProbeGame game = new(harness, module) { InitializeResult = Result.Failure(HostHarness.Error("Initialize")) };

        HostRunResult result = harness.Run(game, options => options with { LeakCheck = true });
        module.Release();

        // The start-up failure stays the run's result; the leak is still logged, after the failure's Critical line.
        Assert.Equal(HostExitCode.StartupFailed, result.ExitCode);
        Assert.Equal(HostStep.GameInitialize, result.Failure?.Step);
        Assert.Equal(
            [LogLevel.Critical, LogLevel.Error],
            harness.LogTail().Where(entry => entry.Level >= LogLevel.Error).Select(entry => entry.Level));
    }

    [Fact]
    public void NoLeak_Succeeds()
    {
        using HostHarness harness = new();
        TrackingAllocator engine = new(new HeapAllocator(), "test");
        // The module allocates from the world's allocator (through the wrapper) at start and frees it at stop.
        ProbeGame game = new(harness, new LeakingModule { ReleaseAtStop = true });

        HostRunResult result = harness.Run(game, options => options with { LeakCheck = true, Allocator = engine });

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.DoesNotContain(harness.LogTail(), entry => entry.Level >= LogLevel.Error);
        Assert.True(engine.TotalAllocationCount > 0, "The world never allocated through the engine allocator.");
        Assert.Equal(0, engine.LiveAllocationCount);
    }

    [Fact]
    public void Off_NoTracking()
    {
        using HostHarness harness = new();
        TrackingAllocator engine = new(new HeapAllocator(), "test");
        LeakingModule module = new();
        EngineOptions options = harness.Options(options => options with { LeakCheck = false, Allocator = engine });
        HostRun run = new(new ProbeGame(harness, module), options, options.Backends.CreatePlatform!);

        HostRunResult result = run.Run();

        // No wrapper: the world used the engine allocator itself, so the leak is still live there and the run succeeded.
        Assert.Null(LeakTrackerOf(run));
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.DoesNotContain(harness.LogTail(), entry => entry.Level >= LogLevel.Error);
        Assert.True(engine.LiveAllocationCount > 0);
        module.Release();
        Assert.Equal(0, engine.LiveAllocationCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)] // the default: on in development builds, which this test host is
    public void On_WrapsTheEngineAllocator(bool? leakCheck)
    {
        Assert.True(RuntimeFeatures.IsDevelopmentBuild);
        using HostHarness harness = new();
        TrackingAllocator engine = new(new HeapAllocator(), "test");
        EngineOptions options = harness.Options(options => options with { LeakCheck = leakCheck, Allocator = engine });
        HostRun run = new(new ProbeGame(harness), options, options.Backends.CreatePlatform!);

        Assert.Equal(HostExitCode.Success, run.Run().ExitCode);

        TrackingAllocator? tracker = LeakTrackerOf(run);
        Assert.NotNull(tracker);
        Assert.NotSame(engine, tracker);
        Assert.Equal(engine.TotalAllocationCount, tracker.TotalAllocationCount);
        Assert.True(tracker.TotalAllocationCount > 0, "The world never allocated through the wrapper.");
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = "_leakTracker")]
    private static extern ref TrackingAllocator? LeakTrackerOf(HostRun run);

    /// <summary>
    /// A module that creates a command buffer from the world at start, and disposes it at stop only when told to.
    /// </summary>
    private sealed class LeakingModule() : EngineModule(new ModuleInfo { Name = "leaking" })
    {
        private readonly List<CommandBuffer> _buffers = [];

        public bool ReleaseAtStop { get; init; }

        public override Result Start(EngineContext context)
        {
            _buffers.Add(new CommandBuffer(context.World));
            return Result.Success;
        }

        public override void Stop(EngineContext context)
        {
            if (ReleaseAtStop)
            {
                Release();
            }
        }

        // Frees the leaked memory after the run, so the test itself leaks nothing.
        public void Release()
        {
            foreach (CommandBuffer buffer in _buffers)
            {
                buffer.Dispose();
            }
        }
    }
}
