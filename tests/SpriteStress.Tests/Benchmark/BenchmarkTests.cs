using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using BrutalEngine.Core;
using BrutalEngine.Graphics;
using BrutalEngine.Graphics.Backend;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>
/// The benchmark end to end on the headless host: which frames it measures, the times it reports, the report's schema and
/// summary line, unavailable columns, the present mode it names, and its exit codes.
/// </summary>
public sealed class BenchmarkTests
{
    private const int Warmup = 5;
    private const int Frames = 10;

    private static readonly string[] _members =
    [
        "version", "sprites", "warmup", "frames", "present_mode", "cpu_ms", "sim_ms", "render_ms", "gpu_ms", "gpu_frames",
        "steady_alloc_bytes", "steady_frames",
    ];

    [Fact]
    public void MeasuresAfterWarmup_ReportSchema()
    {
        FakeGraphicsBackend backend = BenchmarkRuns.Backend(timestamps: true);
        using HeadlessHost host = BenchmarkRuns.Host(backend);
        ScriptedFrames frames = new(host, backend, Warmup) { LabelPass = true };
        backend.Script.TimestampTicks = frames.TimestampTicks;
        string path = BenchmarkRuns.ReportPath();
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path }, sprites: 123);

            Assert.Equal((0, ""), (outcome.ExitCode, outcome.Error));
            Assert.Equal(0, outcome.Result.SteadyStateAllocatedBytes);

            // Exactly the frames after the warm-up, each with its scripted times; the run went on for 2 frames in flight.
            Assert.Equal(Warmup + Frames + 2, frames.Frames);
            double[] simulation = new double[Frames];
            double[] render = new double[Frames];
            double[] gpu = new double[Frames];
            for (int j = 0; j < Frames; j++)
            {
                int k = Warmup + j;
                simulation[j] = frames.ExpectedSimulation(k);
                render[j] = frames.RenderMilliseconds(k);
                gpu[j] = frames.GpuTicks(k) * 1.0 / 1_000_000.0;
                Assert.Equal(new FrameSample(frames.DeviceFrames[k], simulation[j], render[j], gpu[j]), outcome.Module.Samples[j]);
            }

            double[] cpu = [.. simulation.Zip(render, (s, r) => s + r)];
            Assert.Equal(
                Invariant($"spritestress: sprites=123 frames={Frames} present=fifo cpu_ms {Line(cpu)} sim_ms {Line(simulation)} render_ms {Line(render)} gpu_ms {Line(gpu)} steady_alloc_bytes=0{Environment.NewLine}"),
                outcome.Output);

            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = report.RootElement;
            Assert.Equal(_members, root.EnumerateObject().Select(member => member.Name));
            Assert.Equal((1, 123, Warmup, Frames, "fifo"), (root.GetProperty("version"u8).GetInt32(), root.GetProperty("sprites"u8).GetInt32(), root.GetProperty("warmup"u8).GetInt32(), root.GetProperty("frames"u8).GetInt32(), root.GetProperty("present_mode"u8).GetString()));
            AssertColumn(cpu, root.GetProperty("cpu_ms"u8));
            AssertColumn(simulation, root.GetProperty("sim_ms"u8));
            AssertColumn(render, root.GetProperty("render_ms"u8));
            AssertColumn(gpu, root.GetProperty("gpu_ms"u8));
            Assert.Equal(Frames, root.GetProperty("gpu_frames"u8).GetInt32());
            Assert.Equal(0, root.GetProperty("steady_alloc_bytes"u8).GetInt64());
            Assert.Equal(outcome.Result.SteadyStateFrames, root.GetProperty("steady_frames"u8).GetInt64());
            Assert.True(outcome.Result.SteadyStateFrames > Frames, $"{outcome.Result.SteadyStateFrames} steady frames");
        }
        finally
        {
            File.Delete(path);
        }
    }

    public enum NoTimings
    {
        FeatureMissing,
        NoLabelledPass,
        NoGraphics,
    }

    [Theory]
    [InlineData(NoTimings.FeatureMissing)]
    [InlineData(NoTimings.NoLabelledPass)]
    [InlineData(NoTimings.NoGraphics)]
    public void NoGpuTimings_Unavailable(NoTimings why)
    {
        FakeGraphicsBackend? backend = why == NoTimings.NoGraphics ? null : BenchmarkRuns.Backend(timestamps: why == NoTimings.NoLabelledPass);
        using HeadlessHost host = BenchmarkRuns.Host(backend);
        ScriptedFrames frames = new(host, backend, Warmup) { LabelPass = why == NoTimings.FeatureMissing };
        string path = BenchmarkRuns.ReportPath();
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path });

            Assert.Equal(0, outcome.ExitCode);
            Assert.Contains(" gpu_ms median=unavailable p99=unavailable ", outcome.Output, StringComparison.Ordinal);
            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            JsonElement root = report.RootElement;
            AssertNullColumn(root.GetProperty("gpu_ms"u8));
            Assert.Equal(0, root.GetProperty("gpu_frames"u8).GetInt32());

            // Without graphics there is no render time and no present mode either, and no extra frames.
            bool graphics = backend is not null;
            Assert.Equal(graphics ? "fifo" : "none", root.GetProperty("present_mode"u8).GetString());
            Assert.Equal(Warmup + Frames + (graphics ? 2 : 0), frames.Frames);
            Assert.Equal(!graphics, outcome.Output.Contains(" render_ms median=unavailable p99=unavailable ", StringComparison.Ordinal));
            if (graphics)
            {
                Assert.Equal(JsonValueKind.Number, root.GetProperty("render_ms"u8).GetProperty("median"u8).ValueKind);
            }
            else
            {
                AssertNullColumn(root.GetProperty("render_ms"u8));
                double[] simulation = [.. Enumerable.Range(Warmup, Frames).Select(frames.ExpectedSimulation)];
                AssertColumn(simulation, root.GetProperty("cpu_ms"u8));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    // The sample's own engine options on a fake adapter that has timestamp queries but, like a real one, enables an
    // optional feature only when the device asks for it. The debug overlay, which asks for timestamps itself, is off.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SampleOptions_TimestampsOnlyWhenBenchmarking(bool benchmark)
    {
        FakeGraphicsBackend fake = BenchmarkRuns.Backend(timestamps: true);
        NegotiatingBackend backend = new(fake);
        SampleOptions options = new() { Sprites = 1_000, Seed = 3, Benchmark = benchmark ? new BenchmarkOptions { Warmup = 3, Frames = 30 } : null };
        EngineOptions engine = Program.CreateEngineOptions(options);
        using HeadlessHost host = new(new HeadlessHostOptions
        {
            Engine = engine with { Headless = HeadlessMode.Offscreen, Logging = new LoggingOptions { File = false }, DebugOverlay = false },
            Graphics = backend,
        });

        Outcome outcome = BenchmarkRuns.Run(host, new CompletingGame(new SpriteStressGame(options), fake), new BenchmarkOptions { Warmup = 3, Frames = 30 }, sprites: 1_000);

        // The scene's one labelled pass reads the fake's default ticks, 1,000 of 1 ns each, in every measured frame.
        Assert.Equal((0, ""), (outcome.ExitCode, outcome.Error));
        Assert.Equal(benchmark ? GraphicsFeatures.TimestampQueries : GraphicsFeatures.None, backend.Requested);
        string gpu = benchmark ? " gpu_ms median=0.001 p99=0.001 " : " gpu_ms median=unavailable p99=unavailable ";
        Assert.Contains(gpu, outcome.Output, StringComparison.Ordinal);
        Assert.Equal(30, outcome.Module.Samples.Count);
        Assert.Equal(benchmark ? 30 : 0, Enumerable.Range(0, 30).Count(i => !double.IsNaN(outcome.Module.Samples[i].GpuMilliseconds)));
    }

    // Frames in flight; the measured frames (0-based) whose GPU work the fake never completes in time, comma-separated.
    [Theory]
    [InlineData(2, "")]
    [InlineData(3, "")]
    [InlineData(2, "1,4,7")]
    [InlineData(3, "0,9")]
    public void LateOrMissingGpuCompletion_TimesExactlyTheCompletedFrames(int framesInFlight, string missing)
    {
        // Each frame completes as late as it can and still be read: in the EndFrame before its slot's next frame begins.
        int[] lost = missing.Length == 0 ? [] : Array.ConvertAll(missing.Split(','), int.Parse);
        FakeGraphicsBackend backend = BenchmarkRuns.Backend(timestamps: true);
        using HeadlessHost host = BenchmarkRuns.Host(backend, framesInFlight: framesInFlight);
        ScriptedFrames frames = new(host, backend, Warmup)
        {
            LabelPass = true,
            CompletionLag = framesInFlight - 1,
            Incomplete = frame => Array.IndexOf(lost, frame - Warmup) >= 0,
        };
        backend.Script.TimestampTicks = frames.TimestampTicks;
        string path = BenchmarkRuns.ReportPath();
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path });

            // A GPU time at exactly the completed frames, the statistics over those only, and gpu_frames counting them.
            Assert.Equal((0, ""), (outcome.ExitCode, outcome.Error));
            double[] timed = [.. Enumerable.Range(0, Frames).Where(j => Array.IndexOf(lost, j) < 0).Select(j => frames.GpuTicks(Warmup + j) / 1_000_000.0)];
            for (int j = 0; j < Frames; j++)
            {
                double expected = Array.IndexOf(lost, j) >= 0 ? double.NaN : frames.GpuTicks(Warmup + j) / 1_000_000.0;
                Assert.Equal(expected, outcome.Module.Samples[j].GpuMilliseconds);
            }

            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            Assert.Equal(Frames - lost.Length, report.RootElement.GetProperty("gpu_frames"u8).GetInt32());
            AssertColumn(timed, report.RootElement.GetProperty("gpu_ms"u8));
            Assert.Contains(Invariant($" gpu_ms {Line(timed)} "), outcome.Output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void Graphics_RunsFramesInFlightPastTheMeasuredFrames(int framesInFlight)
    {
        FakeGraphicsBackend backend = BenchmarkRuns.Backend(timestamps: true);
        using HeadlessHost host = BenchmarkRuns.Host(backend, framesInFlight: framesInFlight);
        ScriptedFrames frames = new(host, backend, Warmup) { LabelPass = true };
        backend.Script.TimestampTicks = frames.TimestampTicks;

        Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames });

        // Every measured frame got its GPU time, the last one in the last extra frame.
        Assert.Equal(0, outcome.ExitCode);
        Assert.Equal(Warmup + Frames + framesInFlight, frames.Frames);
        Assert.Equal(frames.GpuTicks(Warmup + Frames - 1) / 1_000_000.0, outcome.Module.Samples[Frames - 1].GpuMilliseconds);
        Assert.Contains(Invariant($" gpu_ms median={frames.GpuTicks(Warmup + 4) / 1e6:F3} "), outcome.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void MinimisedIterations_AreNotFrames()
    {
        FakeGraphicsBackend backend = BenchmarkRuns.Backend(timestamps: false);
        using HeadlessHost host = BenchmarkRuns.Host(backend);
        ScriptedFrames frames = new(host, backend, Warmup) { MinimiseAt = Warmup + 3 };

        Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames });

        Assert.Equal((0, ""), (outcome.ExitCode, outcome.Error));
        Assert.Equal(3, frames.Paused);
        Assert.Equal(Warmup + Frames + 2, frames.Frames);
        for (int j = 0; j < Frames; j++)
        {
            Assert.Equal(frames.RenderMilliseconds(Warmup + j), outcome.Module.Samples[j].RenderMilliseconds);
        }
    }

    [Theory]
    [InlineData(PresentMode.Fifo, null, "fifo")]
    [InlineData(PresentMode.Mailbox, null, "mailbox")]
    [InlineData(PresentMode.Immediate, null, "immediate")]
    [InlineData(PresentMode.Mailbox, PresentMode.Fifo, "fifo")]
    [InlineData(PresentMode.Fifo, PresentMode.FifoRelaxed, "fifo-relaxed")]
    public void PresentMode_NamesTheSwapchainsMode(PresentMode requested, PresentMode? inUse, string name)
    {
        // The requested mode reaches the swapchain through Program.CreateEngineOptions; the fake reports it unless the
        // row makes it fall back.
        FakeGraphicsBackend backend = BenchmarkRuns.Backend(timestamps: false);
        if (inUse is { } fallback)
        {
            backend.Script.SwapchainInfo = request => FakeBackendScript.DefaultSwapchainInfo(request) with { PresentMode = fallback };
        }

        using HeadlessHost host = BenchmarkRuns.Host(backend, new SampleOptions { PresentMode = requested });
        ScriptedFrames frames = new(host, backend, 0);

        Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = 0, Frames = 3 });

        Assert.Equal(0, outcome.ExitCode);
        Assert.Contains(Invariant($" present={name} "), outcome.Output, StringComparison.Ordinal);
        Assert.Equal(name, BenchmarkReport.Create(7, new BenchmarkOptions(), outcome.Module, outcome.Result).PresentMode);
    }

    [Fact]
    public void SteadyAllocation_Exit4()
    {
        using HeadlessHost host = BenchmarkRuns.Host(null);
        ScriptedFrames frames = new(host, null, Warmup) { Allocate = true };
        string path = BenchmarkRuns.ReportPath();
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path });

            // The report is still printed and written, with the bytes; the error names them and the exit is 4.
            long bytes = outcome.Result.SteadyStateAllocatedBytes;
            Assert.True(bytes > 0, $"{bytes} bytes");
            Assert.Equal(4, outcome.ExitCode);
            Assert.Equal(
                Invariant($"spritestress: the steady frames allocated {bytes} managed bytes over {outcome.Result.SteadyStateFrames} steady-state frames; the benchmark allows 0.{Environment.NewLine}"),
                outcome.Error);
            Assert.EndsWith(Invariant($" steady_alloc_bytes={bytes}{Environment.NewLine}"), outcome.Output, StringComparison.Ordinal);
            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            Assert.Equal(bytes, report.RootElement.GetProperty("steady_alloc_bytes"u8).GetInt64());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Clean_Exit0(bool graphics)
    {
        // The real scene: 1,000 sprites, with the fake backend (timestamps on; SampleOptions_TimestampsOnlyWhenBenchmarking
        // covers the GPU times) or without graphics.
        FakeGraphicsBackend? backend = graphics ? BenchmarkRuns.Backend(timestamps: true) : null;
        SampleOptions options = new() { Sprites = 1_000, Seed = 3 };
        using HeadlessHost host = BenchmarkRuns.Host(backend, options);
        string path = BenchmarkRuns.ReportPath();
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new SpriteStressGame(options), new BenchmarkOptions { Warmup = 3, Frames = 30, ReportPath = path }, sprites: 1_000);

            Assert.Equal((0, ""), (outcome.ExitCode, outcome.Error));
            Assert.StartsWith(Invariant($"spritestress: sprites=1000 frames=30 present={(graphics ? "fifo" : "none")} cpu_ms median="), outcome.Output, StringComparison.Ordinal);
            Assert.EndsWith($" steady_alloc_bytes=0{Environment.NewLine}", outcome.Output, StringComparison.Ordinal);
            Assert.Single(outcome.Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            Assert.Equal(_members, report.RootElement.EnumerateObject().Select(member => member.Name));
            Assert.Equal(30, outcome.Module.Samples.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void HostFailure_PassesItsExitCode_NoReport()
    {
        using HeadlessHost host = BenchmarkRuns.Host(null);
        ScriptedFrames frames = new(host, null, Warmup) { InitializeResult = new EngineError(ErrorKind.Unavailable, "scripted failure") };
        string path = BenchmarkRuns.ReportPath();

        Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { ReportPath = path });

        Assert.Equal((int)HostExitCode.StartupFailed, outcome.ExitCode);
        Assert.Equal($"spritestress: no benchmark report: the run ended with exit code 3.{Environment.NewLine}", outcome.Error);
        Assert.Equal("", outcome.Output);
        Assert.False(File.Exists(path));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(Warmup + Frames - 1)]
    public void EndedBeforeEveryMeasuredFrame_Exit4_NoReport(int frameLimit)
    {
        using HeadlessHost host = BenchmarkRuns.Host(null);
        ScriptedFrames frames = new(host, null, Warmup);
        string path = BenchmarkRuns.ReportPath();

        Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path }, frameLimit: frameLimit);

        Assert.Equal(HostExitCode.Success, outcome.Result.ExitCode);
        Assert.Equal(4, outcome.ExitCode);
        int measured = Math.Max(0, frameLimit - Warmup);
        Assert.Equal(Invariant($"spritestress: no benchmark report: the run ended after {measured} of {Frames} measured frames.{Environment.NewLine}"), outcome.Error);
        Assert.Equal("", outcome.Output);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ReportUnwritable_Exit4()
    {
        using HeadlessHost host = BenchmarkRuns.Host(null);
        ScriptedFrames frames = new(host, null, Warmup);
        string file = BenchmarkRuns.ReportPath();
        File.WriteAllText(file, "a file, not a directory");
        string path = Path.Combine(file, "report.json");
        try
        {
            Outcome outcome = BenchmarkRuns.Run(host, new ScriptedGame(frames), new BenchmarkOptions { Warmup = Warmup, Frames = Frames, ReportPath = path });

            Assert.Equal(4, outcome.ExitCode);
            Assert.StartsWith($"spritestress: the report couldn't be written to '{path}': ", outcome.Error, StringComparison.Ordinal);
            Assert.StartsWith("spritestress: sprites=7 frames=10 ", outcome.Output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    // The nearest-rank percentile, worked independently: the value at the 1-based rank ceil(p * n / 100) of the sorted values.
    private static double Rank(double[] values, int percent)
    {
        double[] sorted = [.. values.Order()];
        return sorted[(int)Math.Ceiling(percent / 100.0 * sorted.Length) - 1];
    }

    private static string Line(double[] values) => Invariant($"median={Rank(values, 50):F3} p99={Rank(values, 99):F3}");

    private static void AssertColumn(double[] values, JsonElement column)
    {
        Assert.Equal(Rank(values, 50), column.GetProperty("median"u8).GetDouble(), 9);
        Assert.Equal(Rank(values, 99), column.GetProperty("p99"u8).GetDouble(), 9);
    }

    private static void AssertNullColumn(JsonElement column)
    {
        Assert.Equal(JsonValueKind.Null, column.GetProperty("median"u8).ValueKind);
        Assert.Equal(JsonValueKind.Null, column.GetProperty("p99"u8).ValueKind);
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The fake backend, with the feature negotiation of a real one: each device enables only the features its adapter
    /// offers (the script's capabilities when this was made) that the request requires or asks for. Records the request.
    /// </summary>
    private sealed class NegotiatingBackend(FakeGraphicsBackend inner) : IGraphicsBackend
    {
        private readonly GraphicsCapabilities _offered = inner.Script.Capabilities;

        public GraphicsFeatures? Requested { get; private set; }

        public string Name => inner.Name;

        public Result<IReadOnlyList<GraphicsAdapterInfo>> EnumerateAdapters(BackendDeviceRequest request) => inner.EnumerateAdapters(request);

        public Result<IBackendDevice> CreateDevice(BackendDeviceRequest request, int adapterIndex, BackendObjectTable objects)
        {
            Requested = request.OptionalFeatures;
            inner.Script.Capabilities = _offered with { Features = _offered.Features & (request.RequiredFeatures | request.OptionalFeatures) };
            return inner.CreateDevice(request, adapterIndex, objects);
        }
    }

    /// <summary>A game, plus a module that makes the fake GPU finish every submitted frame at the frame's end.</summary>
    private sealed class CompletingGame(IGame game, FakeGraphicsBackend backend) : IGame
    {
        public void ConfigureModules(ModuleRegistry modules)
        {
            game.ConfigureModules(modules);
            modules.Add(new Completer(backend));
        }

        public Result Initialize(EngineContext context) => game.Initialize(context);

        public void Shutdown(EngineContext context) => game.Shutdown(context);
    }

    private sealed class Completer(FakeGraphicsBackend backend) : EngineModule(new ModuleInfo { Name = "Tests.Completer" })
    {
        private int _framesInFlight;

        public override Result Start(EngineContext context)
        {
            _framesInFlight = context.Options.Graphics.FramesInFlight;
            return Result.Success;
        }

        public override void EndFrame(in FrameContext frame)
        {
            for (int slot = 0; slot < _framesInFlight; slot++)
            {
                backend.LastDevice!.CompleteFrame(slot);
            }
        }
    }
}
