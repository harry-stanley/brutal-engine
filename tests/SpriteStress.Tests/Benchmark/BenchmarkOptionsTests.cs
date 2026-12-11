using System.IO;
using BrutalEngine.Graphics;
using BrutalEngine.Runtime;
using SpriteStress.Benchmark;
using Xunit;

namespace SpriteStress.Tests.Benchmark;

/// <summary>
/// The benchmark's options and <c>--present-mode</c>, as <see cref="SampleOptions.TryParse"/> reads them: values, ranges,
/// the two meanings of <c>--frames</c>, and the errors.
/// </summary>
public sealed class BenchmarkOptionsTests
{
    // A fully qualified path on the host's OS.
    private static readonly string _report = Path.Combine(Path.GetTempPath(), "spritestress-report.json");

    // Arguments; the expected error (null: accepted); then the present mode, the benchmark's warm-up and frames (-1: no
    // benchmark), its report path and the engine's share.
    public static TheoryData<string[], string?, PresentMode, int, int, string?, string[]> Cases => new()
    {
        { ["--benchmark"], null, PresentMode.Fifo, 120, 1_000, null, [] },
        { ["--benchmark", "--warmup", "0", "--frames", "1"], null, PresentMode.Fifo, 0, 1, null, [] },
        { ["--warmup", "100000", "--frames", "100000", "--report", _report, "--benchmark"], null, PresentMode.Fifo, 100_000, 100_000, _report, [] },

        // --frames is the benchmark's with --benchmark anywhere, the engine's frame limit without it.
        { ["--frames", "5", "--headless", "--benchmark", "--sprites", "9"], null, PresentMode.Fifo, 120, 5, null, ["--headless"] },
        { ["--frames", "300", "--no-graphics"], null, PresentMode.Fifo, -1, -1, null, ["--frames", "300", "--no-graphics"] },

        // The present mode, with or without the benchmark.
        { ["--present-mode", "mailbox"], null, PresentMode.Mailbox, -1, -1, null, [] },
        { ["--present-mode", "immediate", "--benchmark"], null, PresentMode.Immediate, 120, 1_000, null, [] },
        { ["--present-mode", "fifo", "--gpu", "0"], null, PresentMode.Fifo, -1, -1, null, ["--gpu", "0"] },

        // Bad values, each at its range's edges.
        { ["--present-mode", "Mailbox"], "Option '--present-mode' needs fifo, mailbox or immediate, not 'Mailbox'.", default, 0, 0, null, [] },
        { ["--present-mode", "fifo-relaxed"], "Option '--present-mode' needs fifo, mailbox or immediate, not 'fifo-relaxed'.", default, 0, 0, null, [] },
        { ["--present-mode"], "Option '--present-mode' needs fifo, mailbox or immediate.", default, 0, 0, null, [] },
        { ["--benchmark", "--warmup", "-1"], "Option '--warmup' needs a whole number from 0 to 100000, not '-1'.", default, 0, 0, null, [] },
        { ["--benchmark", "--warmup", "100001"], "Option '--warmup' needs a whole number from 0 to 100000, not '100001'.", default, 0, 0, null, [] },
        { ["--benchmark", "--frames", "0"], "Option '--frames' needs a whole number from 1 to 100000, not '0'.", default, 0, 0, null, [] },
        { ["--benchmark", "--frames", "100001"], "Option '--frames' needs a whole number from 1 to 100000, not '100001'.", default, 0, 0, null, [] },
        { ["--benchmark", "--frames"], "Option '--frames' needs a whole number from 1 to 100000.", default, 0, 0, null, [] },
        { ["--benchmark", "--report", "report.json"], "Option '--report' needs a fully qualified path, not 'report.json'.", default, 0, 0, null, [] },

        // Windows-shaped paths that are rooted on Windows but not fully qualified, and relative on every other OS.
        { ["--benchmark", "--report", "C:report.json"], "Option '--report' needs a fully qualified path, not 'C:report.json'.", default, 0, 0, null, [] },
        { ["--benchmark", "--report", @"\report.json"], @"Option '--report' needs a fully qualified path, not '\report.json'.", default, 0, 0, null, [] },
        { ["--benchmark", "--report", ""], "Option '--report' needs a fully qualified path, not ''.", default, 0, 0, null, [] },
        { ["--benchmark", "--report"], "Option '--report' needs a fully qualified path.", default, 0, 0, null, [] },

        // The benchmark's own options need it; the first in argument order is named.
        { ["--warmup", "5"], "Option '--warmup' needs '--benchmark'.", default, 0, 0, null, [] },
        { ["--report", _report, "--warmup", "5"], "Option '--report' needs '--benchmark'.", default, 0, 0, null, [] },

        // A bad value is reported before a missing --benchmark, wherever it comes.
        { ["--warmup", "5", "--sprites", "0"], "Option '--sprites' needs a whole number from 1 to 250000, not '0'.", default, 0, 0, null, [] },

        // Repeats.
        { ["--benchmark", "--frames", "9", "--benchmark"], "Option '--benchmark' appears more than once.", default, 0, 0, null, [] },
        { ["--benchmark", "--frames", "5", "--frames", "6"], "Option '--frames' appears more than once.", default, 0, 0, null, [] },
        { ["--present-mode", "fifo", "--present-mode", "fifo"], "Option '--present-mode' appears more than once.", default, 0, 0, null, [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Parse_Cases(string[] args, string? error, PresentMode present, int warmup, int frames, string? report, string[] engineArguments)
    {
        bool parsed = SampleOptions.TryParse(args, out SampleOptions? options, out string? message);

        if (error is not null)
        {
            Assert.False(parsed);
            Assert.Null(options);
            Assert.Equal(error, message);
            return;
        }

        Assert.True(parsed, message);
        Assert.Null(message);
        Assert.NotNull(options);
        Assert.Equal(present, options.PresentMode);
        Assert.Equal(engineArguments, options.EngineArguments);
        if (warmup < 0)
        {
            Assert.Null(options.Benchmark);
            return;
        }

        Assert.NotNull(options.Benchmark);
        Assert.Equal((warmup, frames, report), (options.Benchmark.Warmup, options.Benchmark.Frames, options.Benchmark.ReportPath));
    }

    [Fact]
    public void Parse_BenchmarkAndScene_KeepsSceneOptions()
    {
        Assert.True(SampleOptions.TryParse(["--sprites", "12", "--benchmark", "--seed", "3"], out SampleOptions? options, out _));

        Assert.Equal((12, 3), (options.Sprites, options.Seed));
    }

    [Theory]
    [InlineData(PresentMode.Fifo)]
    [InlineData(PresentMode.Mailbox)]
    [InlineData(PresentMode.Immediate)]
    public void CreateEngineOptions_ForwardsPresentMode(PresentMode mode)
    {
        SampleOptions options = new() { PresentMode = mode, EngineArguments = ["--frames", "60"] };

        EngineOptions engine = Program.CreateEngineOptions(options);

        // The game's options, with only the present mode changed.
        EngineOptions expected = SpriteStressGame.CreateEngineOptions(options);
        Assert.Equal(expected with { Graphics = expected.Graphics with { PresentMode = mode } }, engine);
        Assert.Equal(mode, engine.Graphics.PresentMode);
    }

    [Fact]
    public void BenchmarkOptions_Defaults()
    {
        BenchmarkOptions defaults = new();

        Assert.Equal((120, 1_000, (string?)null), (defaults.Warmup, defaults.Frames, defaults.ReportPath));
        Assert.Equal(PresentMode.Fifo, new SampleOptions().PresentMode);
        Assert.Null(new SampleOptions().Benchmark);
    }
}
