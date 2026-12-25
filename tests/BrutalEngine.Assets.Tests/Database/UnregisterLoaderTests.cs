using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using BrutalEngine.Assets.Loaders;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>Taking a loader out of the database again (docs/design/assets.md section 3, "Loaders").</summary>
public sealed class UnregisterLoaderTests : IDisposable
{
    private static readonly AssetKind _hero = AssetKind.FromCode("hero");

    private readonly LoadGate _gate = new();
    private readonly Logger _logger = new(new LoggerOptions { Sinks = [] });
    private readonly List<AssetPack> _packs = [];
    private readonly TestLoader _heroes = new("hero");
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    // The gate first: a loader that is still held would keep the database's Dispose waiting.
    public void Dispose()
    {
        _gate.Open();
        _created?.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _logger.Dispose();
        _gate.Dispose();
    }

    // Asset 1 is a hero, and so is 2, which the blob 3 depends on. The blob 4 is loaded all the while.
    [Theory]
    [InlineData("loaded", "is loaded.")]
    [InlineData("queued", "is still loading.")]
    [InlineData("failed", "has failed to load, but still has references.")]
    [InlineData("released", "has no references left but isn't unloaded: call ProcessCompletions first.")]
    [InlineData("held by another asset", "is loaded.")]
    public void Refused(string state, string expected)
    {
        Create();
        _ = Database.LoadNow<BytesAsset>(Id(4)).Value;
        int named = state == "held by another asset" ? 2 : 1;
        AssetHandle<Hero> hero = default;
        switch (state)
        {
            case "queued":
                hero = Database.Load<Hero>(Id(1)).Value;
                break;
            case "failed":
                _heroes.ResultToGive = new EngineError(ErrorKind.InvalidData, "no hero");
                hero = Database.Load<Hero>(Id(1)).Value;
                Database.ProcessCompletions();
                break;
            case "held by another asset":
                _ = Database.LoadNow<BytesAsset>(Id(3)).Value;
                break;
            default:
                hero = Database.LoadNow<Hero>(Id(1)).Value;
                break;
        }

        if (state == "released")
        {
            Database.Release(hero);
        }

        AssertRefused(_hero, $"Asset loader {typeof(TestLoader)} can't be unregistered from kind hero, because its asset {Id(named)} {expected}");

        // Nothing has changed.
        Assert.True(Database.HasLoader(_hero) && Database.CanLoad<Hero>(Id(1)));
        Assert.Empty(_heroes.Released);
        Assert.Throws<InvalidOperationException>(() => Database.RegisterLoader(new TestLoader("hero")));
        Assert.Equal(state != "failed", Database.LoadNow<Hero>(Id(named)).IsSuccess);
    }

    // A kind in other letters is another kind.
    [Theory]
    [InlineData("Hero")]
    [InlineData("boss")]
    [InlineData(null)]
    public void WithoutALoader_IsRefused(string? code)
    {
        Create();
        AssetKind kind = code is null ? default : AssetKind.FromCode(code);

        Assert.False(Database.HasLoader(kind));
        AssertRefused(kind, $"No asset loader is registered for kind {code ?? "none"} in this asset database.");
        Assert.True(Database.HasLoader(_hero) && Database.HasLoader(AssetKind.Bytes));
    }

    // While one asset can go in the next call and another can't, the message names the one that can't.
    [Fact]
    public void AssetWithReferences_IsNamedFirst()
    {
        Create();
        Database.Release(Database.LoadNow<Hero>(Id(1)).Value);
        AssetHandle<Hero> held = Database.LoadNow<Hero>(Id(2)).Value;

        AssertRefused(_hero, $"Asset loader {typeof(TestLoader)} can't be unregistered from kind hero, because its asset {Id(2)} is loaded.");
        Database.Release(held);
        AssertRefused(
            _hero,
            $"Asset loader {typeof(TestLoader)} can't be unregistered from kind hero, because its asset {Id(1)} has no references left but isn't unloaded: call ProcessCompletions first.");
    }

    [Fact]
    public void KindCanBeRegisteredAgain()
    {
        Create();
        AssetHandle<BytesAsset> blob = Database.LoadNow<BytesAsset>(Id(4)).Value;
        AssetHandle<Hero> old = Database.LoadNow<Hero>(Id(1)).Value;
        Database.Release(old);
        Database.ProcessCompletions();

        Database.UnregisterLoader(_hero);

        // The kind has no loader, and nothing else has changed.
        EngineError refused = new(ErrorKind.Unsupported, $"asset {Id(1)}: no loader is registered for its kind hero");
        Assert.Equal((false, false, true), (Database.HasLoader(_hero), Database.CanLoad<Hero>(Id(1)), Database.Contains(Id(1))));
        Assert.Equal((refused, refused), (Database.Load<Hero>(Id(1)).Error, Database.LoadNow<Hero>(Id(1)).Error));
        Assert.Equal((AssetState.Loaded, true), (Database.GetState(blob), Database.HasLoader(AssetKind.Bytes)));
        Assert.Equal((1, 1, 0), (_heroes.Loaded.Count, _heroes.Released.Count, _heroes.Disposals));
        AssertRefused(_hero, "No asset loader is registered for kind hero in this asset database.");

        // A loader of another type takes it. The one before isn't called any more.
        Database.RegisterLoader(new VillainLoader());
        Assert.Equal(ErrorKind.InvalidData, Database.Load<Hero>(Id(1)).Error.Kind);
        AssetHandle<Villain> villain = Database.Load<Villain>(Id(1)).Value;
        Database.ProcessCompletions();
        Assert.Equal(AssetState.Loaded, Database.GetState(villain));
        Database.Release(villain);
        Database.ProcessCompletions();
        Assert.Equal((1, 1), (_heroes.Calls.Count, _heroes.Released.Count));

        // And then the first one again.
        Database.UnregisterLoader(_hero);
        Database.RegisterLoader(_heroes);
        AssetHandle<Hero> again = Database.LoadNow<Hero>(Id(1)).Value;
        Assert.Same(_heroes.Loaded[1], Database.Get(again));
    }

