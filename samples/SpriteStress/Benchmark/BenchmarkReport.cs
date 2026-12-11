using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using BrutalEngine.Runtime;

namespace SpriteStress.Benchmark;

/// <summary>
/// The benchmark's report (README, "Benchmark"): the run's shape, the median and 99th percentile of each time column,
/// and the host's steady-state allocation measurement. A column no frame has a value for is unavailable, never zero.
/// </summary>
/// <remarks>Immutable; creating and formatting one allocates (after the run).</remarks>
internal sealed record BenchmarkReport
{
    /// <summary>What an unavailable column's values read in the summary line.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The number of sprites.</summary>
    public required int Sprites { get; init; }

    /// <summary>The warm-up frames.</summary>
    public required int Warmup { get; init; }

    /// <summary>The measured frames.</summary>
    public required int Frames { get; init; }

    /// <summary>The present mode in use (<see cref="BenchmarkModule.PresentMode"/>).</summary>
    public required string PresentMode { get; init; }

    /// <summary>The CPU time per frame (<see cref="FrameSample.CpuMilliseconds"/>).</summary>
    public required ColumnStats? Cpu { get; init; }

    /// <summary>The simulation time per frame.</summary>
    public required ColumnStats? Simulation { get; init; }

    /// <summary>The render time per frame; <see langword="null"/> (unavailable) without a graphics device.</summary>
    public required ColumnStats? Render { get; init; }

    /// <summary>The GPU time per frame; <see langword="null"/> (unavailable) when the device reported none.</summary>
    public required ColumnStats? Gpu { get; init; }

    /// <summary>The number of measured frames with a GPU time.</summary>
    public required int GpuFrames { get; init; }

    /// <summary>The host's <see cref="HostRunResult.SteadyStateAllocatedBytes"/>.</summary>
    public required long SteadyStateAllocatedBytes { get; init; }

    /// <summary>The host's <see cref="HostRunResult.SteadyStateFrames"/>.</summary>
    public required long SteadyStateFrames { get; init; }

