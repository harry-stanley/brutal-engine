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
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Cancelling the loads that a worker has (docs/design/assets.md section 5). A gate in the loader holds them. Graphs are
/// written as in <see cref="DependencyWalkTests"/>.
/// </summary>
public sealed class CancellationTests : IDisposable
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(30);

    private readonly LoadGate _gate = new();
    private readonly RecordingSink _log = new();
    private readonly FullSink _fullLog = new();
    private readonly List<AssetPack> _packs = [];

    // What the loader does in each of its calls for an asset, in order. In the ones after that, it makes a hero.
    private readonly Dictionary<int, Queue<LoadScript>> _scripts = [];
    private TestLoader _heroes = new("hero");
    private Logger? _logger;
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    // The gates first: a loader that is still held would keep Dispose waiting.
    public void Dispose()
    {
        _gate.Open();
        _created?.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _logger?.Dispose();
        _gate.Dispose();
    }

    // The loader of asset 1, which depends on 2, returns only once its token is cancelled. Asset 3 is queued.
    [Theory]
    [InlineData("wanted")]
    [InlineData("released")]
    public void Dispose_CancelsAndWaits(string before)
    {
        Create("1:2 2: 3:");
        bool wasCancelled = false;
        Script(1, (in AssetLoadContext context) =>
        {
            _gate.Hold();
            wasCancelled = context.CancellationToken.WaitHandle.WaitOne(_limit);
            return null;
        });
        _ = Database.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> hero = Load(1);
        _ = Load(3);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _gate.Open();
        Thread worker = _heroes.Threads[^1];
        if (before != "wanted")
        {
            Database.Release(hero);
        }

        Database.Dispose();

        Assert.True(wasCancelled);
        Assert.False(worker.IsAlive);
        Assert.Equal([2, 1], Calls());
        Assert.Equal([1, 2], Released());
        Assert.All(_heroes.Released, released => Assert.Equal(AssetReleaseReason.DatabaseDisposed, released.Reason));
        Assert.Empty(_log.Entries);
    }

    // The callback gives the worker the time to start asset 2, which is queued.
    [Fact]
    public void Dispose_StartsNothingAfterCancelling()
    {
        Create("1: 2:");
        Script(1, (in AssetLoadContext context) =>
        {
            Thread worker = Thread.CurrentThread;
            _ = context.CancellationToken.Register(() =>
            {
                _gate.Open();
                LoadGate.WaitUntil(() => !worker.IsAlive || _heroes.CallCount == 2);
            });
            _gate.Hold();
            return null;
        });
        _ = Load(1);
        _ = Load(2);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();

        Database.Dispose();

        Assert.Equal([1], Calls());
        Assert.Equal([1], Released());
        Assert.Empty(_log.Entries);
    }

    // Assets 1 and 2 are on their way, and asset 3 is loaded.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrowingCallback_DisposeGoesOn(bool logThrows)
    {
        Create("1: 2: 3:", workers: 2, sink: logThrows ? _fullLog : _log);
        Script(1, WaitForTheToken);
        Script(2, WaitForTheToken);
        foreach (int number in (int[])[1, 2])
        {
            _ = Load(number);
        }

        _ = Database.LoadNow<Hero>(Id(3)).Value;
        Database.ProcessCompletions();
        _gate.WaitUntilHeld(2);
        Thread[] workers = [.. _heroes.Threads.Skip(1)];

        Exception? thrown = Xunit.Record.Exception(Database.Dispose);

        Assert.All(workers, worker => Assert.False(worker.IsAlive));
        Assert.Equal([1, 2, 3], Released().Order());
        Assert.All(_heroes.Released, released => Assert.Equal(AssetReleaseReason.DatabaseDisposed, released.Reason));
        Assert.Equal((logThrows ? 2 : 0, logThrows ? 0 : 2), (_fullLog.Thrown.Count, _log.Entries.Count));
        Assert.Same(logThrows ? _fullLog.Thrown[0] : null, thrown);

        Result<Hero>? WaitForTheToken(in AssetLoadContext context)
        {
            CancellationToken token = context.CancellationToken;
            _ = token.Register(Database.ProcessCompletions);
            _gate.Open();
            _gate.Hold();
            Assert.True(token.WaitHandle.WaitOne(_limit));
            return null;
        }
    }

    [Theory]
    [InlineData(0, "Load", false)]
    [InlineData(0, "LoadNow", false)]
    [InlineData(1, "Load", true)]
    [InlineData(1, "LoadNow", false)]
    public void Token_OnlyWhereSomethingCanCancel(int workers, string call, bool canBeCancelled)
    {
        Create("1:", workers);
        CancellationToken token = new(canceled: true);
        Script(1, (in AssetLoadContext context) =>
        {
            token = context.CancellationToken;
            return null;
        });

        AssetHandle<Hero> hero = call == "Load" ? Load(1) : Database.LoadNow<Hero>(Id(1)).Value;
        ProcessUntil(() => Database.GetState(hero) == AssetState.Loaded);

        Assert.Equal((canBeCancelled, false), (token.CanBeCanceled, token.IsCancellationRequested));
        if (canBeCancelled)
        {
            // The result was taken, so the source is disposed.
            Assert.Throws<ObjectDisposedException>(() => token.WaitHandle);
        }
    }

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private void Script(int number, LoadScript script)
    {
        if (!_scripts.TryGetValue(number, out Queue<LoadScript>? scripts))
        {
            _scripts.Add(number, scripts = []);
        }

        scripts.Enqueue(script);
    }

    private void Create(string assets, int workers = 1, ILogSink? sink = null)
    {
        _logger = new Logger(new LoggerOptions { Sinks = [sink ?? _log] });
        _heroes = new TestLoader("hero")
        {
            OnLoad = (in AssetLoadContext context) =>
            {
                LoadScript? script = null;
                lock (_scripts)
                {
                    _ = _scripts.TryGetValue(Number(context.Id.ToString()), out Queue<LoadScript>? scripts) && scripts.TryDequeue(out script);
                }

                return script?.Invoke(in context);
            },
        };
        _created = AssetDatabase.Create(new() { Logger = _logger, WorkerCount = workers }).Value;
        _created.RegisterLoader(_heroes);
        _packs.Add(AssetPack.Open(new MemoryStream(PackWriter.Write(ReadPack(assets))), "game.bepack").Value);
        _created.MountPack(_packs[^1]).ThrowIfFailed();
    }

    private AssetHandle<Hero> Load(int number) => Database.Load<Hero>(Id(number)).Value;

    private void ProcessUntil(Func<bool> condition) => LoadGate.WaitUntil(condition, Database.ProcessCompletions);

    private IEnumerable<int> Calls() => _heroes.Calls.Select(call => Number(call.Id.ToString()));

    private IEnumerable<int> Released() => _heroes.Released.Select(released => Number(released.Asset.Name));

}
