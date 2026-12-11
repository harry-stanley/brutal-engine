using System;
using System.Globalization;
using System.IO;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using SpriteStress.Benchmark;

namespace SpriteStress.Tests.Benchmark;

/// <summary>Runs games under the benchmark on the headless host and ends them as the sample's <c>Program</c> does.</summary>
internal static class BenchmarkRuns
{
    /// <summary>A fake backend that records nothing (so it allocates nothing), with timestamp queries or without.</summary>
    public static FakeGraphicsBackend Backend(bool timestamps) => new(new FakeBackendScript
    {
        RecordCalls = false,
        Capabilities = timestamps
            ? FakeBackendScript.DefaultCapabilities with { Features = GraphicsFeatures.TimestampQueries }
            : FakeBackendScript.DefaultCapabilities,
    });

    /// <summary>A headless host for the sample's engine options (<see cref="Program.CreateEngineOptions"/>).</summary>
    public static HeadlessHost Host(FakeGraphicsBackend? backend, SampleOptions? options = null, int framesInFlight = 2)
    {
        EngineOptions engine = Program.CreateEngineOptions(options ?? new SampleOptions());
        return new HeadlessHost(new HeadlessHostOptions
        {
            Engine = engine with
            {
                Headless = HeadlessMode.Offscreen,
                Logging = new LoggingOptions { File = false }, // the fake platform deletes its folder at dispose
                Graphics = engine.Graphics with { FramesInFlight = framesInFlight },
            },
            Graphics = backend,
        });
    }

    /// <summary>
    /// Runs a game under the benchmark, then ends the run with <see cref="BenchmarkReport.Complete"/>. The frame limit is
    /// a backstop below <see cref="ScriptedFrames.MaxFrames"/>: the benchmark ends its runs well before it.
    /// </summary>
    public static Outcome Run(HeadlessHost host, IGame game, BenchmarkOptions options, int sprites = 7, int frameLimit = 400)
    {
        BenchmarkModule module = new(options);
        HostRunResult result = host.Run(new BenchmarkGame(game, module), frameLimit);
        using StringWriter output = new(CultureInfo.InvariantCulture);
        using StringWriter error = new(CultureInfo.InvariantCulture);
        int exit = BenchmarkReport.Complete(sprites, options, module, result, output, error);
        return new Outcome(exit, result, module, output.ToString(), error.ToString());
    }

    /// <summary>A fresh path for a report in the temporary directory.</summary>
    public static string ReportPath() => Path.Combine(Path.GetTempPath(), $"spritestress-{Guid.NewGuid():N}.json");
}

/// <summary>How a benchmark run ended: the exit code, the host's result, the module and what was printed.</summary>
internal sealed record Outcome(int ExitCode, HostRunResult Result, BenchmarkModule Module, string Output, string Error);

/// <summary>A game that only runs the scripted module's systems: one each in FixedUpdate, Update and PostUpdate.</summary>
internal sealed class ScriptedGame(ScriptedFrames frames) : IGame
{
    public void ConfigureModules(ModuleRegistry modules) => modules.Add(frames);

    public Result Initialize(EngineContext context)
    {
        ScheduleCollection schedules = context.World.Schedules;
        schedules[ScheduleLabel.FixedUpdate].Add(new ActionSystem(frames.OnFixedStep), new SystemOptions { Name = "Scripted.FixedStep" });
        schedules[ScheduleLabel.Update].Add(new ActionSystem(frames.OnUpdate), new SystemOptions { Name = "Scripted.Update" });
        schedules[ScheduleLabel.PostUpdate].Add(new ActionSystem(frames.OnPostUpdate), new SystemOptions { Name = "Scripted.PostUpdate" });
        return frames.InitializeResult;
    }

    public void Shutdown(EngineContext context)
    {
    }
}

/// <summary>A system that calls an action each run.</summary>
internal sealed class ActionSystem(Action run) : ISystem
{
    public void Configure(SystemBuilder builder)
    {
    }

    public void Run(in SystemContext context) => run();
}

/// <summary>
/// Scripts the times a frame takes on the host's manual clock, registered after the benchmark's module. Frame k of the
/// game's run (counted as the benchmark counts: rendered or simulated, never a minimised iteration) advances the clock
/// in its Update system by <see cref="SimulationMilliseconds"/>, 0.5 ms in each fixed step, in its PostUpdate system by
/// <see cref="PostUpdateMilliseconds"/> and in <c>Record</c> by <see cref="RenderMilliseconds"/>; its labelled pass's GPU
/// time is <see cref="GpuTicks"/> (1 ns ticks). Warm-up frames take far longer than measured ones, so a report that
/// includes one can't match. The fake GPU completes a frame <see cref="CompletionLag"/> frames after its submit, in
/// <c>EndFrame</c> (so before the benchmark's next read), except the frames <see cref="Incomplete"/> names, which only the
/// device's own wait completes once their slot is reused. Records each frame's steps and device frame number into
/// preallocated arrays, so the steady frames allocate nothing unless <see cref="Allocate"/> is set.
/// </summary>
internal sealed class ScriptedFrames(HeadlessHost host, FakeGraphicsBackend? backend, int warmup) : EngineModule(new ModuleInfo { Name = "Tests.Scripted" })
{
    public const int MaxFrames = 512;