    /// <summary>
    /// Ends a benchmark run: without a report when the run failed (its exit code) or ended before every measured frame
    /// (exit 4); otherwise prints the summary line to <paramref name="output"/>, writes the JSON to
    /// <see cref="BenchmarkOptions.ReportPath"/> when there is one (exit 4 if that fails), and exits 4 when the steady
    /// frames allocated, with the byte count in the error, or 0.
    /// </summary>
    /// <param name="sprites">The number of sprites.</param>
    /// <param name="options">The benchmark's options.</param>
    /// <param name="module">The run's benchmark module.</param>
    /// <param name="result">How the run ended.</param>
    /// <param name="output">Where the summary line goes.</param>
    /// <param name="error">Where a failure's one line goes.</param>
    /// <returns>The process exit code.</returns>
    public static int Complete(int sprites, BenchmarkOptions options, BenchmarkModule module, HostRunResult result, TextWriter output, TextWriter error)
    {
        if (result.ExitCode != HostExitCode.Success)
        {
            error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"spritestress: no benchmark report: the run ended with exit code {(int)result.ExitCode}."));
            return (int)result.ExitCode;
        }

        if (module.Samples.Count < options.Frames)
        {
            error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"spritestress: no benchmark report: the run ended after {module.Samples.Count} of {options.Frames} measured frames."));
            return (int)HostExitCode.RuntimeFailure;
        }

        BenchmarkReport report = Create(sprites, options, module, result);
        output.WriteLine(report.ToSummaryLine());
        if (options.ReportPath is { } path)
        {
            try
            {
                using FileStream file = File.Create(path);
                report.WriteJson(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"spritestress: the report couldn't be written to '{path}': {exception.Message}");
                return (int)HostExitCode.RuntimeFailure;
            }
        }

        if (result.SteadyStateAllocatedBytes != 0)
        {
            error.WriteLine(string.Create(CultureInfo.InvariantCulture, $"spritestress: the steady frames allocated {result.SteadyStateAllocatedBytes} managed bytes over {result.SteadyStateFrames} steady-state frames; the benchmark allows 0."));
            return (int)HostExitCode.RuntimeFailure;
        }

        return (int)HostExitCode.Success;
    }

    /// <summary>Builds the report from the module's samples and the host's result.</summary>
    /// <param name="sprites">The number of sprites.</param>
    /// <param name="options">The benchmark's options.</param>
    /// <param name="module">The run's benchmark module.</param>
    /// <param name="result">How the run ended.</param>
    /// <returns>The report.</returns>
    public static BenchmarkReport Create(int sprites, BenchmarkOptions options, BenchmarkModule module, HostRunResult result)
    {
        FrameSampleRing samples = module.Samples;
        int gpuFrames = 0;
        for (int i = 0; i < samples.Count; i++)
        {
            gpuFrames += double.IsNaN(samples[i].GpuMilliseconds) ? 0 : 1;
        }

        return new BenchmarkReport
        {
            Sprites = sprites,
            Warmup = options.Warmup,
            Frames = options.Frames,
            PresentMode = module.PresentMode,
            Cpu = ColumnStats.Of(samples, static sample => sample.CpuMilliseconds),
            Simulation = ColumnStats.Of(samples, static sample => sample.SimulationMilliseconds),
            Render = ColumnStats.Of(samples, static sample => sample.RenderMilliseconds),
            Gpu = ColumnStats.Of(samples, static sample => sample.GpuMilliseconds),
            GpuFrames = gpuFrames,
            SteadyStateAllocatedBytes = result.SteadyStateAllocatedBytes,
            SteadyStateFrames = result.SteadyStateFrames,
        };
    }

    /// <summary>
    /// The one-line summary: <c>spritestress: sprites=... frames=... present=... cpu_ms median=... p99=... sim_ms ...
    /// render_ms ... gpu_ms ... steady_alloc_bytes=...</c>, times in milliseconds with three decimals (invariant).
    /// </summary>
    /// <returns>The line, without a line break.</returns>
    public string ToSummaryLine() => string.Create(
        CultureInfo.InvariantCulture,
        $"spritestress: sprites={Sprites} frames={Frames} present={PresentMode} cpu_ms {Column(Cpu)} sim_ms {Column(Simulation)} render_ms {Column(Render)} gpu_ms {Column(Gpu)} steady_alloc_bytes={SteadyStateAllocatedBytes}");

    /// <summary>
    /// Writes the report as one JSON object with a fixed set of members, in this order: <c>version</c> (1),
    /// <c>sprites</c>, <c>warmup</c>, <c>frames</c>, <c>present_mode</c>, <c>cpu_ms</c>, <c>sim_ms</c>, <c>render_ms</c>
    /// and <c>gpu_ms</c> (each <c>{"median": ..., "p99": ...}</c>, numbers in milliseconds, or both <c>null</c> when no
    /// frame has a value: never zero), <c>gpu_frames</c>, <c>steady_alloc_bytes</c> and <c>steady_frames</c>.
    /// </summary>
    /// <param name="stream">Where to write; not closed.</param>
    public void WriteJson(Stream stream)
    {
        using Utf8JsonWriter json = new(stream, new JsonWriterOptions { Indented = true });
        json.WriteStartObject();
        json.WriteNumber("version"u8, 1);
        json.WriteNumber("sprites"u8, Sprites);
        json.WriteNumber("warmup"u8, Warmup);
        json.WriteNumber("frames"u8, Frames);
        json.WriteString("present_mode"u8, PresentMode);
        WriteColumn(json, "cpu_ms"u8, Cpu);
        WriteColumn(json, "sim_ms"u8, Simulation);
        WriteColumn(json, "render_ms"u8, Render);
        WriteColumn(json, "gpu_ms"u8, Gpu);
        json.WriteNumber("gpu_frames"u8, GpuFrames);
        json.WriteNumber("steady_alloc_bytes"u8, SteadyStateAllocatedBytes);
        json.WriteNumber("steady_frames"u8, SteadyStateFrames);
        json.WriteEndObject();
    }

    private static string Column(ColumnStats? stats) => stats is { } value
        ? string.Create(CultureInfo.InvariantCulture, $"median={value.Median:F3} p99={value.P99:F3}")
        : $"median={Unavailable} p99={Unavailable}";

    private static void WriteColumn(Utf8JsonWriter json, ReadOnlySpan<byte> name, ColumnStats? stats)
    {
        json.WriteStartObject(name);
        if (stats is { } value)
        {
            json.WriteNumber("median"u8, value.Median);
            json.WriteNumber("p99"u8, value.P99);
        }
        else
        {
            json.WriteNull("median"u8);
            json.WriteNull("p99"u8);
        }

        json.WriteEndObject();
    }
}
