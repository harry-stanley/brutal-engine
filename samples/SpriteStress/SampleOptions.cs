using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace SpriteStress;

/// <summary>
/// SpriteStress's own command-line options, taken out of the arguments before the rest go to the engine
/// (<see cref="EngineArguments"/>, which the Runtime host parses into its options).
/// </summary>
/// <remarks>
/// Each sample option may appear once and takes the next argument as its value. Every other argument is left for the
/// engine in its original order, and the engine rejects what it doesn't know (exit code 64). The parser doesn't know
/// which engine options take a value, so an engine option's value that equals a sample option's name is taken as that
/// sample option; no engine option accepts such a value.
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
          --sprites <n>    the number of sprites, 1 to 250000 (default 100000)
          --seed <n>       the scene's seed, 0 to 2147483647 (default 1): the same seed gives the same scene
        """;

    /// <summary>The number of sprites, 1 to <see cref="SceneSpawner.MaxSprites"/>.</summary>
    public int Sprites { get; init; } = DefaultSprites;

    /// <summary>The seed the scene is spawned from.</summary>
    public int Seed { get; init; } = DefaultSeed;

    /// <summary>The arguments for the engine.</summary>
    public IReadOnlyList<string> EngineArguments { get; init; } = [];

    /// <summary>Takes the sample options out of <paramref name="args"/>.</summary>
    /// <param name="args">The process's arguments.</param>
    /// <param name="options">The options, when this returns true.</param>
    /// <param name="error">One line naming the problem, when this returns false.</param>
    /// <returns>
    /// False for a repeated sample option, or a missing value or one that isn't a whole number in the option's range
    /// (digits only: no sign, spaces or separators).
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="args"/> is null.</exception>
    public static bool TryParse(
        IReadOnlyList<string> args,
        [NotNullWhen(true)] out SampleOptions? options,
        [NotNullWhen(false)] out string? error)
    {
        ArgumentNullException.ThrowIfNull(args);
        options = null;
        int? sprites = null;
        int? seed = null;
        List<string> engine = new(args.Count);
        for (int i = 0; i < args.Count; i++)
        {
            string argument = args[i];
            if (argument is not ("--sprites" or "--seed"))
            {
                engine.Add(argument);
                continue;
            }

            bool isSprites = argument == "--sprites";
            if ((isSprites ? sprites : seed) is not null)
            {
                error = $"Option '{argument}' appears more than once.";
                return false;
            }

            (int min, int max, string range) = isSprites ? (1, SceneSpawner.MaxSprites, "1 to 250000") : (0, int.MaxValue, "0 to 2147483647");
            string? text = i + 1 < args.Count ? args[++i] : null;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < min || value > max)
            {
                error = $"Option '{argument}' needs a whole number from {range}" + (text is null ? "." : $", not '{text}'.");
                return false;
            }

            if (isSprites)
            {
                sprites = value;
            }
            else
            {
                seed = value;
            }
        }

        options = new SampleOptions { Sprites = sprites ?? DefaultSprites, Seed = seed ?? DefaultSeed, EngineArguments = engine.AsReadOnly() };
        error = null;
        return true;
    }
}
