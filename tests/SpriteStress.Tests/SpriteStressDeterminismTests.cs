using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>Two runs without graphics (the engine's <c>--no-graphics</c>) from the same seed end with the same bytes.</summary>
public sealed class SpriteStressDeterminismTests
{
    [Fact]
    public void SameSeed_ByteIdentical()
    {
        ProbedGame first = Run(seed: 7);
        ProbedGame second = Run(seed: 7);
        ProbedGame other = Run(seed: 8);

        // Each run is a new host, as a new process would be, and ran the same fixed steps: the headless host's clock
        // advances exactly one fixed step per frame wait, so 300 frames are 299 steps.
        Assert.Equal(299, first.FixedSteps);
        Assert.Equal(first.FixedSteps, second.FixedSteps);

        // The scene moved, and both runs of seed 7 ended with byte-identical entities and component data.
        Assert.NotEqual(first.Initial!.Bytes, first.Final!.Bytes);
        Assert.Equal(first.Final.Bytes, second.Final!.Bytes);

        // A different seed ends somewhere else, so the comparison above isn't vacuous.
        Assert.NotEqual(first.Final.Bytes, other.Final!.Bytes);
    }

    private static ProbedGame Run(int seed)
    {
        using HeadlessHost host = SceneRuns.Host();
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 2_000, Seed = seed }));

        HostRunResult result = host.Run(game, 300);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(300, result.FramesRun);
        return game;
    }
}
