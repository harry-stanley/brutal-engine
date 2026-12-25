using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using CsCheck;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Random dependency graphs and random calls, queued loads included, against a model written from the design note
/// (docs/design/assets.md section 3). The model shares no code with the engine.
/// </summary>
public sealed class DependencyModelTests
{
    // Assets 1 to 8 are in two packs, by turns. No pack has asset 9.
    private const int Assets = 8;

    // The calls of one step.
    private const int LoadNow = 0;
    private const int AddReference = 1;
    private const int Release = 2;
    private const int ProcessCompletions = 3;
    private const int ToggleFailure = 4;
    private const int LoadLow = 5;
    private const int LoadNormal = 6;
    private const int LoadHigh = 7;

    private const int WaitForWorkers = 8;
    private const int ReleaseAll = 9;
    private const int ChangeOfMind = 10;

    // What the row with workers also counts: a call that cancels, and a loader that has two calls for one asset at once.
    private const string Cancels = "ProcessCompletions that cancels";
    private const string TwoAtOnce = "two calls for one asset";

    private static readonly int[] _calls =
    [
        LoadNow, LoadNow, LoadLow, LoadNormal, LoadNormal, LoadHigh, AddReference, Release, Release, Release, Release, ProcessCompletions, ToggleFailure,
    ];

    // With workers, the game also asks for an asset and gives it up again once a worker has it, in several steps.
    private static readonly int[] _callsWithWorkers = [.. _calls, ChangeOfMind, ChangeOfMind];
    private static readonly int[] _changeOfMind = [LoadNormal, ProcessCompletions, WaitForWorkers, ReleaseAll, ProcessCompletions];

    // For each asset, what it depends on and whether its kind has a loader. An asset depends mostly on higher ones, so
    // that most graphs have no cycle, and seldom on the missing one.
    private static readonly Gen<Node[]> _graph = Gen
        .Select(Gen.Int[0, 11].Array[0, 3], Gen.Int[0, 19].Array[0, 1], Gen.Int[0, 14])
        .Array[Assets]
        .Select(assets => assets.Select((asset, i) => new Node(
            [.. asset.Item1.Select(step => i + 2 + (step % 4)).Where(number => number <= Assets)
                .Concat(asset.Item2.Select(number => number == 0 ? Assets + 1 : number)).Where(number => number is > 0 and <= Assets + 1 && number != i + 1)
                .Distinct().Order()],
            asset.Item3 > 0)).ToArray());

    [Fact]
    public void RandomGraphs_MatchModel()
    {
        Dictionary<string, int> reached = [];
        Gen.Select(_graph, Gen.Select(Gen.Int[0, _calls.Length - 1], Gen.Int[1, Assets]).Array[1, 80]).Sample(
            (graph, steps) =>
            {
                using Logger logger = new(new LoggerOptions { Sinks = [] });
                HashSet<int> failing = [];
                TestLoader loader = new("hero");
                loader.OnLoad = (in AssetLoadContext context) => failing.Contains(Number(context.Id.ToString())) ? new EngineError(ErrorKind.Io, "no disk") : null;
                using AssetPack odd = Open(graph, 1);
                using AssetPack even = Open(graph, 0);
                using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
                database.RegisterLoader(loader);
                database.MountPack(odd).ThrowIfFailed();
                database.MountPack(even).ThrowIfFailed();
                Model model = new(graph, failing);
                Dictionary<int, AssetHandle<Hero>> handles = [];

                foreach ((int call, int number) in steps)
                {
                    string outcome = Step(database, model, handles, _calls[call], number);
                    reached[outcome] = reached.GetValueOrDefault(outcome) + 1;
                    Compare(database, loader, model);
                }

                database.Dispose();
                model.Dispose();
                Assert.Equal(model.Releases, loader.Released.Select(released => $"{released.Reason} {Number(released.Asset.Name)}"));
            },
            iter: 1_000,
            threads: 1);

        // Every kind of outcome is reached, with the state that the asset had before. In three runs that were counted, the
        // rarest came up over 200 times each.
        string[] expected =
        [
            "got ", "got Loading", "got Loaded", "InvalidData", "NotFound", "Unsupported", "Io", "no Loading", "no Failed",
            "got , queued", "got Loading, queued", "got Loading, raised", "got Loaded, queued", "got Failed, queued", "Unsupported , queued",
            "added", "released Loading", "released Loaded", "released Failed", "refused", "not the game's",
            "dropped", "unloaded", "ran", "toggled",
        ];
        Assert.All(expected, outcome => Assert.True(reached.GetValueOrDefault(outcome) > 10, $"{outcome}: {reached.GetValueOrDefault(outcome)}"));
    }

