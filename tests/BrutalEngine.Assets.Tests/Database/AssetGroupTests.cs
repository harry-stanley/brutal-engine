using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Load groups (docs/design/assets.md section 3, "Load groups"). What a database does with its groups when it's disposed is in
/// <see cref="AssetDatabaseTests"/>.
/// </summary>
public sealed class AssetGroupTests : IDisposable
{
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly AssetPack _pack;
    private readonly AssetDatabase _database;
    private readonly TestLoader _heroes = new("hero");

    // Assets 1 to 5 are heroes, and 5 depends on 2. No loader is registered for asset 6. Asset 7 is a BLOB.
    public AssetGroupTests()
    {
        PackEntry[] entries =
        [
            .. Enumerable.Range(1, 4).Select(number => Entry(number, "hero") with { Path = $"{number}" }),
            Entry(5, "hero", 2) with { Path = "5" },
            Entry(6, "lost"),
            Entry(7, "BLOB"),
        ];
        _pack = AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value;
        _database = InlineDatabase.Create(new() { Logger = _logger });
        _database.RegisterLoader(_heroes);
        _database.MountPack(_pack).ThrowIfFailed();
    }

    // Read by reflection, so a new member without a case in Call fails its row.
    public static TheoryData<string> Members()
    {
        TheoryData<string> rows = [];
        foreach (MethodInfo method in typeof(AssetGroup).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        {
            rows.Add(method.ToString()!);
        }

        return rows;
    }

    public void Dispose()
    {
        _database.Dispose();
        _pack.Dispose();
        _logger.Dispose();
    }

    [Fact]
    public void Counts_FollowTheAssets()
    {
        using AssetGroup group = _database.CreateGroup("level");
        Assert.Equal((0, 0, 0, true), Counts(group));

        _ = Load(group, 1);
        _ = Load(group, 2);
        Assert.Equal((2, 0, 0, false), Counts(group));
        _database.ProcessCompletions();
        Assert.Equal((2, 2, 0, true), Counts(group));

        // The third one fails.
        _heroes.ResultToGive = new EngineError(ErrorKind.Io, "no disk");
        AssetHandle<Hero> failing = Load(group, 3);
        Assert.Equal((3, 2, 0, false), Counts(group));
        _database.ProcessCompletions();
        Assert.Equal(AssetState.Failed, _database.GetState(failing));
        Assert.Equal((3, 2, 1, true), Counts(group));

        // Of an asset that is loaded when the group asks for it. Another group has counts of its own.
        using AssetGroup other = _database.CreateGroup("level");
        _ = Load(other, 1);
        Assert.Equal((1, 1, 0, true), Counts(other));
        Assert.Equal((3, 2, 1, true), Counts(group));
    }

    // By a loader that the database calls on the owner thread: while it loads the group's own assets, and while it loads and
    // releases another one.
    [Fact]
    public void Counts_InsideALoader()
    {
        using AssetGroup group = _database.CreateGroup("level");
        List<(int Count, int Loaded, int Failed, bool IsComplete)> seen = [];
        _heroes.OnCall = () => seen.Add(Counts(group));
        _ = Load(group, 1);
        _ = Load(group, 2);

        _database.ProcessCompletions();
        Assert.Equal([(2, 0, 0, false), (2, 1, 0, false)], seen);
        _database.Release(_database.LoadNow<Hero>(Id(3)).Value);
        _database.ProcessCompletions();

        Assert.Equal([(2, 2, 0, true), (2, 2, 0, true)], seen.Skip(2));
        _heroes.OnCall = null;
    }

    [Fact]
    public void SameId_OneReference()
    {
        using AssetGroup group = _database.CreateGroup("level");
        using AssetGroup other = _database.CreateGroup("music");
        AssetHandle<Hero>[] heroes = [Load(group, 1), Load(group, 2), Load(group, 3)];

        // The last one overtakes the others, as it does for a second load of the database.
        Assert.Equal(heroes[2], group.Load<Hero>(Id(3), AssetPriority.High).Value);
        Assert.Equal(heroes[0], Load(group, 1));
        Assert.Equal([1, 1, 1], heroes.Select(_database.GetReferenceCount));
        Assert.Equal(3, group.Count);
        _database.ProcessCompletions();
        Assert.Equal(["3", "1", "2"], _heroes.Calls.Select(call => call.Name));

        // The same once it is loaded. Another group has its own reference, and so has the game.
        Assert.Equal(heroes[1], Load(group, 2));
        Assert.Equal(heroes[1], Load(other, 2));
        Assert.Equal(heroes[1], Load(other, 2));
        Assert.Equal(heroes[1], _database.LoadNow<Hero>(Id(2)).Value);
        Assert.Equal([1, 3, 1], heroes.Select(_database.GetReferenceCount));
        Assert.Equal((3, 1), (group.Count, other.Count));
    }

    // Also for assets that the group doesn't have yet.
    [Fact]
    public void Load_PassesThePriorityOn()
    {
        using AssetGroup group = _database.CreateGroup("level");
        _ = group.Load<Hero>(Id(1), AssetPriority.Low).Value;
        _ = Load(group, 2);
        _ = group.Load<Hero>(Id(3), AssetPriority.High).Value;

        _database.ProcessCompletions();

        Assert.Equal(["3", "2", "1"], _heroes.Calls.Select(call => call.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dispose_GivesReferencesBack(bool isLoaded)
    {
        AssetGroup group = _database.CreateGroup("level");
        using AssetGroup other = _database.CreateGroup("music");

        // The order is that of the first loads.
        AssetHandle<Hero>[] heroes = [Load(group, 3), Load(group, 1), Load(group, 2), Load(group, 4)];
        _ = Load(group, 3);
        _ = Load(other, 1);
        if (isLoaded)
        {
            _database.ProcessCompletions();
        }

        group.Dispose();
        Assert.Equal([0, 1, 0, 0], heroes.Select(_database.GetReferenceCount));

        // They unload at the next safe point, in the order in which they were given back.
        Assert.Empty(_heroes.Released);
        group.Dispose();
        Assert.Equal([0, 1, 0, 0], heroes.Select(_database.GetReferenceCount));
        _database.ProcessCompletions();
        Assert.Equal(isLoaded ? ["4", "2", "3"] : [], _heroes.Released.Select(released => released.Asset.Name));
        Assert.Equal(isLoaded ? 4 : 1, _heroes.Calls.Count);
        Assert.Equal((1, 1, 0, true), Counts(other));
        Assert.Equal(1, _database.Statistics.Live);
    }

    // Each for an asset that the group doesn't have, and for one that it has. The refused load leaves the group and the
    // asset as they were, and the next one works.
    [Theory]
    [InlineData("unknown id", false, null, ErrorKind.NotFound)]
    [InlineData("no loader", false, null, ErrorKind.Unsupported)]
    [InlineData("another type", false, null, ErrorKind.InvalidData)]
    [InlineData("another type", true, null, ErrorKind.InvalidData)]
    [InlineData("a base type", false, null, ErrorKind.InvalidData)]
    [InlineData("a base type", true, null, ErrorKind.InvalidData)]
    [InlineData("undefined priority", false, typeof(ArgumentOutOfRangeException), null)]
    [InlineData("undefined priority", true, typeof(ArgumentOutOfRangeException), null)]
    [InlineData("most references", false, typeof(InvalidOperationException), null)]
    [InlineData("most references", true, typeof(InvalidOperationException), null)]
    public void FailedLoad_AddsNothing(string reason, bool isKnown, Type? thrown, ErrorKind? kind)
    {
        using AssetGroup group = _database.CreateGroup("level");
        _ = Load(group, 1);
        if (isKnown)
        {
            _ = Load(group, 2);
        }

        if (reason == "most references")
        {
            // The database counts before the group can tell that it needs no more.
            _ = _database.Load<Hero>(Id(2)).Value;
            RecordOf(2).References = int.MaxValue;
        }

        int count = group.Count;
        int references = _database.TryGetRecord(Id(2), out AssetRecord? before) ? before.References : -1;

        Result result = Result.Success;
        Exception? failure = Record.Exception(() => result = reason switch
        {
            "unknown id" => group.Load<Hero>(Id(99)).ToResult(),
            "no loader" => group.Load<Hero>(Id(6)).ToResult(),
            "another type" => group.Load<BytesAsset>(Id(2)).ToResult(),
            "a base type" => group.Load<object>(Id(2)).ToResult(),
            _ => group.Load<Hero>(Id(2), (AssetPriority)(reason == "undefined priority" ? 2 : 1)).ToResult(),
        });

        Assert.Equal(thrown, failure?.GetType());
        Assert.Equal(kind, result.TryGetError(out EngineError error) ? error.Kind : (ErrorKind?)null);
        Assert.Equal(count, group.Count);
        Assert.Equal(references, _database.TryGetRecord(Id(2), out AssetRecord? after) ? after.References : -1);
        _ = Load(group, 3);
        Assert.Equal(count + 1, group.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Disposed_Members(bool byTheDatabase)
    {
        AssetGroup group = _database.CreateGroup("level");
        _ = Load(group, 1);
        _database.ProcessCompletions();

        ((IDisposable)(byTheDatabase ? _database : group)).Dispose();

        // The group is what's disposed for its user, whoever did it. That comes before the arguments.
        ObjectDisposedException ended = Assert.Throws<ObjectDisposedException>(() => group.Load<Hero>(Id(2), (AssetPriority)9));
        Assert.Equal(typeof(AssetGroup).FullName, ended.ObjectName);
        ended = Assert.Throws<ObjectDisposedException>(() => group.Load(default(AssetRef<Hero>)));
        Assert.Equal(typeof(AssetGroup).FullName, ended.ObjectName);
        Assert.Equal((0, 0, 0, true), Counts(group));
        Assert.Equal("level", group.Name);
        Assert.Null(Record.Exception(group.Dispose));
        Assert.Equal(byTheDatabase ? 1 : 0, _heroes.Released.Count);
    }

    // The database's Dispose cancels the load that the worker has, and what the loader has registered with the token runs then.
    [Fact]
    public void DatabaseDispose_EndsTheGroupBeforeItCancels()
    {
        using LoadGate gate = new();
        using AssetDatabase database = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = 1 }).Value;
        AssetGroup group = database.CreateGroup("level");
        List<(int Count, string? Ended)> seen = [];
        database.RegisterLoader(new TestLoader("hero")
        {
            OnLoad = (in AssetLoadContext context) =>
            {
                _ = context.CancellationToken.Register(() =>
                {
                    seen.Add((group.Count, (Record.Exception(() => group.Load<Hero>(Id(2))) as ObjectDisposedException)?.ObjectName));
                    gate.Open();
                });
                gate.Hold();
                return null;
            },
        });
        database.MountPack(_pack).ThrowIfFailed();
        _ = Load(group, 1);
        database.ProcessCompletions();
        gate.WaitUntilHeld();

        database.Dispose();

        Assert.Equal([(0, typeof(AssetGroup).FullName)], seen);
    }

    // The game has released the group's reference to asset 2 itself. Each row has what else happened by then, and who holds
    // references after the group has loaded the asset again: the group alone, or one or two others too.
    [Theory]
    [InlineData("waits for its unload", true, 1, 0)]
    [InlineData("unloaded", false, 1, 0)]
    [InlineData("unloaded, and loaded by the game", false, 2, 1)]
    [InlineData("unloaded, and loaded twice by the game", false, 3, 2)]
    [InlineData("held by a dependant", true, 2, 1)]

    // The group can't see that its reference is gone. So the one that it gives back at the end is the game's.
    [InlineData("held by the game", true, 1, 0)]
    [InlineData("held by the game and a dependant", true, 2, 1)]
    public void HandleReleasedByHand_CountsAndLoad(string state, bool isSameHandle, int references, int left)
    {
        AssetGroup group = _database.CreateGroup("level");
        AssetHandle<Hero>[] heroes = [Load(group, 1), Load(group, 2), Load(group, 3)];
        if (state.Contains("dependant", StringComparison.Ordinal))
        {
            _ = _database.Load<Hero>(Id(5)).Value;
        }

        if (state.StartsWith("held by the game", StringComparison.Ordinal))
        {
            _ = _database.Load<Hero>(Id(2)).Value;
        }

        _database.ProcessCompletions();
        _database.Release(heroes[1]);
        if (state.StartsWith("unloaded", StringComparison.Ordinal))
        {
            _database.ProcessCompletions();
            for (int i = 1; i < references; i++)
            {
                _ = _database.LoadNow<Hero>(Id(2)).Value;
            }

            // Also when the database has another handle for the id by now.
            Assert.All<Func<object>>(
                [() => group.LoadedCount, () => group.FailedCount, () => group.IsComplete],
                count => Assert.Equal(heroes[1].Value, Assert.Throws<StaleHandleException>(count).Handle));
            Assert.Equal(3, group.Count);
        }
        else
        {
            Assert.Equal((3, 3, 0, true), Counts(group));
        }

        AssetHandle<Hero> again = Load(group, 2);

        Assert.Equal(isSameHandle, again == heroes[1]);
        Assert.Equal(references, _database.GetReferenceCount(again));
        Assert.Equal(3, group.Count);

        // It outlives the safe point, and another load of it is one of an asset that the group has.
        _database.ProcessCompletions();
        Assert.Equal((3, 3, 0, true), Counts(group));
        Assert.Equal(again, Load(group, 2));
        Assert.Equal(references, _database.GetReferenceCount(again));

        // Given back in the id's old place, between the other two.
        _heroes.Released.Clear();
        group.Dispose();
        Assert.Equal([0, left, 0], new[] { heroes[0], again, heroes[2] }.Select(_database.GetReferenceCount));
        _database.ProcessCompletions();
        Assert.Equal(left == 0 ? ["3", "2", "1"] : ["3", "1"], _heroes.Released.Select(released => released.Asset.Name));
    }

    // Asset 1 is loading again when the group comes to the stale handle of asset 2.
    [Fact]
    public void HandleReleasedByHand_IsCompleteLooksAtEveryAsset()
    {
        AssetGroup group = _database.CreateGroup("level");
        AssetHandle<Hero>[] heroes = [Load(group, 1), Load(group, 2)];
        _database.ProcessCompletions();
        Array.ForEach(heroes, _database.Release);
        _database.ProcessCompletions();

        Assert.Equal(AssetState.Loading, _database.GetState(Load(group, 1)));

        Assert.Equal(heroes[1].Value, Assert.Throws<StaleHandleException>(() => group.IsComplete).Handle);
        Assert.Throws<StaleHandleException>(group.Dispose);
    }

    // The game has released some of the handles of assets 1 to 4 itself, "x" for one that is unloaded since. The group gives
    // back the last one first, so the first exception is that of the highest number.
    [Theory]
    [InlineData("1", 1, false)]
    [InlineData("4", 4, false)]
    [InlineData("1x", 1, true)]
    [InlineData("4x", 4, true)]
    [InlineData("1x 4", 4, false)]
    [InlineData("1x 3x", 3, true)]
    public void HandleReleasedByHand_DisposeGivesBackTheOthers(string released, int first, bool isStale)
    {
        AssetGroup group = _database.CreateGroup("level");
        AssetHandle<Hero>[] heroes = [.. Enumerable.Range(1, 4).Select(number => Load(group, number))];
        _database.ProcessCompletions();
        string[] numbers = released.Split(' ');
        foreach (string number in numbers.Where(number => number.EndsWith('x')))
        {
            _database.Release(heroes[number[0] - '1']);
        }

        _database.ProcessCompletions();
        foreach (string number in numbers.Where(number => !number.EndsWith('x')))
        {
            _database.Release(heroes[number[0] - '1']);
        }

        Exception? thrown = Record.Exception(group.Dispose);

        if (isStale)
        {
            Assert.Equal(heroes[first - 1].Value, Assert.IsType<StaleHandleException>(thrown).Handle);
        }
        else
        {
            Assert.StartsWith($"Asset {Id(first)} has no references left", Assert.IsType<InvalidOperationException>(thrown).Message, StringComparison.Ordinal);
        }

        // The group has ended all the same, and no asset has a reference.
        Assert.Equal((0, 0, 0, true), Counts(group));
        Assert.Equal(0, _database.GroupCount);
        Assert.Null(Record.Exception(group.Dispose));
        _database.ProcessCompletions();
        Assert.Equal(default, _database.Statistics with { LoadsCompleted = 0 });
        Assert.Equal(4, _heroes.Released.Count);
    }

    // Asset 5 still uses asset 2, and its reference isn't taken for the group's.
    [Fact]
    public void HandleReleasedByHand_DisposeLeavesTheDependantsReference()
    {
        AssetGroup group = _database.CreateGroup("level");
        AssetHandle<Hero> hero = Load(group, 2);
        _ = _database.Load<Hero>(Id(5)).Value;
        _database.ProcessCompletions();
        _database.Release(hero);

        InvalidOperationException thrown = Assert.Throws<InvalidOperationException>(group.Dispose);

        Assert.StartsWith($"Asset {Id(2)} has only the references of assets that depend on it left", thrown.Message, StringComparison.Ordinal);
        Assert.Equal(1, _database.GetReferenceCount(hero));
        Assert.Equal(0, _database.GroupCount);
    }

    // Another group has asset 1 too, so the first one can't tell that its own reference is gone, and gives back the other's.
    [Fact]
    public void HandleReleasedByHand_DisposeGivesBackSomebodyElses()
    {
        AssetGroup group = _database.CreateGroup("level");
        using AssetGroup other = _database.CreateGroup("music");
        AssetHandle<Hero> hero = Load(group, 1);
        _ = Load(other, 1);
        _database.ProcessCompletions();
        _database.Release(hero);

        group.Dispose();

        Assert.Equal(0, _database.GetReferenceCount(hero));
        _database.ProcessCompletions();
        Assert.Equal(hero.Value, Assert.Throws<StaleHandleException>(() => other.LoadedCount).Handle);

        // A load through it repairs the other group.
        _ = Load(other, 1);
        Assert.Equal((1, 0, 0, false), Counts(other));
    }

    [Fact]
    public void DisposedGroups_AreForgotten()
    {
        AssetGroup[] groups = [.. Enumerable.Range(0, 1_000).Select(number => _database.CreateGroup($"level {number}"))];
        _ = Load(groups[500], 1);
        Assert.Equal(1_000, _database.GroupCount);

        // From the middle, the end and the start.
        foreach (AssetGroup group in groups.Where((_, index) => index % 2 == 1).Reverse().Concat(groups.Where((_, index) => index % 2 == 0 && index != 500)))
        {
            group.Dispose();
        }

        Assert.Equal(1, _database.GroupCount);
        Assert.Equal((1, 0, 0, false), Counts(groups[500]));
        groups[500].Dispose();
        Assert.Equal(0, _database.GroupCount);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public void CreateGroup_NameRange(int? length, bool isValid)
    {
        string? name = length is int count ? new string('x', count) : null;
        AssetGroup? group = null;

        Exception? refused = Record.Exception(() => group = _database.CreateGroup(name!));

        Assert.Equal(isValid, refused is null);
        Assert.Equal(isValid ? 1 : 0, _database.GroupCount);
        if (isValid)
        {
            // Two groups can have the same name.
            using AssetGroup other = _database.CreateGroup(name!);
            Assert.Equal((name, name), (group!.Name, other.Name));
            return;
        }

        ArgumentException argument = Assert.IsAssignableFrom<ArgumentException>(refused);
        Assert.Equal("name", argument.ParamName);
        Assert.Equal(length is null, argument is ArgumentNullException);
        if (length is not null)
        {
            Assert.StartsWith($"An asset group's name has 1 to 64 characters, but this one has {length}.", argument.Message, StringComparison.Ordinal);
        }
    }

    // On another thread, and by a loader that the database is calling, each with a group that is in use and one that has
    // ended. The arguments are wrong as well, and the other mistakes are reported before them: the thread first, then the end
    // of the group, then the loader.
    [Theory]
    [MemberData(nameof(Members))]
    public void WrongThreadOrInsideALoader_Throws(string member)
    {
        using AssetGroup group = _database.CreateGroup("level");
        AssetGroup ended = _database.CreateGroup("ended");
        ended.Dispose();
        _ = Load(group, 1);
        _database.ProcessCompletions();
        bool changes = member.Contains("Load[T]", StringComparison.Ordinal) || member == "Void Dispose()";
        List<Exception?> elsewhere = [];
        List<Exception?> inside = [];
        _heroes.OnCall = () =>
        {
            Thread helper = new(() => elsewhere.AddRange([Record.Exception(() => Call(group, member, false)), Record.Exception(() => Call(ended, member, false))]));
            helper.Start();
            Assert.True(helper.Join(TimeSpan.FromSeconds(30)));
            inside.AddRange([Record.Exception(() => Call(group, member, false)), Record.Exception(() => Call(ended, member, false))]);
        };

        _ = _database.LoadNow<Hero>(Id(2)).Value;

        string api = "AssetGroup." + member.Split('(')[0].Split(' ')[^1].Split('[')[0].Replace("get_", null, StringComparison.Ordinal);
        Assert.Equal([api, api], elsewhere.Select(thrown => Assert.IsType<WrongThreadException>(thrown).ApiName));
        Assert.Equal(
            changes ? $"{api} was called by a loader, but a loader can't change the asset database that is calling it." : null,
            changes ? Assert.IsType<InvalidOperationException>(inside[0]).Message : inside[0]?.Message);
        Assert.Equal(api == "AssetGroup.Load" ? typeof(ObjectDisposedException) : null, inside[1]?.GetType());

        // Nothing has changed, and the member works once the load is over.
        _heroes.OnCall = null;
        Assert.Equal((1, 1, 0, true), Counts(group));
        Assert.Equal(1, RecordOf(1).References);
        Call(group, member, true);
    }

    [Fact]
    public void Counts_DoNotAllocate()
    {
        // Past the first room of the group's lists.
        const int Assets = 200;
        using AssetPack pack = AssetPack.Open(
            new MemoryStream(PackWriter.Write([.. Enumerable.Range(1_000, Assets).Select(number => Entry(number, "hero"))])), "many.bepack").Value;
        _database.MountPack(pack).ThrowIfFailed();
        AssetGroup group = _database.CreateGroup("level");
        for (int number = 0; number < Assets; number++)
        {
            _ = Load(group, 1_000 + number);
            Assert.Equal(number + 1, group.Count);
        }

        _database.ProcessCompletions();
        long loaded = 0;

        // The first reads count too, and so does the Dispose.
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            loaded += group.IsComplete ? group.LoadedCount + group.FailedCount + group.Count - group.Name.Length : 0;
        }

        long read = GC.GetAllocatedBytesForCurrentThread();
        group.Dispose();
        long disposed = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal((0, 0), (read - start, disposed - read));
        Assert.Equal(1_000 * ((2 * Assets) - 5), loaded);
        _database.ProcessCompletions();
        Assert.Equal(Assets, _heroes.Released.Count);
        _database.UnmountPack(pack);
    }

    // Calls a member of Members on a group that has asset 1 loaded, with arguments that it takes or, for a load, refuses.
    private static void Call(AssetGroup group, string member, bool valid)
    {
        switch (member)
        {
            case "System.String get_Name()":
                Assert.Contains(group.Name, (string[])["level", "ended"]);
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] Load[T](BrutalEngine.Assets.AssetId, BrutalEngine.Assets.AssetPriority)":
                group.Load<Hero>(Id(valid ? 1 : 99), (AssetPriority)(valid ? 1 : 9)).ToResult().ThrowIfFailed();
                break;
            case "BrutalEngine.Core.Result`1[BrutalEngine.Assets.AssetHandle`1[T]] Load[T](BrutalEngine.Assets.AssetRef`1[T], BrutalEngine.Assets.AssetPriority)":
                group.Load(new AssetRef<Hero>(valid ? Id(1) : default), (AssetPriority)(valid ? 1 : 9)).ToResult().ThrowIfFailed();
                break;
            case "Int32 get_Count()":
                int count = group.Count;
                Assert.Equal(group.Name == "level" ? 1 : 0, count);
                break;
            case "Int32 get_LoadedCount()":
                int loaded = group.LoadedCount;
                Assert.Equal(group.Name == "level" ? 1 : 0, loaded);
                break;
            case "Int32 get_FailedCount()":
                Assert.Equal(0, group.FailedCount);
                break;
            case "Boolean get_IsComplete()":
                Assert.True(group.IsComplete);
                break;
            case "Void Dispose()":
                group.Dispose();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(member), member, "Add a case for this member.");
        }
    }

    private static (int Count, int Loaded, int Failed, bool IsComplete) Counts(AssetGroup group) =>
        (group.Count, group.LoadedCount, group.FailedCount, group.IsComplete);

    private static AssetHandle<Hero> Load(AssetGroup group, int number) => group.Load<Hero>(Id(number)).Value;

    private AssetRecord RecordOf(int number)
    {
        Assert.True(_database.TryGetRecord(Id(number), out AssetRecord? record));
        return record;
    }
}
