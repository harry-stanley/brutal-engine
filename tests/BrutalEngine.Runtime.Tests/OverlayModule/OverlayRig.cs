using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging.Sinks;
using BrutalEngine.DebugOverlay;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime.Internal;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using Xunit;

namespace BrutalEngine.Runtime.Tests.OverlayModule;

/// <summary>
/// Runs the real host through <see cref="HostRun"/> with a window over a <see cref="FakePlatform"/> and a
/// <see cref="FakeGraphicsBackend"/>, with the run's development-build switch and, unless <see cref="RealOverlay"/>, a
/// <see cref="FakeOverlay"/> in place of the real overlay.
/// </summary>
internal sealed class OverlayRig : IDisposable
{
    public FakeGraphicsBackend Backend { get; } = new(new FakeBackendScript());

    public FakePlatform? Platform { get; private set; }

    // The overlay journals into this, and so does OverlayProbe.
    public List<string> Journal { get; } = [];

    public bool DevelopmentBuild { get; init; } = true;

    public bool RealOverlay { get; init; }

    // The fake overlays the factory created, in order, and the options each got.
    public List<FakeOverlay> Overlays { get; } = [];

    // Configures each fake overlay as the factory creates it.
    public Action<FakeOverlay>? SetupOverlay { get; init; }

    public MemoryLogSink? LogTail { get; private set; }

    public FakeOverlay Overlay => Assert.Single(Overlays);

    public FakeBackendDevice Device => Backend.LastDevice!;

    // Options for a run with a window and the fake backend, the splash off.
    public EngineOptions Options(Func<EngineOptions, EngineOptions>? configure = null)
    {
        EngineOptions options = new()
        {
            Organization = "BrutalEngine",
            Application = "OverlayModuleTests",
            Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose, while a log file is open
            Backends = new HostBackends { CreatePlatform = CreatePlatform, Graphics = Backend },
            Splash = new SplashOptions { Enabled = false },
        };
        return configure is null ? options : configure(options);
    }

    public HostRunResult Run(IGame game, EngineOptions options)
    {
        HostRun run = new(game, options, (platformOptions, _) => CreatePlatform(platformOptions), _ => throw new InvalidOperationException("The default graphics backend isn't used."))
        {
            DevelopmentBuild = DevelopmentBuild,
            CreateOverlay = RealOverlay ? null : CreateFake,
        };
        HostRunResult result = run.Run();
        LogTail = run.LogTail;
        return result;
    }

    // The log lines of the level and category, messages only.
    public List<string> LogLines(string level, string category)
    {
        var records = new MemoryLogRecord[LogTail!.CapacityEntries];
        int count = LogTail.CopyTo(records, new byte[LogTail.CapacityBytes]);
        return [.. records.Take(count).Where(r => r.Level.ToString() == level && r.Category == category).Select(r => Encoding.UTF8.GetString(r.Message.Span))];
    }

    // Makes the fake device measure labelled passes: query i of frame f reads f * 10^6 + i * (f + 1) * 1000 ticks, so a
    // pass of frame f lasts (f + 1) * 1000 ticks, 2.5 ns each.
    public void EnableTimestamps()
    {
        Backend.Script.Capabilities = FakeBackendScript.DefaultCapabilities with
        {
            Features = GraphicsFeatures.TimestampQueries,
            Limits = FakeBackendScript.DefaultCapabilities.Limits with { TimestampPeriodNanoseconds = 2.5 },
        };
        Backend.Script.TimestampTicks = static (frame, index) => (ulong)((frame * 1_000_000) + (index * (frame + 1) * 1000));
    }

    public static double PassMilliseconds(long frame) => (frame + 1) * 1000 * 2.5 / 1e6;

    public void Dispose() => Platform?.Dispose();

    private Result<DebugOverlayModule.OverlayDriver> CreateFake(OverlayOptions options)
    {
        FakeOverlay overlay = new(options, Journal);
        Overlays.Add(overlay);
        SetupOverlay?.Invoke(overlay);
        return overlay;
    }

    private Result<IPlatform> CreatePlatform(PlatformOptions options)
    {
        Platform = new FakePlatform(new FakePlatformOptions { Headless = options.Headless }) { PumpAdvance = TimeSpan.FromMilliseconds(7) };
        return Platform;
    }
}

/// <summary>What one <see cref="FakeOverlay.Layout"/> got, copied.</summary>
internal sealed record LayoutCall(
    int FixedSteps, long SpiralCount, (string Name, int Runs, string[] Systems)[] Schedules, bool GpuAvailable, long GpuFrame, PassTiming[] Passes);