    // After every call. The model counts from its own graph: each asset has a size that no others add up to, and assets 3 and 6
    // are read as streams.
    [Fact]
    public void Statistics_MatchModel()
    {
        AssetStatistics highest = default;
        Gen.Select(_graph, Gen.Select(Gen.Int[0, _calls.Length - 1], Gen.Int[1, Assets]).Array[1, 80]).Sample(
            (graph, steps) =>
            {
                int[] streams = [3, 6];
                HashSet<int> failing = [];
                LoadScript script = (in AssetLoadContext context) => failing.Contains(Number(context.Id.ToString())) ? new EngineError(ErrorKind.Io, "no disk") : null;
                using Logger logger = new(new LoggerOptions { Sinks = [] });
                using AssetPack odd = Open(graph, 1, streams);
                using AssetPack even = Open(graph, 0, streams);
                using AssetDatabase database = InlineDatabase.Create(new() { Logger = logger });
                database.RegisterLoader(new TestLoader("hero") { OnLoad = script });
                database.RegisterLoader(new TestLoader("flow") { OnLoad = script, TraitsToGive = new() { Content = AssetContentMode.Stream } });
                database.MountPack(odd).ThrowIfFailed();
                database.MountPack(even).ThrowIfFailed();
                Model model = new(graph, failing, streams);
                Dictionary<int, AssetHandle<Hero>> handles = [];

                foreach ((int call, int number) in steps)
                {
                    _ = Step(database, model, handles, _calls[call], number);
                    AssetStatistics now = database.Statistics;
                    Assert.Equal(model.Statistics, now);
                    highest = new()
                    {
                        Live = Math.Max(highest.Live, now.Live),
                        Loading = Math.Max(highest.Loading, now.Loading),
                        Failed = Math.Max(highest.Failed, now.Failed),
                        ResidentBytes = Math.Max(highest.ResidentBytes, now.ResidentBytes),
                    };
                }

                // The counts don't drift: nothing is left of them once the game has given everything back.
                foreach ((int number, Entry entry) in model.Entries)
                {
                    while (entry.Own > 0)
                    {
                        _ = Step(database, model, handles, Release, number);
                    }
                }

                _ = Step(database, model, handles, ProcessCompletions, 1);
                Assert.Equal(new AssetStatistics { LoadsCompleted = model.Completed }, database.Statistics);
            },
            iter: 1_000,
            threads: 1);

        // Each count is of several assets at once, the bytes of more than the largest one.
        Assert.True(highest is { Live: > 5, Loading: > 3, Failed: > 3, ResidentBytes: > 300 }, highest.ToString());
    }

