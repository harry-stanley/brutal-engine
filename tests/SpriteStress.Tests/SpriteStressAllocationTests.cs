using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>The scene's steady frames allocate no managed memory, measured by the host (docs/design/runtime.md section 4).</summary>
public sealed class SpriteStressAllocationTests
{
    // The host's headless splash at the default BRUTAL logo duration: its first 120 presented frames (runtime note,
    // section 5, "Timing and skipping"). Runs without graphics have no splash.
    private const int SplashFrames = 120;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SteadyFrames_DoNotAllocate(bool graphics)
    {
        // Recording calls and plans allocates in the fake backend, so both are off.
        FakeGraphicsBackend? backend = graphics ? new(new FakeBackendScript { RecordCalls = false }) : null;
        using HeadlessHost host = SceneRuns.Host(backend);
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 10_000 }));

        HostRunResult result = host.Run(game, (graphics ? SplashFrames : 0) + 1_005);

        // At least 1,000 steady frames of the scene, each with a fixed step of the 10,000 sprites, and not one byte.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal(10_000, game.Final!.Sprites.Count);
        Assert.True(result.SteadyStateFrames >= 1_000, $"{result.SteadyStateFrames} steady-state frames");
        Assert.True(game.FixedSteps >= 1_000, $"{game.FixedSteps} fixed steps");
        Assert.Equal(0, result.SteadyStateAllocatedBytes);
    }
}
