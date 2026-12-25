using System.IO;
using System.Linq;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Which failed loads <see cref="AssetStatistics.LoadsCompleted"/> counts (docs/design/assets.md section 3). The other counts are
/// in <see cref="DependencyModelTests"/> and <see cref="InFlightTests"/>, and what a lost device does to them in
/// <see cref="DatabaseDeviceTests"/>.
/// </summary>
public sealed class StatisticsTests
{
    // Asset 1 depends on asset 2, which no pack has, or whose loader fails. Asset 1 is never read, and counts when it has a
    // handle, because it was loading then.
    [Theory]
    [InlineData("missing", "Load", 1)]
    [InlineData("missing", "LoadNow", 0)]
    [InlineData("missing", "LoadNow of a queued asset", 1)]
    [InlineData("fails", "Load", 2)]
    [InlineData("fails", "LoadNow", 1)]
    [InlineData("fails", "LoadNow of a queued asset", 2)]
    public void LoadsCompleted_FailedDependency(string dependency, string call, int completed)
    {
        foreach (int workers in (int[])[0, 1])
        {
            using Logger logger = new(new LoggerOptions { Sinks = [] });
            TestLoader heroes = new("hero") { ResultToGive = new EngineError(ErrorKind.Io, "no disk") };
            PackEntry[] entries = dependency == "missing" ? [Entry(1, "hero", 2)] : [Entry(1, "hero", 2), Entry(2, "hero")];
            using AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
            using AssetDatabase database = AssetDatabase.Create(new() { Logger = logger, WorkerCount = workers }).Value;
            database.RegisterLoader(heroes);
            database.MountPack(pack).ThrowIfFailed();
            bool isQueued = call != "LoadNow";

            if (isQueued)
            {
                _ = database.Load<Hero>(Id(1)).Value;
            }

            if (call != "Load")
            {
                Assert.True(database.LoadNow<Hero>(Id(1)).IsFailure);
            }

            LoadGate.WaitUntil(() => database.Statistics.Loading == 0, database.ProcessCompletions);

            Assert.Equal((completed, isQueued), (database.Statistics.LoadsCompleted, database.Statistics.Failed > 0));
            Assert.Equal(dependency == "missing" ? [] : [Id(2)], heroes.Calls.Select(made => made.Id));

            // Once: neither another call nor another load of the failed asset counts it again.
            if (isQueued)
            {
                _ = database.Load<Hero>(Id(1)).Value;
            }

            database.ProcessCompletions();
            Assert.Equal(completed, database.Statistics.LoadsCompleted);
        }
    }

    // Asset 1 waits for asset 2, and only asset 2 is loaded at once. Both were loading before.
    [Fact]
    public void LoadsCompleted_FailingLoadNow_CountsWhatWaits()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write([Entry(1, "hero", 2), Entry(2, "hero")])), "game.bepack").Value;
        using AssetDatabase database = AssetDatabase.Create(new() { Logger = logger, WorkerCount = 1 }).Value;
        database.RegisterLoader(new TestLoader("hero") { ResultToGive = new EngineError(ErrorKind.Io, "no disk") });
        database.MountPack(pack).ThrowIfFailed();
        AssetHandle<Hero> waiting = database.Load<Hero>(Id(1)).Value;
        database.ProcessCompletions();

        Assert.True(database.LoadNow<Hero>(Id(2)).IsFailure);

        Assert.Equal((AssetState.Failed, 2), (database.GetState(waiting), database.Statistics.LoadsCompleted));
    }

    // Reading is allowed while the database calls a loader, on the owner thread.
    [Fact]
    public void Statistics_ReadByALoader()
    {
        using Logger logger = new(new LoggerOptions { Sinks = [] });
        using AssetPack pack = AssetPack.Open(new MemoryStream(PackWriter.Write([Entry(1, "hero")])), "game.bepack").Value;
        using AssetDatabase database = AssetDatabase.Create(new() { Logger = logger, WorkerCount = 0 }).Value;
        AssetStatistics seen = default;
        database.RegisterLoader(new TestLoader("hero") { OnCall = () => seen = database.Statistics });
        database.MountPack(pack).ThrowIfFailed();

        Assert.True(database.LoadNow<Hero>(Id(1)).IsSuccess);

        Assert.Equal((1, 1), (seen.Live, seen.Loading));
    }
}
