using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using BrutalEngine.Graphics;
using SpriteStress.Benchmark;

namespace SpriteStress;

/// <summary>
/// SpriteStress's own command-line options, taken out of the arguments before the rest go to the engine
/// (<see cref="EngineArguments"/>, which the Runtime host parses into its options).
/// </summary>
/// <remarks>
/// Each sample option may appear once and takes the next argument as its value, except the <c>--benchmark</c> flag.
/// <c>--frames</c> is the benchmark's only when <c>--benchmark</c> is among the arguments; otherwise it is left for the
/// engine, as its frame limit. Every other argument is left for the engine in its original order, and the engine
/// rejects what it doesn't know (exit code 64). The parser doesn't know which engine options take a value, so an engine
/// option's value that equals a sample option's name is taken as that sample option; no engine option accepts such a
/// value.
/// </remarks>
internal sealed record SampleOptions
{
    /// <summary>The number of sprites without <c>--sprites</c>.</summary>
    public const int DefaultSprites = 100_000;

    /// <summary>The seed without <c>--seed</c>.</summary>
    public const int DefaultSeed = 1;

    /// <summary>The sample options' usage text; the engine prints its own for engine options.</summary>
    public const string Usage =
        """
        SpriteStress options (each at most once; every other argument is an engine option):
          --sprites <n>         the number of sprites, 1 to 250000 (default 100000)
          --seed <n>            the scene's seed, 0 to 2147483647 (default 1): the same seed gives the same scene
          --present-mode <m>    how frames are presented: fifo, mailbox or immediate (default fifo)
          --benchmark           measure frames and print a report, with:
            --warmup <n>        the frames before the measured ones, 0 to 100000 (default 120)
            --frames <n>        the measured frames, 1 to 100000 (default 1000); without --benchmark,
                                the engine's frame limit
            --report <path>     also write the report as JSON to this fully qualified path
        """;

    /// <summary>The number of sprites, 1 to <see cref="SceneSpawner.MaxSprites"/>.</summary>
    public int Sprites { get; init; } = DefaultSprites;

    /// <summary>The seed the scene is spawned from.</summary>
    public int Seed { get; init; } = DefaultSeed;

    /// <summary>How the swapchain presents (<c>--present-mode</c>). Default <see cref="PresentMode.Fifo"/>.</summary>
    public PresentMode PresentMode { get; init; } = PresentMode.Fifo;

    /// <summary>The benchmark's options with <c>--benchmark</c>; otherwise <see langword="null"/>.</summary>
    public BenchmarkOptions? Benchmark { get; init; }

    /// <summary>The arguments for the engine.</summary>
    public IReadOnlyList<string> EngineArguments { get; init; } = [];

    /// <summary>Takes the sample options out of <paramref name="args"/>.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="options">The options, when this returns true.</param>
    /// <param name="error">One line naming the problem, when this returns false.</param>
    /// <returns>
    /// False for a repeated sample option; a missing value; a number that isn't a whole number in the option's range
    /// (digits only: no sign, spaces or separators); a present mode other than <c>fifo</c>, <c>mailbox</c> or
    /// <c>immediate</c> (exact, lower case); a report path that isn't fully qualified; or <c>--warmup</c> or
    /// <c>--report</c> without <c>--benchmark</c>. Repeats and bad values are checked in argument order and the first one
    /// is reported; only when there is none, the first <c>--warmup</c> or <c>--report</c> without <c>--benchmark</c> is.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static bool TryParse(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out SampleOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        options = null;
        bool benchmark = false;
        for (int i = 0; i < args.Count; i++)
        {
            benchmark |= args[i] == "--benchmark";
        }

        HashSet<string> seen = [];
        Dictionary<string, int> numbers = [];
        PresentMode present = PresentMode.Fifo;
        string? report = null;
        string? orphan = null;
        List<string> engine = new(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            string name = args[i];
            bool sample = name is "--sprites" or "--seed" or "--present-mode" or "--benchmark" or "--warmup" or "--report";
            if (!sample && !(benchmark && name == "--frames"))
            {
                engine.Add(name);
                continue;
            }

            if (!seen.Add(name))
            {
                error = $"Option '{name}' appears more than once.";
                return false;
            }

            if (name == "--benchmark")
            {
                continue;
            }

            orphan ??= name is "--warmup" or "--report" ? name : null;

            string? text = i + 1 < args.Count ? args[++i] : null;
            string? needs;
            if (name == "--present-mode")
            {
                needs = TryPresentMode(text, ref present) ? null : "fifo, mailbox or immediate";
            }
            else if (name == "--report")
            {
                report = text;
                needs = text is not null && Path.IsPathFullyQualified(text) ? null : "a fully qualified path";
            }
            else
            {
                needs = TryNumber(name, text, numbers);
            }

            if (needs is not null)
            {
                error = $"Option '{name}' needs {needs}" + (text is null ? "." : $", not '{text}'.");
                return false;
            }
        }

        if (!benchmark && orphan is not null)
        {
            error = $"Option '{orphan}' needs '--benchmark'.";
            return false;
        }

        options = new SampleOptions
        {
            Sprites = numbers.GetValueOrDefault("--sprites", DefaultSprites),
            Seed = numbers.GetValueOrDefault("--seed", DefaultSeed),
            PresentMode = present,
            Benchmark = benchmark
                ? new BenchmarkOptions
                {
                    Warmup = numbers.GetValueOrDefault("--warmup", BenchmarkOptions.DefaultWarmup),
                    Frames = numbers.GetValueOrDefault("--frames", BenchmarkOptions.DefaultFrames),
                    ReportPath = report,
                }
                : null,
            EngineArguments = engine.AsReadOnly(),
        };
        error = null;
        return true;
    }

    // Reads a number option's value into numbers; returns what the option needs when the value is missing or out of range.
    private static string? TryNumber(string name, string? text, Dictionary<string, int> numbers)
    {
        (int min, int max) = name switch
        {
            "--sprites" => (1, SceneSpawner.MaxSprites),
            "--seed" => (0, int.MaxValue),
            "--warmup" => (0, BenchmarkOptions.MaxFrames),
            _ => (1, BenchmarkOptions.MaxFrames),
        };
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
        {
            return string.Create(CultureInfo.InvariantCulture, $"a whole number from {min} to {max}");
        }

        numbers[name] = value;
        return null;
    }

    // Exact lower-case names only; FifoRelaxed isn't offered. The mode is left as it was for any other text.
    private static bool TryPresentMode(string? text, ref PresentMode mode)
    {
        PresentMode? parsed = text switch
        {
            "fifo" => PresentMode.Fifo,
            "mailbox" => PresentMode.Mailbox,
            "immediate" => PresentMode.Immediate,
            _ => null,
        };
        mode = parsed ?? mode;
        return parsed is not null;
    }
}