/// <summary>
/// Stands in for the overlay: journals each call ("overlay begin") and copies what it got, unless <see cref="Quiet"/>,
/// when it allocates nothing and keeps only the FixedUpdate section's system names of the last layout.
/// </summary>
internal sealed class FakeOverlay(OverlayOptions options, List<string> journal) : DebugOverlayModule.OverlayDriver
{
    private readonly string?[] _lastFixedNames = new string?[4];
    private int _lastFixedCount;

    public OverlayOptions Options { get; } = options;

    public bool Quiet { get; set; }

    public OverlayCapture CaptureValue { get; set; }

    public List<(PlatformEventKind[] Kinds, TimeSpan Delta)> Inputs { get; } = [];

    public List<LayoutCall> Layouts { get; } = [];

    public List<OverlayTarget> Targets { get; } = [];

    // The result of each Record call by its index; success with no created resources when null.
    public Func<int, Result<OverlayRecordStats>>? RecordResult { get; set; }

    public int Closes { get; private set; }

    public string[] LastFixedNames => [.. _lastFixedNames.Take(_lastFixedCount).Select(n => n!)];

    public override OverlayCapture Capture => CaptureValue;

    public override void BeginFrame(in OverlayInput input)
    {
        if (!Quiet)
        {
            journal.Add("overlay begin");
            Inputs.Add(([.. input.Events.Events.ToArray().Select(e => e.Kind)], input.Delta));
        }
    }

    public override void Layout(in OverlayStats stats)
    {
        ReadOnlySpan<SystemTiming> fixedSystems = stats.Schedules[0].Systems.Span;
        _lastFixedCount = fixedSystems.Length;
        for (int i = 0; i < fixedSystems.Length; i++)
        {
            _lastFixedNames[i] = fixedSystems[i].Name;
        }

        if (!Quiet)
        {
            journal.Add("overlay layout");
            (string, int, string[])[] schedules = [.. stats.Schedules.ToArray().Select(s => (s.Name, s.Runs, s.Systems.ToArray().Select(t => t.Name).ToArray()))];
            Layouts.Add(new LayoutCall(stats.FixedSteps, stats.SpiralCount, schedules, stats.GpuTimingAvailable, stats.GpuFrameNumber, stats.GpuPasses.ToArray()));
        }
    }

    public override Result<OverlayRecordStats> Record(CommandList commands, in OverlayTarget target)
    {
        int index = Targets.Count;
        if (!Quiet)
        {
            journal.Add("overlay record");
            Targets.Add(target);
        }

        return RecordResult?.Invoke(index) ?? new OverlayRecordStats();
    }

    // Journals whether the device and the window were still live.
    public override void Close()
    {
        Closes++;
        bool deviceLive = true;
        try
        {
            _ = Options.Device.Statistics;
        }
        catch (ObjectDisposedException)
        {
            deviceLive = false;
        }

        journal.Add($"overlay close, device {(deviceLive ? "live" : "disposed")}, window {(((FakePlatformWindow)Options.Window).IsDisposed ? "disposed" : "live")}");
    }
}

/// <summary>A game module that journals its hooks with the frame's phase ("probe begin Running") and runs test hooks.</summary>
internal sealed class OverlayProbe(List<string> journal) : EngineModule(new ModuleInfo { Name = "probe" })
{
    public Action<FrameContext>? OnBegin { get; init; }

    public Action<FrameContext, CommandList, RenderTarget>? OnRecord { get; init; }

    public Action<FrameContext>? OnEnd { get; init; }

    public bool Quiet { get; init; }

    public override void BeginFrame(in FrameContext frame)
    {
        Add("begin", frame);
        OnBegin?.Invoke(frame);
    }

    public override void Prepare(in FrameContext frame)
    {
        Add("prepare", frame);
    }

    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        Add("record", frame);
        OnRecord?.Invoke(frame, commands, target);
    }

    public override void EndFrame(in FrameContext frame)
    {
        Add("end", frame);
        OnEnd?.Invoke(frame);
    }

    private void Add(string hook, in FrameContext frame)
    {
        if (!Quiet)
        {
            journal.Add($"probe {hook} {frame.Phase}");
        }
    }
}

/// <summary>A game with the given modules; keeps its context and runs a hook at initialisation.</summary>
internal sealed class OverlayGame(params IEngineModule[] modules) : IGame
{
    public Func<EngineContext, Result>? OnInitialize { get; init; }

    public EngineContext? Context { get; private set; }

    public IReadOnlyList<ModuleStatus> Statuses { get; private set; } = [];

    public void ConfigureModules(ModuleRegistry registry)
    {
        foreach (IEngineModule module in modules)
        {
            registry.Add(module);
        }
    }

    public Result Initialize(EngineContext context)
    {
        Context = context;
        Statuses = context.Modules.Statuses;
        return OnInitialize?.Invoke(context) ?? Result.Success;
    }

    public void Shutdown(EngineContext context)
    {
    }
}
