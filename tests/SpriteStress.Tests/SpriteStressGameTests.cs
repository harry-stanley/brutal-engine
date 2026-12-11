using System;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>The game: what it hands the host, and the scene it builds from its options and the window's content size.</summary>
public sealed class SpriteStressGameTests
{
    [Fact]
    public void CreateEngineOptions_NamesAndEngineArguments()
    {
        SampleOptions options = new() { EngineArguments = ["--frames", "60", "--no-graphics"] };

        EngineOptions engine = SpriteStressGame.CreateEngineOptions(options);

        Assert.Equal(("BrutalEngine", "SpriteStress"), (engine.Organization, engine.Application));
        Assert.Equal(["--frames", "60", "--no-graphics"], engine.CommandLine);
    }

    [Fact]
    public void Initialize_SpawnsFromOptionsInContentSizeBounds()
    {
        // Every option at a non-default value, and a window smaller than the default one.
        using HeadlessHost host = SceneRuns.Host(size: new WindowSize(320, 200));
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 37, Seed = 5 }));

        HostRunResult result = host.Run(game, 2);

        // The scene is exactly what the spawner makes from those values and that size.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        SceneSnapshot expected = SceneSpawnerTests.SpawnInNewWorld(37, 5, new SceneBounds(320f, 200f));
        Assert.Equal(expected.Bytes, game.Initial!.Bytes);
        Assert.Equal(37, game.Final!.EntityCount);
    }

    [Fact]
    public void Initialize_DefaultContentSize_UsesItAsBounds()
    {
        using HeadlessHost host = SceneRuns.Host();
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 500, Seed = 5 }));

        HostRunResult result = host.Run(game, 2);

        Assert.Equal(HostExitCode.Success, result.ExitCode);
        SceneSnapshot expected = SceneSpawnerTests.SpawnInNewWorld(500, 5, new SceneBounds(1280f, 720f));
        Assert.Equal(expected.Bytes, game.Initial!.Bytes);
    }

    [Fact]
    public void Initialize_NullContext_Throws()
    {
        SpriteStressGame game = new(new SampleOptions());

        Assert.Throws<ArgumentNullException>("context", () => game.Initialize(null!));
    }
}
