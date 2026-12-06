using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Tests.Lifecycle;
using BrutalEngine.Runtime.Tests.Modules;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.Frames;

/// <summary>
/// The frame hooks: which modules the registry calls and in what order, and where the frame loop without a surface calls
/// them (docs/design/runtime.md sections 3 and 4).
/// </summary>
public sealed class FrameModuleTests
{
    [Fact]
    public void Hooks_StartedOnly_InStartOrder()
    {
        using ModuleFixture fixture = new();
        List<string> journal = fixture.Journal;

        // A plain module first, so the frame modules come after one the hooks must skip. "late" is added before the
        // module it depends on, so start order differs from registration order. "broken" fails its start and is
        // degraded, and "child" is degraded because it depends on it; neither gets a hook.
        ProbeModule plain = new(ModuleFixture.Info("plain"), journal);
        FrameProbe late = new(journal, "late", "base");
        FrameProbe baseModule = new(journal, "base");
        FrameProbe broken = new(journal, "broken") { StartResult = Result.Failure(ModuleFixture.Failure("broken")) };
        FrameProbe child = new(journal, "child", "broken");
        FrameProbe tail = new(journal, "tail");
        fixture.AddAll(plain, late, baseModule, broken, child, tail);
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        Assert.Equal("plain=Started base=Started late=Started broken=Degraded child=Degraded tail=Started", fixture.Statuses());

        journal.Clear();
        FrameContext frame = new(41, new FrameTiming(2, 0.25f, TimeSpan.FromTicks(123), Clamped: true), HostPhase.Running, fixture.Context);
        fixture.Registry.BeginFrame(frame);
        fixture.Registry.EndFrame(frame);

        Assert.Equal(["begin base", "begin late", "begin tail", "end base", "end late", "end tail"], journal);
        Assert.Empty(broken.Begun.Concat(child.Begun).Concat(broken.Ended).Concat(child.Ended));

        // Each hook got the frame it was given, field by field.
        foreach (FrameContext seen in tail.Begun.Concat(tail.Ended))
        {
            Assert.Equal((41L, frame.Timing, HostPhase.Running), (seen.FrameNumber, seen.Timing, seen.Phase));
            Assert.Same(fixture.Context, seen.Engine);
        }

        // Once the modules stop, none gets a hook.
        fixture.Registry.Stop(fixture.Context);
        journal.Clear();
        fixture.Registry.BeginFrame(frame);
        fixture.Registry.EndFrame(frame);
        Assert.Empty(journal);
    }

    [Fact]
    public void Hooks_AfterFatalStartFailure_NoModuleGetsHooks()
    {
        using ModuleFixture fixture = new();
        FrameProbe first = new(fixture.Journal, "first");
        fixture.AddAll(first);
        _ = fixture.AddProbes("fatal", failing: "fatal");

        // The fatal module's failure stopped "first", which had started.
        Assert.True(fixture.Registry.Start(fixture.Context).IsFailure);
        Assert.Equal("start first, start fatal, stop first", fixture.JournalText());

        FrameContext frame = new(0, default, HostPhase.Starting, fixture.Context);
        fixture.Registry.BeginFrame(frame);
        fixture.Registry.EndFrame(frame);
        Assert.Equal("start first, start fatal, stop first", fixture.JournalText());
    }

    [Fact]
    public void Hooks_BeforeStart_NoModuleGetsHooks()
    {
        using ModuleFixture fixture = new();
        FrameProbe added = new(fixture.Journal, "added");
        fixture.AddAll(added);

        FrameContext frame = new(0, default, HostPhase.Starting, fixture.Context);
        fixture.Registry.BeginFrame(frame);
        fixture.Registry.EndFrame(frame);

        Assert.Empty(fixture.Journal);
    }

    [Fact]
    public void Hooks_Exception_Propagates_LaterModulesNotCalled()
    {
        using ModuleFixture fixture = new();
        InvalidOperationException thrown = new("The hook broke.");
        FrameProbe first = new(fixture.Journal, "first") { OnBegin = _ => throw thrown };
        FrameProbe second = new(fixture.Journal, "second");
        fixture.AddAll(first, second);
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        fixture.Journal.Clear();

        FrameContext frame = new(0, default, HostPhase.Running, fixture.Context);
        Assert.Same(thrown, Assert.Throws<InvalidOperationException>(() => fixture.Registry.BeginFrame(frame)));

        Assert.Equal("begin first", fixture.JournalText());
        Assert.Empty(second.Begun);
    }

