using System;
using BrutalEngine.Graphics;
using BrutalEngine.Platform;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using SpriteStress.Benchmark;
using SpriteStress.Systems;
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
    public void BenchmarkMode_RequestsTimestamps()
    {
        SampleOptions options = new() { Benchmark = new BenchmarkOptions() };

        EngineOptions engine = SpriteStressGame.CreateEngineOptions(options);

        // Only the optional features differ from the engine's defaults.
        Assert.Equal(new GraphicsSettings { OptionalFeatures = GraphicsFeatures.TimestampQueries }, engine.Graphics);
    }

    [Fact]
    public void PlainRun_RequestsNoFeatures()
    {
        EngineOptions engine = SpriteStressGame.CreateEngineOptions(new SampleOptions());

        Assert.Equal(new GraphicsSettings(), engine.Graphics);
        Assert.Equal(GraphicsFeatures.None, engine.Graphics.OptionalFeatures);
    }

    [Fact]
    public void Initialize_SpawnsFromOptionsInContentSizeBounds()
    {
        // Every option at a non-default value, and a window smaller than the default one.
        using HeadlessHost host = SceneRuns.Host(size: new WindowSize(320, 200));
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 37, Seed = 5 }));

        HostRunResult result = host.Run(game, 600);

        // The scene is exactly what the spawner makes from those values and that size.
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        SceneSnapshot expected = SceneSpawnerTests.SpawnInNewWorld(37, 5, new SceneBounds(320f, 200f));
        Assert.Equal(expected.Bytes, game.Initial!.Bytes);
        Assert.Equal(37, game.Final!.EntityCount);

        // MoveSprites got the same bounds: after 10 s at 40 units/s or more, every sprite is still inside them.
        Assert.Equal(599, game.FixedSteps);
        foreach (Sprite sprite in game.Final.Sprites)
        {
            Assert.InRange(sprite.Local.Position.X, 0f, 320f);
            Assert.InRange(sprite.Local.Position.Y, 0f, 200f);
        }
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
        Assert.Equal([MoveSprites.SystemName], game.FixedUpdateSystems);
    }

    [Fact]
    public void Initialize_NullContext_Throws()
    {
        SpriteStressGame game = new(new SampleOptions());

        Assert.Throws<ArgumentNullException>("context", () => game.Initialize(null!));
    }
}
