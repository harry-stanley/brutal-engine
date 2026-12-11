using System.Reflection;
using BrutalEngine.Runtime;
using BrutalEngine.TestUtilities;
using BrutalEngine.World;
using SpriteStress.Components;
using SpriteStress.Systems;
using Xunit;

namespace SpriteStress.Tests;

/// <summary>
/// The sample's components and system run on the World generator's code: the generated component descriptions and
/// system implementation are present, and a run registers and runs them. (Reflection here is the test's, not the sample's.)
/// </summary>
public sealed class SpriteStressGeneratedTests
{
    [Fact]
    public void GeneratedRegistrationUsed()
    {
        // The component generator's descriptions: the stable id is FNV-1a over the full name, computed at compile time.
        Assert.Equal(Expected("SpriteStress.Components.Velocity2D"), InfoOf<Velocity2D>());
        Assert.Equal(Expected("SpriteStress.Components.SpriteTint"), InfoOf<SpriteTint>());

        // The system generator's implementation: ISystem, with the query field it emits.
        Assert.True(typeof(ISystem).IsAssignableFrom(typeof(MoveSprites)));
        FieldInfo? query = typeof(MoveSprites).GetField("_query", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.Equal(typeof(Query), query?.FieldType);

        // A run registers the components under those ids and runs the system in FixedUpdate.
        using HeadlessHost host = SceneRuns.Host();
        ProbedGame game = new(new SpriteStressGame(new SampleOptions { Sprites = 10 }));
        HostRunResult result = host.Run(game, 3);
        Assert.Equal(HostExitCode.Success, result.ExitCode);
        Assert.Equal([true, true], game.Registered);
        Assert.Equal([MoveSprites.SystemName], game.FixedUpdateSystems);
        Assert.NotEqual(game.Initial!.Bytes, game.Final!.Bytes);
    }

    private static ComponentInfo InfoOf<T>()
        where T : unmanaged, IComponent => T.Info;

    private static ComponentInfo Expected(string fullName) => new()
    {
        StableId = StableComponentId.FromFullName(fullName),
        SchemaVersion = 1,
        FullName = fullName,
        IsTag = false,
    };
}
