namespace SpriteStress.Benchmark;

/// <summary>
/// The benchmark mode's options (<c>--benchmark</c>, with <c>--warmup</c>, <c>--frames</c> and <c>--report</c>), as
/// <see cref="SampleOptions.TryParse"/> reads them (README, "Benchmark").
/// </summary>
/// <remarks>The record only holds the values; the parser checks them. Immutable; creating one allocates.</remarks>
internal sealed record BenchmarkOptions
{
    /// <summary>The frames run before the measured ones without <c>--warmup</c>.</summary>
    public const int DefaultWarmup = 120;

    /// <summary>The measured frames without <c>--frames</c>.</summary>
    public const int DefaultFrames = 1_000;

    /// <summary>The largest <see cref="Warmup"/> and <see cref="Frames"/>.</summary>
    public const int MaxFrames = 100_000;

    /// <summary>The frames of the game's run that aren't measured, before the measured ones: 0 to <see cref="MaxFrames"/>.</summary>
    public int Warmup { get; init; } = DefaultWarmup;

    /// <summary>The measured frames, right after the warm-up: 1 to <see cref="MaxFrames"/>.</summary>
    public int Frames { get; init; } = DefaultFrames;

    /// <summary>The fully qualified path the JSON report is written to, or <see langword="null"/> for no file.</summary>
    public string? ReportPath { get; init; }
}