    [Fact]
    public void EngineModule_BothKinds()
    {
        using ModuleFixture fixture = new();

        // A subclass that overrides nothing starts like any module and takes every hook as a no-op.
        ModuleInfo info = ModuleFixture.Info("bare");
        BareModule bare = new(info);
        Assert.Same(info, bare.Info);
        Assert.True(bare.Start(fixture.Context).IsSuccess);
        FrameContext frame = new(3, default, HostPhase.Running, fixture.Context);
        bare.BeginFrame(frame);
        bare.Extract(frame);
        bare.Prepare(frame);
        bare.Record(frame, default, new RenderTarget(AcquireStatus.Skipped, default));
        bare.EndFrame(frame);
        bare.Stop(fixture.Context);

        // Added once, as a module, each subclass is started and stopped as a module and gets the frame hooks.
        FrameProbe probe = new(fixture.Journal, "probe");
        fixture.AddAll(new BareModule(ModuleFixture.Info("other")), probe);
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        fixture.Registry.BeginFrame(frame);
        fixture.Registry.EndFrame(frame);
        fixture.Registry.Stop(fixture.Context);

        Assert.Equal("other=Stopped probe=Stopped", fixture.Statuses());
        Assert.Equal("start probe, begin probe, end probe, stop probe", fixture.JournalText());
    }

    [Fact]
    public void EngineModule_NullInfo_Throws()
    {
        ArgumentNullException thrown = Assert.Throws<ArgumentNullException>(() => new BareModule(null!));
        Assert.Equal("info", thrown.ParamName);
    }

    [Fact]
    public void FrameContext_HoldsItsValues()
    {
        using ModuleFixture fixture = new();
        FrameTiming timing = new(5, 0.75f, TimeSpan.FromMilliseconds(16), Clamped: false);

        FrameContext frame = new(long.MaxValue, timing, HostPhase.ShuttingDown, fixture.Context);

        Assert.Equal((long.MaxValue, timing, HostPhase.ShuttingDown), (frame.FrameNumber, frame.Timing, frame.Phase));
        Assert.Same(fixture.Context, frame.Engine);
        Assert.Equal(0, new FrameContext(0, timing, HostPhase.Running, fixture.Context).FrameNumber);
    }

    [Fact]
    public void FrameContext_Misuse_Throws()
    {
        using ModuleFixture fixture = new();

        ArgumentOutOfRangeException negative = Assert.Throws<ArgumentOutOfRangeException>(
            () => new FrameContext(-1, default, HostPhase.Running, fixture.Context));
        ArgumentNullException noEngine = Assert.Throws<ArgumentNullException>(() => new FrameContext(0, default, HostPhase.Running, null!));

        Assert.Equal(("frameNumber", "engine"), (negative.ParamName, noEngine.ParamName));
    }

    [Fact]
    public void EveryPump_ReachesBeginFrame()
    {
        using HostHarness harness = new() { Setup = platform => platform.Inner.PumpAdvance = TimeSpan.FromMilliseconds(50) };
        FrameProbe a = new(harness.Journal, "a");
        FrameProbe b = new(harness.Journal, "b");
        CountingModule counting = new("counting");
        HostRunResult result = harness.Run(new ProbeGame(harness, a, counting, b) { OnInitialize = AddJournalSystems(harness) }, options => options with { FrameLimit = 3 });

        // Each frame: the pump, then BeginFrame in start order, then the schedules, the pacing wait, and EndFrame.
        // Frame 1's 500,000 ticks give 3 fixed steps; frames 2 and 3 (the pump and a whole-step wait) give 4 each.
        string[] frame1 = ["pump", "begin a", "begin b", "F", "F", "F", "U", "P", "wait 166667", "end a", "end b"];
        string[] frame = ["pump", "begin a", "begin b", "F", "F", "F", "F", "U", "P", "wait 166667", "end a", "end b"];
        Assert.Equal([.. frame1, .. frame, .. frame], Frames(harness));
        Assert.Equal(3, result.FramesRun);
        Assert.Equal((3, 3, 0 + 1 + 2), (counting.Begins, counting.Ends, counting.FrameNumbers));

        // Every hook of a frame got that frame's number, its timing and the run's context, in the Running phase.
        FrameTiming[] timings =
        [
            new(3, 0f, TimeSpan.FromTicks(500_000), false),
            new(4, a.Begun[1].Timing.Alpha, TimeSpan.FromTicks(666_667), false),
            new(4, a.Begun[2].Timing.Alpha, TimeSpan.FromTicks(666_667), false),
        ];
        foreach (FrameProbe probe in new[] { a, b })
        {
            Assert.Equal([0L, 1L, 2L], probe.Begun.Select(seen => seen.FrameNumber));
            Assert.Equal(timings, probe.Begun.Select(seen => seen.Timing));
            Assert.All(probe.Begun, seen => Assert.Equal(HostPhase.Running, seen.Phase));
            Assert.All(probe.Begun, seen => Assert.Same(harness.Context, seen.Engine));
            Assert.Equal(Describe(probe.Begun), Describe(probe.Ended));
        }
    }

    [Fact]
    public void ScriptedEvent_SeenSameFrame()
    {
        List<List<int>> seen = [];
        int updates = 0;
        using HostHarness harness = new() { Setup = platform => platform.Inner.Enqueue(Display(7)) };
        FrameProbe probe = new(harness.Journal, "probe") { OnBegin = frame => seen.Add(Displays(frame.Engine.Platform.Events)) };
        ProbeGame game = new(harness, probe)
        {
            OnInitialize = context => context.World.Schedules[ScheduleLabel.Update].Add(
                new JournalSystem(harness.Journal, "U")
                {
                    // Queued during frame 2, so frame 3's pump hands it out.
                    OnRun = _ =>
                    {
                        if (++updates == 2)
                        {
                            ((RecordingPlatform)context.Platform).Inner.Enqueue(Display(9));
                        }
                    },
                },
                new SystemOptions { Name = "U" }),
        };

        _ = harness.Run(game, options => options with { FrameLimit = 3 });

        // The event queued before the run reaches frame 1, the one queued in frame 2 reaches frame 3, and each frame sees
        // only its own pump's batch.
        Assert.Equal([[7], [], [9]], seen);
    }