    private GraphicsDevice? _graphics;
    private FakePlatformWindow? _window;
    private DebugLabel _label;
    private int _framesInFlight;
    private bool _extracted;
    private bool _minimised;

    public bool LabelPass { get; init; }

    public bool Allocate { get; init; }

    public int MinimiseAt { get; init; } = -1;

    // Up to frames in flight - 1: a frame completes at the latest in the EndFrame before its slot comes round again.
    public int CompletionLag { get; init; }

    public Func<int, bool>? Incomplete { get; init; }

    public Result InitializeResult { get; init; } = Result.Success;

    public int[] Steps { get; } = new int[MaxFrames];

    public long[] DeviceFrames { get; } = new long[MaxFrames];

    public int Frames { get; private set; }

    public int Paused { get; private set; }

    public object? Garbage { get; private set; }

    public double SimulationMilliseconds(int frame) => frame < warmup ? 100 : frame - warmup + 1;

    public double PostUpdateMilliseconds(int frame) => frame < warmup ? 30 : 0.125 * (frame - warmup + 1);

    // What sim_ms must read for a frame: its Update, its fixed steps and its PostUpdate.
    public double ExpectedSimulation(int frame) => SimulationMilliseconds(frame) + (0.5 * Steps[frame]) + PostUpdateMilliseconds(frame);

    public double RenderMilliseconds(int frame) => frame < warmup ? 50 : 0.25 * (frame - warmup + 1);

    public ulong GpuTicks(int frame) => frame < warmup ? 400_000_000UL : (ulong)(frame - warmup + 1) * 100_000;

    // The tick the fake reports for a device frame's query: 0 at a pass's start, its scripted time at its end.
    public ulong TimestampTicks(long deviceFrame, int query) => query == 0 ? 0 : GpuTicks((int)(deviceFrame - DeviceFrames[0]));

    public void OnUpdate()
    {
        host.Time.Advance(TimeSpan.FromMilliseconds(SimulationMilliseconds(Frames)));
        if (Allocate)
        {
            Garbage = new byte[64];
        }
    }

    public void OnFixedStep() => host.Time.Advance(TimeSpan.FromMilliseconds(0.5));

    public void OnPostUpdate() => host.Time.Advance(TimeSpan.FromMilliseconds(PostUpdateMilliseconds(Frames)));

    public override Result Start(EngineContext context)
    {
        _graphics = context.Graphics;
        _framesInFlight = context.Options.Graphics.FramesInFlight;
        _label = LabelPass ? _graphics!.CreateDebugLabel("sprites") : default;

        // Read here: the platform's window list allocates a view on each read, which would count in a steady frame.
        _window = _graphics is null ? null : host.Platform.Windows[0];

        // The fake window's first state change that produces an event allocates once per process (24 B, measured cold):
        // warm it here, so the minimise in a measured frame reads 0 B like the benchmark.
        if (MinimiseAt >= 0)
        {
            WindowState state = _window!.State;
            _window.ChangeState(state ^ WindowState.MouseFocus);
            _window.ChangeState(state);
        }

        return Result.Success;
    }

    public override void BeginFrame(in FrameContext frame)
    {
        _extracted = false;
        if (frame.Phase == HostPhase.Running && _minimised && ++Paused == 3)
        {
            _window!.ChangeState(WindowState.Visible);
            _minimised = false;
        }
    }

    public override void Extract(in FrameContext frame)
    {
        _extracted = true;
        DeviceFrames[Frames] = _graphics!.FrameNumber;
    }

    public override void Record(in FrameContext frame, CommandList commands, in RenderTarget target)
    {
        if (frame.Phase != HostPhase.Running)
        {
            return;
        }

        host.Time.Advance(TimeSpan.FromMilliseconds(RenderMilliseconds(Frames)));
        if (LabelPass)
        {
            commands.BeginComputePass(_label).End();
        }

        if (Frames == MinimiseAt)
        {
            _window!.ChangeState(WindowState.Visible | WindowState.Minimized);
            _minimised = true;
        }
    }

    public override void EndFrame(in FrameContext frame)
    {
        if (frame.Phase != HostPhase.Running || (_graphics is not null && !_extracted))
        {
            return;
        }

        Steps[Frames] = frame.Timing.Steps;
        // The GPU "finishes" the frame CompletionLag frames back, so its timestamps are readable from the next frame on.
        int done = Frames - CompletionLag;
        if (_graphics is not null && done >= 0 && Incomplete?.Invoke(done) != true)
        {
            backend!.LastDevice!.CompleteFrame((int)(DeviceFrames[done] % _framesInFlight));
        }

        Frames++;
    }
}
