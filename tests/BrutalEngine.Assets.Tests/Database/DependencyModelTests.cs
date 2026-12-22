using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using CsCheck;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Random dependency graphs and random calls against a model written from the design note (docs/design/assets.md
/// section 3). The model shares no code with the engine.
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

    private static readonly int[] _calls =
        [LoadNow, LoadNow, LoadNow, LoadNow, AddReference, Release, Release, Release, Release, ProcessCompletions, ToggleFailure];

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
                using AssetDatabase database = AssetDatabase.Create(new() { Logger = logger }).Value;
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
                Assert.Equal(model.Log, Log(loader));
            },
            iter: 1_000,
            threads: 1);

        // Every kind of outcome is reached. In three runs that were counted, the rarest came up over 300 times each.
        string[] expected =
            ["loaded", "loaded again", "InvalidData", "NotFound", "Unsupported", "Io", "added", "released", "refused", "not the game's", "unloaded", "toggled"];
        Assert.All(expected, outcome => Assert.True(reached.GetValueOrDefault(outcome) > 10, $"{outcome}: {reached.GetValueOrDefault(outcome)}"));
    }

    // Makes the same call of both, compares what they answer, and names it.
    private static string Step(AssetDatabase database, Model model, Dictionary<int, AssetHandle<Hero>> handles, int call, int number)
    {
        switch (call)
        {
            case LoadNow:
                bool wasLoaded = model.Loaded.ContainsKey(number);
                ErrorKind? expected = model.LoadNow(number);
                Result<AssetHandle<Hero>> loaded = database.LoadNow<Hero>(Id(number));
                Assert.Equal(expected, loaded.TryGetError(out EngineError error) ? error.Kind : null);
                if (loaded.TryGetValue(out AssetHandle<Hero> handle))
                {
                    handles[number] = handle;
                }

                return expected?.ToString() ?? (wasLoaded ? "loaded again" : "loaded");

            case ProcessCompletions:
                int before = model.Log.Count;
                database.ProcessCompletions();
                model.ProcessCompletions();
                return model.Log.Count > before ? "unloaded" : "nothing to unload";

            case ToggleFailure:
                model.ToggleFailure(number);
                return "toggled";

            // The game only has handles of assets it loaded, and only uses those of assets that are still loaded.
            case AddReference when handles.TryGetValue(number, out AssetHandle<Hero> known) && model.Loaded.TryGetValue(number, out Entry? entry):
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

            case Release when handles.TryGetValue(number, out AssetHandle<Hero> known) && model.Loaded.TryGetValue(number, out Entry? entry):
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
                return "released";

            default:
                return "no handle";
        }
    }

    // An asset can be unloaded and come back as a dependency, with another handle, which the game gets from a loader.
    private static AssetHandle<Hero> Current(AssetDatabase database, AssetHandle<Hero> handle, int number)
    {
        Assert.True(database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
        if (record.Handle != handle.Value)
        {
            Assert.Throws<StaleHandleException>(() => database.Get(handle));
        }

        return new AssetHandle<Hero>(record.Handle);
    }

    private static void Compare(AssetDatabase database, TestLoader loader, Model model)
    {
        for (int number = 1; number <= Assets; number++)
        {
            Assert.Equal(model.Loaded.TryGetValue(number, out Entry? entry), database.TryGetRecord(Id(number), out Internal.AssetRecord? record));
            if (entry is not null)
            {
                AssetHandle<Hero> handle = new(record!.Handle);
                Assert.Equal(entry.Count, database.GetReferenceCount(handle));
                Assert.Same(loader.Loaded[entry.Object], database.Get(handle));
            }
        }

        Assert.Equal(model.Log, Log(loader));
    }

    // The loads that made an object, and then the releases. Their order against each other shows in the comparison of
    // every step, because no call does both.
    private static IEnumerable<string> Log(TestLoader loader) =>
    [
        .. loader.Loaded.Select(hero => $"load {Number(hero.Name)}"),
        .. loader.Released.Select(released => $"{released.Reason} {Number(released.Asset.Name)}"),
    ];

    private static AssetPack Open(Node[] graph, int remainder)
    {
        IEnumerable<PackEntry> entries = Enumerable.Range(1, Assets).Where(number => number % 2 == remainder)
            .Select(number => Entry(number, graph[number - 1].HasLoader ? "hero" : "lost", graph[number - 1].Dependencies));
        return AssetPack.Open(new MemoryStream(PackWriter.Write([.. entries])), "game.bepack").Value;
    }

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private sealed record Node(int[] Dependencies, bool HasLoader)
    {
        public override string ToString() => $"{string.Join(',', Dependencies)}{(HasLoader ? string.Empty : "!")}";
    }

    // A loaded asset: the game's references, those of loaded assets that depend on it, and which of the loader's objects it is.
    private sealed class Entry
    {
        public int Own { get; set; }

        public int Held { get; set; }

        public int Object { get; init; }

        public int Count => Own + Held;
    }

    // The rules, in their simplest form: recursion and lists.
    private sealed class Model(Node[] graph, HashSet<int> failing)
    {
        private readonly List<int> _waiting = [];
        private readonly List<int> _loadOrder = [];
        private readonly List<string> _loads = [];
        private readonly List<string> _releases = [];

        public Dictionary<int, Entry> Loaded { get; } = [];

        public List<string> Log => [.. _loads, .. _releases];

        public ErrorKind? LoadNow(int number)
        {
            if (!graph[number - 1].HasLoader)
            {
                return ErrorKind.Unsupported;
            }

            if (!Loaded.ContainsKey(number) && (Problem(number, []) ?? Load(number)) is ErrorKind error)
            {
                return error;
            }

            Loaded[number].Own++;
            _waiting.Remove(number);
            return null;
        }

        public void ProcessCompletions()
        {
            for (; _waiting.Count > 0; _waiting.RemoveAt(0))
            {
                int number = _waiting[0];
                _releases.Add($"Unloaded {number}");
                Loaded.Remove(number);
                _loadOrder.Remove(number);
                foreach (int dependency in graph[number - 1].Dependencies)
                {
                    Loaded[dependency].Held--;
                    WaitWithoutReference(dependency);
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
            if (Loaded[number].Count == 0)
            {
                _waiting.Add(number);
            }
        }

        public void Dispose() => _releases.AddRange(Enumerable.Reverse(_loadOrder).Select(number => $"DatabaseDisposed {number}"));

        // The first problem of an asset's dependencies, in id order, depth first.
        private ErrorKind? Problem(int number, int[] path)
        {
            foreach (int dependency in graph[number - 1].Dependencies)
            {
                ErrorKind? problem =
                    dependency == number || path.Contains(dependency) ? ErrorKind.InvalidData
                    : dependency > Assets ? ErrorKind.NotFound
                    : Loaded.ContainsKey(dependency) ? null
                    : !graph[dependency - 1].HasLoader ? ErrorKind.Unsupported
                    : Problem(dependency, [.. path, number]);
                if (problem is not null)
                {
                    return problem;
                }
            }

            return null;
        }

        private ErrorKind? Load(int number)
        {
            int[] dependencies = graph[number - 1].Dependencies;
            foreach (int dependency in dependencies)
            {
                if (!Loaded.ContainsKey(dependency) && Load(dependency) is ErrorKind error)
                {
                    return error;
                }
            }

            // The asset holds its dependencies while its loader runs.
            foreach (int dependency in dependencies)
            {
                Loaded[dependency].Held++;
                _waiting.Remove(dependency);
            }

            if (failing.Contains(number))
            {
                foreach (int dependency in dependencies)
                {
                    Loaded[dependency].Held--;
                    WaitWithoutReference(dependency);
                }

                return ErrorKind.Io;
            }

            Loaded.Add(number, new Entry { Object = _loads.Count });
            _loads.Add($"load {number}");
            _loadOrder.Add(number);
            _waiting.Add(number);
            return null;
        }
    }
}
