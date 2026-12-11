using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace HelloWindow;

/// <summary>
/// HelloWindow's own command-line options, taken out of the arguments before the rest go to the engine
/// (<see cref="EngineArguments"/>, which the Runtime host parses into its options).
/// </summary>
/// <remarks>
/// Each sample option may appear once. Every other argument is left for the engine in its original order, and the engine
/// rejects what it doesn't know (exit code 64). The parser doesn't know which engine options take a value, so:
/// <list type="bullet">
/// <item>An engine option's value that equals a sample option's name is taken as that sample option.</item>
/// <item>The <c>--require-cpu</c> and <c>--exercise-resize</c> checks look for <c>--gpu</c> and <c>--frames</c> anywhere in
/// the engine's share, so an engine option's value equal to either (<c>--user-data --gpu</c>) counts as that option.</item>
/// </list>
/// No engine option accepts such a value, so the engine rejects those runs anyway (exit code 64), and
/// <see cref="ResizeExerciser"/> checks the frame limit again when it starts: neither misreading can make a run pass.
/// </remarks>
internal sealed record SampleOptions
{
    /// <summary>The sample options' usage text; the engine prints its own for engine options.</summary>
    public const string Usage =
        """
        HelloWindow options (each at most once; every other argument is an engine option):
          --exercise-resize          shrink the window at a third of the scene's frames and restore it at two thirds;
                                     needs --frames
          --require-cpu              use only a CPU (software) device, such as lavapipe: the engine's --gpu type:cpu
          --require-driver <name>    exit with code 3, before the splash, unless the device's driver has this name (any
                                     case), e.g. MesaLlvmpipe
        """;

    /// <summary>Whether the resize exerciser runs (<see cref="ResizeExerciser"/>).</summary>
    public bool ExerciseResize { get; init; }

    /// <summary>The driver name the graphics device must report, or null for any.</summary>
    public string? RequireDriver { get; init; }

    /// <summary>The arguments for the engine, <c>--require-cpu</c> already turned into <c>--gpu type:cpu</c>.</summary>
    public IReadOnlyList<string> EngineArguments { get; init; } = [];

    /// <summary>Takes the sample options out of <paramref name="args"/>.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="options">The options, when this returns true.</param>
    /// <param name="error">One line naming the problem, when this returns false.</param>
    /// <returns>False for a repeated sample option, a missing or empty driver name, <c>--require-cpu</c> with
    /// <c>--gpu</c>, or <c>--exercise-resize</c> without <c>--frames</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static bool TryParse(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out SampleOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        options = null;
        bool resize = false;
        bool cpu = false;
        string? driver = null;
        List<string> engine = new(args.Count + 1);
        for (int i = 0; i < args.Count; i++)
        {
            string argument = args[i];
            bool repeated = argument switch
            {
                "--exercise-resize" => resize,
                "--require-cpu" => cpu,
                "--require-driver" => driver is not null,
                _ => false,
            };
            if (repeated)
            {
                error = $"Option '{argument}' appears more than once.";
                return false;
            }

            switch (argument)
            {
                case "--exercise-resize":
                    resize = true;
                    break;
                case "--require-cpu":
                    cpu = true;
                    engine.Add("--gpu");
                    engine.Add("type:cpu");
                    break;
                case "--require-driver" when i + 1 == args.Count || args[i + 1].Length == 0:
                    error = "Option '--require-driver' needs a driver name, such as MesaLlvmpipe.";
                    return false;
                case "--require-driver":
                    driver = args[++i];
                    break;
                default:
                    engine.Add(argument);
                    break;
            }
        }

        if (cpu && engine.IndexOf("--gpu") != engine.LastIndexOf("--gpu"))
        {
            error = "Option '--require-cpu' can't be combined with '--gpu': both choose the device.";
            return false;
        }

        if (resize && !engine.Contains("--frames"))
        {
            error = "Option '--exercise-resize' needs --frames: it resizes at a third and at two thirds of the scene.";
            return false;
        }

        options = new SampleOptions { ExerciseResize = resize, RequireDriver = driver, EngineArguments = engine.AsReadOnly() };
        error = null;
        return true;
    }
}