    // What a call finds depends on how far the workers are, but what is left once everything is processed doesn't, so the
    // model without workers has the answers. Which loaders fail is fixed for each graph: a load that is on its way can end
    // after a change of that. Some assets take their loader many steps of the game, so that they can be released meanwhile. Of
    // these, the ones with an odd number stop when they are cancelled, and the others make an object anyway.
    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(8)]
    public void RandomGraphs_SameWithWorkers(int workers)
    {
        Dictionary<string, int> reached = [];
        Gen.Select(_graph, Gen.Int[0, 5].Array[Assets], Gen.Int[0, 2].Array[Assets], Gen.Bool, Gen.Select(Gen.Int[0, _callsWithWorkers.Length - 1], Gen.Int[1, Assets]).Array[1, 80]).Sample(
            (graph, chances, speeds, onOwner, steps) =>
            {
                HashSet<int> failing = [.. Enumerable.Range(1, Assets).Where(number => chances[number - 1] == 0)];
                List<(int Number, CancellationToken Token)> called = [];
                int[] running = new int[Assets + 1];
                int twice = 0;
                int slow = 0;
                int step = 0;

                // The assets that a call waits for, whose loaders can't take their time.
                bool[] awaited = new bool[Assets + 1];
                Array.Fill(awaited, workers == 0 || onOwner);
                using Logger logger = new(new LoggerOptions { Sinks = [] });
                TestLoader loader = new("hero")
                {
                    TraitsToGive = new() { Thread = onOwner ? AssetLoadThread.OwnerThread : AssetLoadThread.Worker },
                };
                loader.OnLoad = (in AssetLoadContext context) =>
                {
                    int number = Number(context.Id.ToString());
                    CancellationToken token = context.CancellationToken;
                    lock (called)
                    {
                        called.Add((number, token));
                    }

                    if (speeds[number - 1] == 0)
                    {
                        Interlocked.Add(ref twice, Interlocked.Increment(ref running[number]) - 1);
                        Interlocked.Increment(ref slow);
                        int start = Volatile.Read(ref step);
                        Assert.True(SpinWait.SpinUntil(
                            () => (number % 2 == 1 && token.IsCancellationRequested) || Volatile.Read(ref awaited[number]) || Volatile.Read(ref step) - start > 30,
                            TimeSpan.FromSeconds(60)));
                        Interlocked.Decrement(ref slow);
                        Interlocked.Decrement(ref running[number]);
                        if (number % 2 == 1)
                        {
                            token.ThrowIfCancellationRequested();
                        }
                    }

                    return failing.Contains(number) ? new EngineError(ErrorKind.Io, "no disk") : null;
                };
                using AssetPack odd = Open(graph, 1);
                using AssetPack even = Open(graph, 0);
                using AssetDatabase database = AssetDatabase.Create(new() { Logger = logger, WorkerCount = workers }).Value;
                database.RegisterLoader(loader);
                database.MountPack(odd).ThrowIfFailed();
                database.MountPack(even).ThrowIfFailed();
                Model model = new(graph, failing);
                Dictionary<int, (AssetHandle<Hero> Handle, int Calls)> stays = [];
                Dictionary<int, (AssetHandle<Hero> Handle, int Calls)> starts = [];
                Dictionary<int, (AssetHandle<Hero> Handle, AssetPriority Priority)> asked = [];

                foreach ((int call, int number) in steps.SelectMany(next => _callsWithWorkers[next.Item1] == ChangeOfMind
                    ? _changeOfMind.Select(call => (call, next.Item2)) : [(_callsWithWorkers[next.Item1], next.Item2)]))
                {
                    Volatile.Write(ref step, step + 1);
                    if (call == WaitForWorkers)
                    {
                        // Until each worker has a loader that takes its time, or there is nothing left to start.
                        LoadGate.WaitUntil(() => Volatile.Read(ref slow) == workers || Enumerable.Range(1, Assets).All(
                            other => !database.TryGetRecord(Id(other), out Internal.AssetRecord? record) || record.Load?.Stage != Internal.AssetLoadStage.Queued));
                        continue;
                    }

                    foreach (int needed in call == LoadNow ? Needed(graph, number) : call == ToggleFailure ? [.. Enumerable.Range(1, Assets)] : [])
                    {
                        Volatile.Write(ref awaited[needed], true);
                    }

                    if (call == ToggleFailure)
                    {
                        CompareSettled(database, loader, model, stays);
                        Array.Fill(awaited, workers == 0 || onOwner);
                        continue;
                    }

                    int[] before = CallsByAsset(called);
                    string outcome = StepWithWorkers(database, model, call, number, asked);
                    reached[outcome] = reached.GetValueOrDefault(outcome) + 1;
                    AssertCalledOnce(database, before, CallsByAsset(called), starts);
                    AssertRanks(database, call == ProcessCompletions ? asked : []);
                    Array.Fill(awaited, workers == 0 || onOwner);
                }

                Array.Fill(awaited, true);
                CompareSettled(database, loader, model, stays);
                reached[TwoAtOnce] = reached.GetValueOrDefault(TwoAtOnce) + twice;

                // What the workers have of these is released with the rest.
                foreach (int number in Enumerable.Range(1, Assets))
                {
                    _ = database.Load<Hero>(Id(number));
                }

                Array.Fill(awaited, workers == 0 || onOwner);
                database.ProcessCompletions();
                Array.ForEach([2, 4, 6, 8], number => Volatile.Write(ref awaited[number], true));
                database.Dispose();
                Assert.Equal(loader.Loaded.Count, loader.Released.Count);
                Assert.True(loader.Released.Select(released => released.Asset).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(loader.Loaded));
            },
            iter: 1_000,
            threads: 1);

        // Every kind of call is reached. In 18 runs that were counted, alone and beside busy loops, the rarest came up at least 21
        // times. Cancels and TwoAtOnce did over 200 and over 90 times.
        string[] expected =
        [
            "LoadNow of one on its way", "LoadNow of one that waits", "Release of one on its way", "Release of one that waits",
            "Raise of one on its way", "Raise of one that waits",
        ];
        Assert.All(expected, outcome => Assert.Equal(workers > 0, reached.GetValueOrDefault(outcome) > 0));
        Assert.Equal((workers > 0, workers > 1), (reached.GetValueOrDefault(Cancels) > 0, reached.GetValueOrDefault(TwoAtOnce) > 0));
    }

    // Makes the same call of both, and names what the database had of the asset. The game only uses its own references.
    private static string StepWithWorkers(
        AssetDatabase database, Model model, int call, int number, Dictionary<int, (AssetHandle<Hero> Handle, AssetPriority Priority)> asked)
    {
        _ = database.TryGetRecord(Id(number), out Internal.AssetRecord? record);
        string before = record?.Load is not null ? "one on its way" : record is { WaitsFor: > 0 } ? "one that waits" : "another";
        Entry? entry = model.Entries.GetValueOrDefault(number);
        switch (call)
        {
            case LoadNow:
                Assert.Equal(model.LoadNow(number) is null, database.LoadNow<Hero>(Id(number)).IsSuccess);
                return $"LoadNow of {before}";

            case LoadLow or LoadNormal or LoadHigh:
                var priority = (AssetPriority)(call - LoadNormal);
                bool isRaise = record is { IsLookedUp: true } && AssetPriority.High - priority < record.Rank.Priority;
                Result<AssetHandle<Hero>> loaded = database.Load<Hero>(Id(number), priority);
                Assert.Equal(model.Load(number, (int)priority) is null, loaded.IsSuccess);
                if (loaded.TryGetValue(out AssetHandle<Hero> handle)
                    && (!asked.TryGetValue(number, out (AssetHandle<Hero> Handle, AssetPriority Priority) highest) || highest.Handle != handle || highest.Priority < priority))
                {
                    asked[number] = (handle, priority);
                }

                return $"{(isRaise ? "Raise" : "Load")} of {before}";

            case ProcessCompletions:
                int cancelled = database.CancelledCount;
                database.ProcessCompletions();
                model.ProcessCompletions();
                return database.CancelledCount > cancelled ? Cancels : "ProcessCompletions";

            case AddReference when entry?.Own > 0:
                database.AddReference(new AssetHandle<Hero>(record!.Handle));
                entry.Own++;
                return $"AddReference of {before}";

            case Release or ReleaseAll when entry?.Own > 0:
                for (int left = call == Release ? 1 : entry.Own; left > 0; left--)
                {
                    database.Release(new AssetHandle<Hero>(record!.Handle));
                    entry.Own--;
                }

                model.WaitWithoutReference(number);
                if (entry.Own == 0)
                {
                    // A raise doesn't count for an asset without references.
                    asked.Remove(number);
                }

                return $"Release of {before}";

            default:
                return "nothing to use";
        }
    }

    // An asset and everything it depends on, directly or not.
    private static List<int> Needed(Node[] graph, int number)
    {
        List<int> needed = [number];
        for (int i = 0; i < needed.Count; i++)
        {
            needed.AddRange(graph[needed[i] - 1].Dependencies.Where(dependency => dependency <= Assets && !needed.Contains(dependency)));
        }

        return needed;
    }

    // How often the loader was called for each asset, without the calls for a load that is cancelled by now.
    private static int[] CallsByAsset(List<(int Number, CancellationToken Token)> called)
    {
        int[] calls = new int[Assets + 1];
        lock (called)
        {
            foreach ((int number, CancellationToken token) in called)
            {
                calls[number] += token.IsCancellationRequested ? 0 : 1;
            }
        }

        return calls;
    }

    // Since an asset came in, its loader was called at most once, also when that failed. Only for a single call of the
    // database: inside CompareSettled an asset can go and come back, and nothing tells the calls of the two stays apart.
    private static void AssertCalledOnce(
        AssetDatabase database, int[] before, int[] called, Dictionary<int, (AssetHandle<Hero> Handle, int Calls)> starts)
    {
        for (int number = 1; number <= Assets; number++)
        {
            if (!database.TryGetRecord(Id(number), out Internal.AssetRecord? record))
            {
                continue;
            }

            AssetHandle<Hero> handle = new(record.Handle);
            if (!starts.TryGetValue(number, out (AssetHandle<Hero> Handle, int Calls) start) || start.Handle != handle)
            {
                start = (handle, before[number]);
                starts[number] = start;
            }

            int calls = called[number] - start.Calls;
            Assert.True(calls <= 1, $"The loader of asset {number} was called {calls} times in one stay.");
        }
    }

    // The order of the loads can't be seen, but what decides it can. No asset is behind one that waits for it, neither in
    // priority nor in the number of the request, and none has a lower priority than the game has asked for.
    private static void AssertRanks(AssetDatabase database, Dictionary<int, (AssetHandle<Hero> Handle, AssetPriority Priority)> asked)
    {
        for (int number = 1; number <= Assets; number++)
        {
            if (!database.TryGetRecord(Id(number), out Internal.AssetRecord? record) || record.State != AssetState.Loading || !record.IsLookedUp)
            {
                continue;
            }

            foreach (Internal.AssetRecord dependency in record.Dependencies.Where(dependency => dependency.State == AssetState.Loading))
            {
                Assert.InRange(dependency.Rank.Priority, 0, record.Rank.Priority);
                Assert.InRange(dependency.Rank.Number, 1, record.Rank.Number);
            }

            if (asked.TryGetValue(number, out (AssetHandle<Hero> Handle, AssetPriority Priority) highest) && highest.Handle.Value == record.Handle)
            {
                Assert.InRange(record.Rank.Priority, 0, AssetPriority.High - highest.Priority);
            }
        }
    }

    // Processes until nothing is queued, on its way or without references, and compares what is left. An asset that stayed
    // since the last time had no other call of its loader, and the objects that aren't released are those of the loaded assets.
    private static void CompareSettled(
        AssetDatabase database, TestLoader loader, Model model, Dictionary<int, (AssetHandle<Hero> Handle, int Calls)> stays)
    {
        int[] numbers = [.. Enumerable.Range(1, Assets)];
        model.ProcessCompletions();
        LoadGate.WaitUntil(
            () => database.CancelledCount == 0 && numbers.All(number => !database.TryGetRecord(Id(number), out Internal.AssetRecord? record) || (record.State != AssetState.Loading && record.References > 0)),
            database.ProcessCompletions);
        HashSet<object> released = loader.Released.Select(released => released.Asset).ToHashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (int number in numbers)
        {
            Hero? made = loader.Loaded.SingleOrDefault(loaded => Number(loaded.Name) == number && !released.Contains(loaded));
            Assert.Equal(model.Entries.TryGetValue(number, out Entry? entry), database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
            if (entry is null)
            {
                Assert.Null(made);
                stays.Remove(number);
                continue;
            }

            AssetHandle<Hero> handle = new(record!.Handle);
            Assert.Equal((entry.State, entry.Count, entry.Held), (database.GetState(handle), database.GetReferenceCount(handle), record.HeldReferences));
            Assert.Equal(entry.State == AssetState.Loaded, database.TryGet(handle, out Hero? hero));
            Assert.Same(made, hero);
            int calls = loader.Calls.Count(made => made.Id == Id(number));
            Assert.Equal(stays.TryGetValue(number, out (AssetHandle<Hero> Handle, int Calls) stay) && stay.Handle == handle ? stay.Calls : calls, calls);
            stays[number] = (handle, calls);
        }

        // How many loads have completed depends on how far the workers were when the game released an asset.
        Assert.Equal(model.Statistics with { LoadsCompleted = 0 }, database.Statistics with { LoadsCompleted = 0 });
    }

    // Makes the same call of both, compares what they answer, and names it.
    private static string Step(AssetDatabase database, Model model, Dictionary<int, AssetHandle<Hero>> handles, int call, int number)
    {
        AssetState? before = model.Entries.GetValueOrDefault(number)?.State;
        switch (call)
        {
            case LoadNow:
                ErrorKind? expected = model.LoadNow(number);
                string loaded = Same(expected, database.LoadNow<Hero>(Id(number)));
                return expected is null ? $"{loaded} {before}" : before is null ? loaded : $"no {before}";

            case LoadLow or LoadNormal or LoadHigh:
                (int priority, int raised) = (call - LoadNormal, model.Raised);
                string queued = Same(model.Load(number, priority), database.Load<Hero>(Id(number), (AssetPriority)priority));
                return $"{queued} {before}, {(model.Raised > raised ? "raised" : "queued")}";

            case ProcessCompletions:
                (int calls, int releases, int dropped) = (model.Calls.Count, model.Releases.Count, model.Dropped);
                database.ProcessCompletions();
                model.ProcessCompletions();
                return model.Dropped > dropped ? "dropped" : model.Releases.Count > releases ? "unloaded" : model.Calls.Count > calls ? "ran" : "nothing to do";

            case ToggleFailure:
                model.ToggleFailure(number);
                return "toggled";

            // The game only has handles of assets it loaded, and only uses those of assets that aren't unloaded.
            case AddReference when handles.TryGetValue(number, out AssetHandle<Hero> known) && model.Entries.TryGetValue(number, out Entry? entry):
                known = Current(database, known, number);
                Exception? notAdded = Xunit.Record.Exception(() => database.AddReference(known));
                if (entry.Count == 0)
                {
                    Assert.IsType<InvalidOperationException>(notAdded);
                    return "refused";
                }

                Assert.Null(notAdded);
                entry.Own++;
                return "added";

            case Release when handles.TryGetValue(number, out AssetHandle<Hero> known) && model.Entries.TryGetValue(number, out Entry? entry):
                known = Current(database, known, number);
                Exception? notReleased = Xunit.Record.Exception(() => database.Release(known));
                if (entry.Own == 0)
                {
                    Assert.IsType<InvalidOperationException>(notReleased);
                    return entry.Count == 0 ? "refused" : "not the game's";
                }

                Assert.Null(notReleased);
                entry.Own--;
                model.WaitWithoutReference(number);
                return $"released {entry.State}";

            default:
                return "no handle";
        }

        string Same(ErrorKind? expected, Result<AssetHandle<Hero>> result)
        {
            Assert.Equal(expected, result.TryGetError(out EngineError error) ? error.Kind : null);
            if (result.TryGetValue(out AssetHandle<Hero> handle))
            {
                handles[number] = handle;
            }

            return expected?.ToString() ?? "got";
        }
    }

    // An asset can be unloaded and come back as a dependency, with another handle, which the game gets from a loader.
    private static AssetHandle<Hero> Current(AssetDatabase database, AssetHandle<Hero> handle, int number)
    {
        Assert.True(database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
        if (record.Handle != handle.Value)
        {
            Assert.Throws<StaleHandleException>(() => database.GetState(handle));
        }

        return new AssetHandle<Hero>(record.Handle);
    }

    private static void Compare(AssetDatabase database, TestLoader loader, Model model)
    {
        for (int number = 1; number <= Assets; number++)
        {
            Assert.Equal(model.Entries.TryGetValue(number, out Entry? entry), database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
            if (entry is not null)
            {
                AssetHandle<Hero> handle = new(record!.Handle);
                Assert.Equal((entry.State, entry.Count), (database.GetState(handle), database.GetReferenceCount(handle)));
                Assert.Equal(entry.State == AssetState.Loaded, database.TryGet(handle, out Hero? hero));
                Assert.Same(entry.State == AssetState.Loaded ? loader.Loaded[entry.Object] : null, hero);
                Assert.Equal(entry.Error, entry.State == AssetState.Failed ? database.GetError(handle).Kind : null);
            }
        }

        // The loads of a ProcessCompletions come before its unloads: an asset that waited is still there for them.
        Assert.Equal(model.Calls, loader.Calls.Select(call => Number(call.Id.ToString())));
        Assert.Equal(model.Releases, loader.Released.Select(released => $"{released.Reason} {Number(released.Asset.Name)}"));
    }

    private static AssetPack Open(Node[] graph, int remainder, params int[] streams)
    {
        IEnumerable<PackEntry> entries = Enumerable.Range(1, Assets).Where(number => number % 2 == remainder)
            .Select(number => Entry(number, !graph[number - 1].HasLoader ? "lost" : streams.Contains(number) ? "flow" : "hero", graph[number - 1].Dependencies) with
            {
                Content = new byte[Size(number)],
            });
        return AssetPack.Open(new MemoryStream(PackWriter.Write([.. entries])), "game.bepack").Value;
    }

    private static int Size(int number) => 1 << number;

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private sealed record Node(int[] Dependencies, bool HasLoader)
    {
        public override string ToString() => $"{string.Join(',', Dependencies)}{(HasLoader ? string.Empty : "!")}";
    }

    // An asset with a handle: the game's references, those of assets that depend on it, and which of the loader's objects it
    // is, or what it failed with.
    private sealed class Entry
    {
        public AssetState State { get; set; } = AssetState.Loading;

        public int Own { get; set; }

        public int Held { get; set; }

        public int Object { get; set; }

        public ErrorKind? Error { get; set; }

        public int Count => Own + Held;
    }

    // The rules, in their simplest form: recursion and lists.
    private sealed class Model(Node[] graph, HashSet<int> failing, params int[] streams)
    {
        private readonly List<int> _waiting = [];
        private readonly List<int> _loadOrder = [];
        private readonly List<(int Number, int Priority)> _queue = [];
        private int _objects;

        public Dictionary<int, Entry> Entries { get; } = [];

        // The assets whose loader was called, in order.
        public List<int> Calls { get; } = [];

        public List<string> Releases { get; } = [];

        public int Dropped { get; private set; }

        public int Raised { get; private set; }

        // How often an asset has stopped loading, with an object or an error.
        public int Completed { get; private set; }

        public AssetStatistics Statistics => new()
        {
            LoadsCompleted = Completed,
            Live = Entries.Count,
            Loading = Entries.Values.Count(entry => entry.State == AssetState.Loading),
            Failed = Entries.Values.Count(entry => entry.State == AssetState.Failed),
            ResidentBytes = Entries.Where(entry => entry.Value.State != AssetState.Failed && !streams.Contains(entry.Key)).Sum(entry => (long)Size(entry.Key)),
        };

        public ErrorKind? Load(int number, int priority)
        {
            if (!graph[number - 1].HasLoader)
            {
                return ErrorKind.Unsupported;
            }

            if (Take(number).State == AssetState.Loading)
            {
                // The queue is in the order of the first loads.
                int at = _queue.FindIndex(request => request.Number == number);
                if (at < 0)
                {
                    _queue.Add((number, priority));
                }
                else if (_queue[at].Priority < priority)
                {
                    _queue[at] = (number, priority);
                    Raised++;
                }
            }

            return null;
        }

        public ErrorKind? LoadNow(int number)
        {
            if (!graph[number - 1].HasLoader)
            {
                return ErrorKind.Unsupported;
            }

            AssetState state = Entries.TryGetValue(number, out Entry? entry) ? entry.State : AssetState.Loading;
            ErrorKind? error = state == AssetState.Loading ? RunNow(number) : entry!.Error;
            if (error is null)
            {
                _ = Take(number);
            }

            return error;
        }

        public void ProcessCompletions()
        {
            while (_queue.Count > 0)
            {
                int number = _queue.OrderByDescending(request => request.Priority).First().Number;
                if (Entries[number].Count > 0)
                {
                    RunQueued(number);
                }
                else
                {
                    _ = _queue.RemoveAll(request => request.Number == number);
                    Dropped++;
                }
            }

            for (; _waiting.Count > 0; _waiting.RemoveAt(0))
            {
                int number = _waiting[0];
                Entries.Remove(number, out Entry? entry);
                if (entry!.State == AssetState.Loaded)
                {
                    Releases.Add($"Unloaded {number}");
                    _loadOrder.Remove(number);
                    LetGoOfDependencies(number);
                }
            }
        }

        public void ToggleFailure(int number)
        {
            if (!failing.Remove(number))
            {
                failing.Add(number);
            }
        }

        public void WaitWithoutReference(int number)
        {
            if (Entries[number].Count == 0)
            {
                _waiting.Add(number);
            }
        }

        public void Dispose() => Releases.AddRange(Enumerable.Reverse(_loadOrder).Select(number => $"DatabaseDisposed {number}"));

        // A reference for the game.
        private Entry Take(int number)
        {
            Entry entry = Find(number);
            entry.Own++;
            _waiting.Remove(number);
            return entry;
        }

        // A new one waits for its unload until something needs it.
        private Entry Find(int number)
        {
            if (!Entries.TryGetValue(number, out Entry? entry))
            {
                Entries.Add(number, entry = new Entry());
                _waiting.Add(number);
            }

            return entry;
        }

        // A queued load holds from its lookup: before the first loader runs, every asset it needs holds its dependencies.
        // When one fails, those that need it fail with it, and then the others let go too, each time in the order of the
        // walk. An asset that isn't needed any more has its own turn if it's queued.
        private void RunQueued(int number)
        {
            ErrorKind? problem = Problem(number, []);
            if (problem is not null)
            {
                Finish(number, Entries[number], AssetState.Failed, problem);
                return;
            }

            int[] order = [.. Order(number).Distinct()];
            Array.ForEach(order, next => Find(next));
            Array.ForEach(order, HoldDependencies);
            int failed = Array.FindIndex(order, next => CallLoader(next) is not null);
            int[] rest = failed < 0 ? [] : order[(failed + 1)..];
            foreach (int next in rest.OrderBy(next => Needs(next, order[failed]) ? 0 : 1).ToArray())
            {
                LetGoOfDependencies(next);
                if (Needs(next, order[failed]))
                {
                    Finish(next, Entries[next], AssetState.Failed, ErrorKind.Io);
                }
            }
        }

        private bool Needs(int number, int other) =>
            graph[number - 1].Dependencies.Any(dependency => dependency == other || Needs(dependency, other));

        private ErrorKind? RunNow(int number)
        {
            ErrorKind? error = Problem(number, []);
            foreach (int next in error is null ? Order(number).Distinct().ToArray() : [])
            {
                error ??= LoadOneNow(next);
            }

            if (error is not null && Entries.TryGetValue(number, out Entry? entry))
            {
                Finish(number, entry, AssetState.Failed, error);
            }

            return error;
        }

        // The first problem of an asset's dependencies, in id order, depth first.
        private ErrorKind? Problem(int number, int[] path)
        {
            foreach (int dependency in graph[number - 1].Dependencies)
            {
                Entry? entry = Entries.GetValueOrDefault(dependency);
                ErrorKind? problem =
                    dependency == number || path.Contains(dependency) ? ErrorKind.InvalidData
                    : dependency > Assets ? ErrorKind.NotFound
                    : entry?.State is AssetState.Loaded or AssetState.Failed ? entry.Error
                    : !graph[dependency - 1].HasLoader ? ErrorKind.Unsupported
                    : Problem(dependency, [.. path, number]);
                if (problem is not null)
                {
                    return problem;
                }
            }

            return null;
        }

        // What isn't loaded, dependencies first. The first place of an asset counts.
        private IEnumerable<int> Order(int number) => graph[number - 1].Dependencies
            .Where(dependency => Entries.GetValueOrDefault(dependency)?.State != AssetState.Loaded).SelectMany(Order).Append(number);

        private ErrorKind? LoadOneNow(int number)
        {
            bool isNew = !Entries.ContainsKey(number);
            _ = Find(number);
            HoldDependencies(number);
            ErrorKind? error = CallLoader(number);
            if (isNew && error is not null)
            {
                Entries.Remove(number);
                _waiting.Remove(number);
            }

            return error;
        }

        private ErrorKind? CallLoader(int number)
        {
            Entry entry = Entries[number];
            Calls.Add(number);
            if (!failing.Contains(number))
            {
                entry.Object = _objects++;
                _loadOrder.Add(number);
                Finish(number, entry, AssetState.Loaded, error: null);
                return null;
            }

            LetGoOfDependencies(number);
            Finish(number, entry, AssetState.Failed, ErrorKind.Io);
            return ErrorKind.Io;
        }

        private void Finish(int number, Entry entry, AssetState state, ErrorKind? error)
        {
            Completed += entry.State == AssetState.Loading ? 1 : 0;
            entry.State = state;
            entry.Error = error;
            _queue.RemoveAll(request => request.Number == number);
        }

        private void HoldDependencies(int number)
        {
            foreach (int dependency in graph[number - 1].Dependencies)
            {
                Entries[dependency].Held++;
                _waiting.Remove(dependency);
            }
        }

        private void LetGoOfDependencies(int number)
        {
            foreach (int dependency in graph[number - 1].Dependencies)
            {
                Entries[dependency].Held--;
                WaitWithoutReference(dependency);
            }
        }
    }
}
