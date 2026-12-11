using System;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>The sample's own options besides <c>--sprites</c> (<see cref="SceneSpawnerTests"/>): the seed, and what is left for the engine.</summary>
public sealed class SampleOptionsTests
{
    // Arguments, then the expected error (null: accepted), sprites, seed and the engine's share.
    public static TheoryData<string[], string?, int, int, string[]> Cases => new()
    {
        { [], null, 100_000, 1, [] },
        { ["--seed", "0"], null, 100_000, 0, [] },
        { ["--seed", "2147483647"], null, 100_000, int.MaxValue, [] },
        { ["--seed", "77", "--sprites", "12"], null, 12, 77, [] },

        // Everything else is the engine's, in order, including options it rejects.
        { ["--no-graphics", "--sprites", "9", "--frames", "300", "--seed", "4", "--bogus"], null, 9, 4, ["--no-graphics", "--frames", "300", "--bogus"] },
        { ["--frames", "--seed", "3"], null, 100_000, 3, ["--frames"] },

        // Bad values and repeats.
        { ["--seed"], "Option '--seed' needs a whole number from 0 to 2147483647.", 0, 0, [] },
        { ["--seed", "-1"], "Option '--seed' needs a whole number from 0 to 2147483647, not '-1'.", 0, 0, [] },
        { ["--seed", "2147483648"], "Option '--seed' needs a whole number from 0 to 2147483647, not '2147483648'.", 0, 0, [] },
        { ["--seed", "x"], "Option '--seed' needs a whole number from 0 to 2147483647, not 'x'.", 0, 0, [] },
        { ["--sprites", "--seed", "3"], "Option '--sprites' needs a whole number from 1 to 250000, not '--seed'.", 0, 0, [] },
        { ["--seed", "1", "--frames", "9", "--seed", "1"], "Option '--seed' appears more than once.", 0, 0, [] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Parse_Cases(string[] args, string? error, int sprites, int seed, string[] engineArguments)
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
        Assert.Equal((sprites, seed), (options.Sprites, options.Seed));
        Assert.Equal(engineArguments, options.EngineArguments);
    }

    [Fact]
    public void Parse_NullArguments_Throws()
    {
        Assert.Throws<ArgumentNullException>("args", () => SampleOptions.TryParse(null!, out _, out _));
    }
}