    [Fact]
    public void BytesLoader_CanBeReplaced()
    {
        Create();

        Database.UnregisterLoader(AssetKind.Bytes);
        Assert.Equal(ErrorKind.Unsupported, Database.Load<BytesAsset>(Id(4)).Error.Kind);
        Database.RegisterLoader(new TestLoader("BLOB"));

        Assert.True(Database.LoadNow<Hero>(Id(4)).IsSuccess);
    }

    // The worker has asset 1 before the loader is called, or inside it. Nothing of the kind boss is on its way.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancelledLoad_KeepsTheLoader(bool isInLoader)
    {
        Create(workers: 1);
        Database.RegisterLoader(new TestLoader("boss"));
        if (isInLoader)
        {
            _heroes.OnCall = _gate.Hold;
        }
        else
        {
            Database.Workers!.BeforeLoad = _gate.Hold;
        }

        AssetHandle<Hero> hero = Database.Load<Hero>(Id(1)).Value;
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(hero);
        Database.ProcessCompletions();
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Assert.Equal(1, Database.CancelledCount);

        AssertCancelledRefused();
        Database.UnregisterLoader(AssetKind.FromCode("boss"));

        // The result has arrived, but no call has taken it.
        _heroes.OnCall = null;
        _gate.Open();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        AssertCancelledRefused();

        Database.ProcessCompletions();
        Database.UnregisterLoader(_hero);
        TestLoader next = new("hero");
        Database.RegisterLoader(next);
        Database.ProcessCompletions();

        // The old result went to the old loader, and the new one only makes what is loaded now.
        int made = isInLoader ? 1 : 0;
        Assert.Equal((made, made), (_heroes.Loaded.Count, _heroes.Released.Count));
        Assert.Equal((0, 0), (next.Calls.Count, next.Released.Count));
        AssetHandle<Hero> again = Database.LoadNow<Hero>(Id(1)).Value;
        Assert.Same(Assert.Single(next.Loaded), Database.Get(again));
        Assert.Equal(made, _heroes.Calls.Count);

        void AssertCancelledRefused()
        {
            AssertRefused(
                _hero,
                $"Asset loader {typeof(TestLoader)} can't be unregistered from kind hero, because its asset {Id(1)} has no references left, but a worker may still have it: call ProcessCompletions until it is unloaded.");
            Assert.True(Database.HasLoader(_hero));
        }
    }

    // Asset 3 is queued, and only the next call finds out that it depends on the hero 2.
    [Fact]
    public void DependencyNotLookedUpYet_FailsWithItsUser()
    {
        Create();
        AssetHandle<BytesAsset> user = Database.Load<BytesAsset>(Id(3)).Value;

        Database.UnregisterLoader(_hero);
        Database.ProcessCompletions();

        Assert.Equal(
            new EngineError(ErrorKind.Unsupported, $"dependency {Id(2)} failed: asset {Id(2)}: no loader is registered for its kind hero"),
            Database.GetError(user));
    }

    // Game code that is loaded again needs its old loaders gone.
    [Fact]
    public void UnregisteredLoader_IsCollected()
    {
        Create(workers: 1, isRegistered: false);

        WeakReference loader = LoadAndUnregister();

        LoadGate.WaitUntil(() => !loader.IsAlive, () =>
        {
            GC.Collect();
            _ = TestContext.Current.CancellationToken.WaitHandle.WaitOne(10);
        });
        GC.KeepAlive(Database);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference LoadAndUnregister()
    {
        TestLoader loader = new("hero");
        Database.RegisterLoader(loader);
        AssetHandle<Hero> hero = Database.Load<Hero>(Id(1)).Value;
        LoadGate.WaitUntil(() => Database.GetState(hero) == AssetState.Loaded, Database.ProcessCompletions);
        Database.Release(hero);
        Database.ProcessCompletions();
        Database.UnregisterLoader(_hero);
        return new WeakReference(loader);
    }

    private void Create(int workers = 0, bool isRegistered = true)
    {
        _created = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = workers }).Value;
        if (isRegistered)
        {
            Database.RegisterLoader(_heroes);
        }

        PackEntry[] entries = [Entry(1, "hero"), Entry(2, "hero"), Entry(3, "BLOB", 2), Entry(4, "BLOB")];
        _packs.Add(AssetPack.Open(new MemoryStream(PackWriter.Write(entries)), "game.bepack").Value);
        Database.MountPack(_packs.Single()).ThrowIfFailed();
    }

    private void AssertRefused(AssetKind kind, string message) =>
        Assert.Equal(message, Assert.Throws<InvalidOperationException>(() => Database.UnregisterLoader(kind)).Message);

    private sealed record Villain;

    /// <summary>A loader for the heroes' kind that makes something else.</summary>
    private sealed class VillainLoader : IAssetLoader<Villain>
    {
        public AssetKind Kind => _hero;

        public AssetLoaderTraits Traits => default;

        public Result<Villain> Load(in AssetLoadContext context) => new Villain();

        public void Release(Villain asset, AssetReleaseReason reason)
        {
        }
    }
}