    [Fact]
    public void QuitFrame_StillBeginsAndEnds()
    {
        List<string> kinds = [];
        int updates = 0;
        using HostHarness harness = new();
        FrameProbe probe = new(harness.Journal, "probe")
        {
            OnBegin = frame =>
            {
                foreach (PlatformEvent platformEvent in frame.Engine.Platform.Events.Events)
                {
                    kinds.Add($"{frame.FrameNumber}:{platformEvent.Kind}");
                }
            },
        };
        ProbeGame game = new(harness, probe)
        {
            OnInitialize = context => context.World.Schedules[ScheduleLabel.Update].Add(
                new JournalSystem(harness.Journal, "U")
                {
                    OnRun = _ =>
                    {
                        if (++updates == 2)
                        {
                            ((RecordingPlatform)context.Platform).Inner.Enqueue(PlatformEvent.Create(new PlatformEventHeader(PlatformEventKind.QuitRequested, default, 0)));
                        }
                    },
                },
                new SystemOptions { Name = "U" }),
        };

        HostRunResult result = harness.Run(game, options => options with { FrameLimit = 10 });

        // Frame 3 pumped the quit request: its BeginFrame saw it, and its EndFrame still ran before the loop ended.
        Assert.Equal(3, result.FramesRun);
        Assert.Equal(["2:QuitRequested"], kinds);
        Assert.Equal([0L, 1L, 2L], probe.Ended.Select(frame => frame.FrameNumber));
    }

    [Fact]
    public void Hooks_DoNotAllocate()
    {
        // Warm up the exact calls on another registry, so the measured one is fresh: its first call is measured too.
        using (ModuleFixture warm = new())
        {
            _ = CallHooks(warm, frames: 10);
        }

        using ModuleFixture fixture = new();
        (long allocated, CountingModule first, CountingModule second) = CallHooks(fixture, frames: 1000);

        Assert.Equal(0, allocated);
        Assert.Equal((1000L, 1000L, 1000L, 1000L), (first.Begins, first.Ends, second.Begins, second.Ends));
        Assert.Equal(999L * 1000 / 2, first.FrameNumbers);
    }

    // Starts two counting frame modules, then calls BeginFrame and EndFrame for the given number of frames and returns
    // the bytes the calls allocated.
    private static (long Allocated, CountingModule First, CountingModule Second) CallHooks(ModuleFixture fixture, int frames)
    {
        CountingModule first = new("first");
        CountingModule second = new("second");
        fixture.AddAll(first, second);
        Assert.True(fixture.Registry.Start(fixture.Context).IsSuccess);
        ModuleRegistry registry = fixture.Registry;
        EngineContext context = fixture.Context;
        FrameTiming timing = new(1, 0.5f, TimeSpan.FromTicks(166_667), false);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int number = 0; number < frames; number++)
        {
            FrameContext frame = new(number, timing, HostPhase.Running, context);
            registry.BeginFrame(frame);
            registry.EndFrame(frame);
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        return (allocated, first, second);
    }

    // Systems that journal F (FixedUpdate), U (Update) and P (PostUpdate) on each run.
    private static Action<EngineContext> AddJournalSystems(HostHarness harness) => context =>
    {
        foreach ((ScheduleLabel label, string name) in new[] { (ScheduleLabel.FixedUpdate, "F"), (ScheduleLabel.Update, "U"), (ScheduleLabel.PostUpdate, "P") })
        {
            context.World.Schedules[label].Add(new JournalSystem(harness.Journal, name, journalRuns: true), new SystemOptions { Name = name });
        }
    };

    // The journal from the first frame's pump to the game's shutdown.
    private static List<string> Frames(HostHarness harness)
    {
        int first = harness.Journal.IndexOf("pump");
        int last = harness.Journal.FindIndex(entry => entry.StartsWith("shutdown", StringComparison.Ordinal));
        Assert.True(first >= 0 && last > first, string.Join(", ", harness.Journal));
        return harness.Journal[first..last];
    }

    private static string[] Describe(List<FrameContext> frames) =>
        [.. frames.Select(frame => $"{frame.FrameNumber} {frame.Timing} {frame.Phase} {frame.Engine.GetHashCode()}")];

    private static PlatformEvent Display(int display) =>
        PlatformEvent.CreateDisplay(new PlatformEventHeader(PlatformEventKind.DisplayAdded, default, 0), new DisplayId((uint)display));

    private static List<int> Displays(PlatformEventBatch batch)
    {
        List<int> displays = [];
        foreach (PlatformEvent platformEvent in batch.Events)
        {
            displays.Add((int)platformEvent.Display.Value);
        }

        return displays;
    }
}
