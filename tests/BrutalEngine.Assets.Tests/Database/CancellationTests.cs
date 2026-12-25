using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Assets.Tests.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;
using Xunit;
using static BrutalEngine.Assets.Tests.Database.DependencyWalkTests;
using PackCompression = BrutalEngine.Assets.Tests.Packs.PackCompression;

namespace BrutalEngine.Assets.Tests.Database;

/// <summary>
/// Cancelling the loads that a worker has when nobody wants their asset any more (docs/design/assets.md section 5). A gate in
/// the loader or in the pack's stream holds a load at a stage. Graphs are written as in <see cref="DependencyWalkTests"/>.
/// </summary>
public sealed class CancellationTests : IDisposable
{
    private static readonly TimeSpan _limit = TimeSpan.FromSeconds(30);

    private readonly LoadGate _gate = new();
    private readonly LoadGate _second = new();
    private readonly RecordingSink _log = new();
    private readonly FullSink _fullLog = new();
    private readonly List<AssetPack> _packs = [];
    private readonly List<Thread> _releasing = [];

    // What the loader does in each of its calls for an asset, in order. In the ones after that, it makes a hero.
    private readonly Dictionary<int, Queue<LoadScript>> _scripts = [];
    private Action<int>? _onRelease;
    private TestLoader _heroes = new("hero");
    private Logger? _logger;
    private TrackingStream? _stream;
    private AssetDatabase? _created;

    private AssetDatabase Database => _created!;

    // The gates first: a loader that is still held would keep Dispose waiting.
    public void Dispose()
    {
        _gate.Open();
        _second.Open();
        _onRelease = null;
        _created?.Dispose();
        _packs.ForEach(pack => pack.Dispose());
        _logger?.Dispose();
        _gate.Dispose();
        _second.Dispose();
    }

    // For the first stage, the worker holds asset 2. A stage before the loader is the same for a loader on the owner thread, and
    // only one before the read can be told apart for a loader that takes a stream.
    [Theory]
    [InlineData("queued", AssetLoadThread.Worker, AssetContentMode.Bytes)]
    [InlineData("before the read", AssetLoadThread.Worker, AssetContentMode.Bytes)]
    [InlineData("before the read", AssetLoadThread.OwnerThread, AssetContentMode.Bytes)]
    [InlineData("before the read", AssetLoadThread.Worker, AssetContentMode.Stream)]
    [InlineData("before the read", AssetLoadThread.OwnerThread, AssetContentMode.Stream)]
    [InlineData("before the decompression", AssetLoadThread.Worker, AssetContentMode.Bytes)]
    [InlineData("before the decompression", AssetLoadThread.OwnerThread, AssetContentMode.Bytes)]
    [InlineData("before the loader", AssetLoadThread.Worker, AssetContentMode.Bytes)]
    [InlineData("before the loader", AssetLoadThread.OwnerThread, AssetContentMode.Bytes)]
    [InlineData("inside the loader", AssetLoadThread.Worker, AssetContentMode.Bytes)]
    [InlineData("inside the loader", AssetLoadThread.Worker, AssetContentMode.Stream)]
    public void CancelledAtStage_PublishesNothing(string stage, AssetLoadThread thread, AssetContentMode content)
    {
        Create("1: 2:", traits: new() { Thread = thread, Content = content }, compression: stage == "before the decompression" ? PackCompression.Deflate : PackCompression.None);
        int reads = 0;
        _stream!.BeforeRead = (_, _) => reads++;
        switch (stage)
        {
            case "queued":
                Script(2, HoldAt(_gate));
                _ = Load(2);
                break;

            case "before the read":
                Database.Workers!.BeforeLoad = _gate.Hold;
                break;

            case "inside the loader":
                Script(1, (in AssetLoadContext context) =>
                {
                    _gate.Hold();
                    return context.CancellationToken.IsCancellationRequested ? new EngineError(ErrorKind.Cancelled, "stopped") : null;
                });
                break;

            default:
                _stream.AfterRead = _ => _gate.Hold();
                break;
        }

        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        int readsBefore = reads;
        int callsBefore = _heroes.CallCount;

        Database.Release(hero);
        Database.ProcessCompletions();

        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Assert.Equal(stage == "queued" ? 0 : 1, Database.CancelledCount);
        _gate.Open();
        ProcessUntil(() => Database.CancelledCount == 0);
        Assert.Equal((readsBefore, callsBefore), (reads, _heroes.CallCount));
        Assert.Equal(stage == "inside the loader" ? 1 : 0, Calls().Count(number => number == 1));
        Assert.False(Database.TryGetRecord(Id(1), out _));

        // Nothing of it is left for the next load, which is the only one that makes an object.
        AssetHandle<Hero> again = Load(1);
        ProcessUntil(() => Database.GetState(again) == AssetState.Loaded);
        Assert.NotEqual(hero, again);
        Assert.Single(_heroes.Loaded, made => Number(made.Name) == 1);
        Assert.Empty(_heroes.Released);
        Assert.Empty(_log.Entries);
    }

    [Theory]
    [InlineData(AssetContentMode.Bytes)]
    [InlineData(AssetContentMode.Stream)]
    public void IgnoredToken_ObjectIsReleased(AssetContentMode content)
    {
        Create("1:", traits: new() { Content = content });
        bool isStream = content == AssetContentMode.Stream;
        CancellationToken token = default;
        bool? wasCancelled = null;
        bool? wasReadable = null;
        Script(1, (in AssetLoadContext context) =>
        {
            token = context.CancellationToken;
            _gate.Hold();

            // Throws when the token's source is disposed.
            wasCancelled = token.WaitHandle.WaitOne(0);
            return null;
        });
        _onRelease = _ => wasReadable = isStream ? _heroes.Sources[0].OpenRead().IsSuccess : null;
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Assert.False(token.IsCancellationRequested);

        Database.Release(hero);
        Assert.False(token.IsCancellationRequested);
        Database.ProcessCompletions();
        Database.ProcessCompletions();

        Assert.True(token.IsCancellationRequested);
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Assert.Empty(_heroes.Released);
        _gate.Open();
        ProcessUntil(() => Database.CancelledCount == 0);

        Assert.True(wasCancelled);
        (Hero released, AssetReleaseReason reason) = Assert.Single(_heroes.Released);
        Assert.Same(Assert.Single(_heroes.Loaded), released);
        Assert.Equal(AssetReleaseReason.Unloaded, reason);
        Assert.Same(Thread.CurrentThread, Assert.Single(_releasing));
        Assert.Equal(isStream ? true : null, wasReadable);
        Assert.All(_heroes.Sources, source => Assert.True(source.OpenRead().IsFailure));
        Assert.Throws<ObjectDisposedException>(() => token.WaitHandle);
        Assert.Empty(_log.Entries);
    }

    // The first three are what a loader does when it notices its token, and an error counts as that whatever it says.
    [Theory]
    [InlineData("the token's exception", true, 0)]
    [InlineData("the exception of another token", true, 0)]
    [InlineData("an error", true, 0)]
    [InlineData("another exception", true, 1)]
    [InlineData("the token's exception", false, 1)]
    [InlineData("the exception of another token", false, 1)]
    public void CancelledException_IsSilent(string outcome, bool isCancelled, int lines)
    {
        Create("1:");
        Script(1, (in AssetLoadContext context) =>
        {
            _gate.Hold();
            return outcome switch
            {
                "the token's exception" => throw new OperationCanceledException("stopped", context.CancellationToken),
                "the exception of another token" => throw new TaskCanceledException("stopped", null, new CancellationToken(canceled: true)),
                "another exception" => throw new TimeoutException("stopped"),
                _ => new EngineError(ErrorKind.Io, "no disk"),
            };
        });
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        if (isCancelled)
        {
            Database.Release(hero);
            Database.ProcessCompletions();
            Assert.Equal(1, Database.CancelledCount);
        }

        _gate.Open();
        ProcessUntil(() => isCancelled ? Database.CancelledCount == 0 : Database.GetState(hero) != AssetState.Loading);

        Assert.Equal(lines, _log.Entries.Count);
        Assert.All(_log.Entries, entry => Assert.StartsWith($"Error Assets: Asset {Id(1)} failed to load, because its loader", entry, StringComparison.Ordinal));
        Assert.Equal(!isCancelled, Database.TryGetRecord(Id(1), out _));
        if (!isCancelled)
        {
            Assert.Equal((ErrorKind.Unspecified, true), (Database.GetError(hero).Kind, Database.GetError(hero).Message.EndsWith("threw: stopped", StringComparison.Ordinal)));
        }
    }

    // Each asset is in a pack of its own, and nothing holds the one of asset 3.
    [Fact]
    public void CancelledInFlight_HoldsPackAndDependencies()
    {
        Create("1:2|2:|3:", workers: 2);
        Script(1, HoldAt(_gate));
        AssetHandle<Hero> dependency = Database.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> old = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(old);
        Database.Release(dependency);

        Database.ProcessCompletions();

        Assert.Equal((AssetState.Loaded, 1), (Database.GetState(dependency), Database.GetReferenceCount(dependency)));
        AssetHandle<Hero> hero = Load(1);
        Assert.NotEqual(old, hero);
        ProcessUntil(() => Database.GetState(hero) == AssetState.Loaded);
        Assert.Equal((1, 2), (Database.GetReferenceCount(hero), Database.GetReferenceCount(dependency)));
        Assert.Equal((3, 1), (_heroes.CallCount, Database.CancelledCount));
        Database.Release(hero);
        Database.ProcessCompletions();

        // Only the cancelled load is left of asset 1.
        Assert.Equal([1], Released());
        Assert.Equal(1, Database.GetReferenceCount(dependency));
        Assert.Equal(
            $"Pack pack 0 can't be unmounted, because its asset {Id(1)} has no references left, but a worker may still have it: call ProcessCompletions until it is unloaded.",
            Assert.Throws<InvalidOperationException>(() => Database.UnmountPack(_packs[0])).Message);
        Assert.Contains($"its asset {Id(2)} is loaded.", Assert.Throws<InvalidOperationException>(() => Database.UnmountPack(_packs[1])).Message, StringComparison.Ordinal);
        Database.UnmountPack(_packs[2]);

        // One call ends all of it.
        _gate.Open();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
        Database.ProcessCompletions();
        Assert.Equal([1, 1, 2], Released());
        AssertReleasedOnce();
        Database.UnmountPack(_packs[0]);
        Database.UnmountPack(_packs[1]);
    }

    [Fact]
    public void RevivedBeforeTheSafePoint_IsNotCancelled()
    {
        Create("1:");
        CancellationToken token = default;
        Script(1, (in AssetLoadContext context) =>
        {
            token = context.CancellationToken;
            _gate.Hold();
            return null;
        });
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();

        Database.Release(hero);
        Assert.Equal(hero, Load(1));
        Database.ProcessCompletions();

        Assert.Equal((false, 0), (token.IsCancellationRequested, Database.CancelledCount));
        _gate.Open();
        ProcessUntil(() => Database.GetState(hero) == AssetState.Loaded);
        Assert.Same(Assert.Single(_heroes.Loaded), Database.Get(hero));
        Assert.Single(_heroes.Calls);
        Assert.Empty(_heroes.Released);
        Assert.Equal(1, Database.GetReferenceCount(hero));
    }

    // Asset 1 is loaded again while the loader still has it. For LoadNow, the old result comes before the call or after it.
    [Theory]
    [InlineData("Load", true)]
    [InlineData("Load", false)]
    [InlineData("LoadNow", true)]
    [InlineData("LoadNow", false)]
    public void NewLoad_RunsBesideTheOldOne(string call, bool isOldFirst)
    {
        Create("1:", workers: 2);
        Script(1, HoldAt(_gate));
        Script(1, HoldAt(_second));
        AssetHandle<Hero> old = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(old);
        Database.ProcessCompletions();

        AssetHandle<Hero> hero;
        if (call == "Load")
        {
            hero = Load(1);
            Database.ProcessCompletions();
            _second.WaitUntilHeld();
            (isOldFirst ? _gate : _second).Open();
            ProcessUntil(() => isOldFirst ? Database.CancelledCount == 0 : Database.GetState(hero) == AssetState.Loaded);
            Assert.Equal((isOldFirst ? AssetState.Loading : AssetState.Loaded, isOldFirst ? 0 : 1), (Database.GetState(hero), Database.CancelledCount));
        }
        else
        {
            _second.Open();
            if (isOldFirst)
            {
                _gate.Open();
                LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
            }

            hero = Database.LoadNow<Hero>(Id(1)).Value;
            Assert.Equal((AssetState.Loaded, 1), (Database.GetState(hero), Database.CancelledCount));
        }

        _gate.Open();
        _second.Open();
        ProcessUntil(() => Database.CancelledCount == 0 && Database.GetState(hero) == AssetState.Loaded);
        Database.ProcessCompletions();

        Assert.NotEqual(old, hero);
        (Hero released, AssetReleaseReason reason) = Assert.Single(_heroes.Released);
        Assert.Same(_heroes.Loaded[isOldFirst ? 0 : 1], released);
        Assert.Equal(AssetReleaseReason.Unloaded, reason);
        Assert.Same(_heroes.Loaded[isOldFirst ? 1 : 0], Database.Get(hero));
        Assert.Equal((1, 2), (Database.GetReferenceCount(hero), _heroes.CallCount));
    }

    [Fact]
    public void TwoCancelledLoadsOfOneAsset_EndByThemselves()
    {
        Create("1:2 2:", workers: 2);
        LoadGate[] gates = [_gate, _second];
        AssetHandle<Hero> dependency = Database.LoadNow<Hero>(Id(2)).Value;
        foreach (LoadGate gate in gates)
        {
            Script(1, HoldAt(gate));
            AssetHandle<Hero> hero = Load(1);
            Database.ProcessCompletions();
            gate.WaitUntilHeld();
            Database.Release(hero);
            Database.ProcessCompletions();
        }

        Assert.Equal((2, 3), (Database.CancelledCount, Database.GetReferenceCount(dependency)));
        Database.Release(dependency);
        _second.Open();
        ProcessUntil(() => Database.CancelledCount == 1);
        Assert.Equal([1], Released());
        Assert.Equal(1, Database.GetReferenceCount(dependency));
        _gate.Open();
        ProcessUntil(() => Database.CancelledCount == 0);

        Assert.Equal([1, 1, 2], Released());
        AssertReleasedOnce();
        Assert.Throws<StaleHandleException>(() => Database.GetState(dependency));
    }

    // It arrives while the call unloads asset 2, so after this call has taken the results. What the loader has left registered is
    // still called.
    [Fact]
    public void ArrivedBeforeTheSafePoint_IsNotPublished()
    {
        Create("1: 2:");
        bool isCalled = false;
        Script(1, (in AssetLoadContext context) =>
        {
            _ = context.CancellationToken.Register(() => isCalled = true);
            _gate.Hold();
            return null;
        });
        AssetHandle<Hero> other = Database.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        _onRelease = number =>
        {
            if (number == 2)
            {
                _gate.Open();
                LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
            }
        };
        Database.Release(other);
        Database.Release(hero);

        Database.ProcessCompletions();

        Assert.True(isCalled);
        Assert.Throws<StaleHandleException>(() => Database.GetState(hero));
        Assert.Equal([2], Released());
        AssetHandle<Hero> again = Load(1);
        Database.ProcessCompletions();
        Assert.Equal([2, 1], Released());
        Assert.Same(_heroes.Loaded[1], _heroes.Released[1].Asset);
        ProcessUntil(() => Database.GetState(again) == AssetState.Loaded);
        Assert.Equal(2, _heroes.Released.Count);
        Assert.Empty(_log.Entries);
    }

    // The new load of asset 1 is queued behind the old one, and arrives with it. Both depend on asset 2.
    [Theory]
    [InlineData("the stream of the pack")]
    [InlineData("the log")]
    public void ExceptionOfACancelledLoad_ReachesTheCaller(string cause)
    {
        Create("1:2 2:", sink: _fullLog);
        AssetHandle<Hero> dependency = Database.LoadNow<Hero>(Id(2)).Value;
        NotSupportedException unread = new("no reads today");
        bool isFirst = true;
        if (cause == "the log")
        {
            Script(1, (in AssetLoadContext _) =>
            {
                _gate.Hold();
                throw new TimeoutException("not ready");
            });
        }
        else
        {
            _stream!.BeforeRead = (_, _) =>
            {
                if (isFirst)
                {
                    isFirst = false;
                    _gate.Hold();
                    throw unread;
                }
            };
        }

        AssetHandle<Hero> old = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(old);
        Database.ProcessCompletions();
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.Open();
        LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 2);

        Exception? thrown = Xunit.Record.Exception(Database.ProcessCompletions);

        Assert.Same(cause == "the log" ? Assert.Single(_fullLog.Thrown) : unread, thrown);
        Assert.Equal((AssetState.Loading, 0), (Database.GetState(hero), Database.CancelledCount));

        // The game's reference and that of the new load. The old one has let go.
        Assert.Equal(2, Database.GetReferenceCount(dependency));
        Database.ProcessCompletions();
        Assert.Equal((AssetState.Loaded, 1), (Database.GetState(hero), Database.GetReferenceCount(hero)));
        Assert.Empty(_heroes.Released);
    }

    // The loader of asset 1 has registered two callbacks. The one of 2 has none, and 3 is loaded.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ThrowingCallback_IsLogged(bool logThrows)
    {
        Create("1: 2: 3:", workers: 2, sink: logThrows ? _fullLog : _log);
        CancellationToken token = default;
        Script(1, RegisterTwoThatThrow);
        Script(2, (in AssetLoadContext context) =>
        {
            token = context.CancellationToken;
            _gate.Hold();
            return null;
        });
        AssetHandle<Hero>[] heroes = [Load(1), Load(2), Database.LoadNow<Hero>(Id(3)).Value];
        Database.ProcessCompletions();
        _gate.WaitUntilHeld(2);
        Array.ForEach(heroes, Database.Release);

        if (logThrows)
        {
            Exception? thrown = Xunit.Record.Exception(Database.ProcessCompletions);
            Assert.Same(Assert.Single(_fullLog.Thrown), thrown);
            Assert.Throws<StaleHandleException>(() => Database.GetState(heroes[0]));
            Assert.Equal((AssetState.Loading, AssetState.Loaded, 1), (Database.GetState(heroes[1]), Database.GetState(heroes[2]), Database.CancelledCount));
        }

        Database.ProcessCompletions();

        Assert.All(heroes, hero => Assert.Throws<StaleHandleException>(() => Database.GetState(hero)));
        Assert.True(token.IsCancellationRequested);
        Assert.Equal([3], Released());
        if (!logThrows)
        {
            AssertCallbacksLogged(Assert.Single(_log.Entries));
        }

        _gate.Open();
        ProcessUntil(() => Database.CancelledCount == 0);
        Assert.Equal([1, 2, 3], Released().Order());
        AssertReleasedOnce();
    }

    // It waits until the loader's thread has handed the load back, for which that one needs the lock of the workers.
    [Fact]
    public void Callback_CanWaitForTheLoader()
    {
        Create("1:");
        Thread? caller = null;
        Script(1, (in AssetLoadContext context) =>
        {
            _ = context.CancellationToken.Register(() =>
            {
                caller = Thread.CurrentThread;
                _gate.Open();
                LoadGate.WaitUntil(() => Database.Workers!.ArrivedCount == 1);
            });
            _gate.Hold();
            return null;
        });
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(hero);

        Database.ProcessCompletions();

        Assert.Same(Thread.CurrentThread, caller);
        Assert.Empty(_log.Entries);
        Assert.Equal((1, 1), (Database.CancelledCount, Database.Workers!.ArrivedCount));
        Database.ProcessCompletions();
        Assert.Equal([1], Released());
    }

    // The loader of asset 1, which depends on 2, returns only once its token is cancelled; for the last of these, that happens
    // before Dispose, which then has to wait. Asset 3 is queued.
    [Theory]
    [InlineData("wanted")]
    [InlineData("released")]
    [InlineData("cancelled")]
    public void Dispose_CancelsAndWaits(string before)
    {
        Create("1:2 2: 3:");
        bool wasCancelled = false;
        Script(1, (in AssetLoadContext context) =>
        {
            _gate.Hold();
            wasCancelled = context.CancellationToken.WaitHandle.WaitOne(_limit);
            if (before == "cancelled")
            {
                _second.Hold();
            }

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

        Thread? opener = null;
        if (before == "cancelled")
        {
            Database.ProcessCompletions();
            Assert.Equal(1, Database.CancelledCount);
            _second.WaitUntilHeld();
            opener = _second.OpenOnceThisThreadWaits();
        }

        Database.Dispose();

        opener?.Join();
        Assert.True(wasCancelled);
        Assert.False(worker.IsAlive);
        Assert.Equal([2, 1], Calls());
        Assert.Equal([1, 2], Released());
        Assert.All(_heroes.Released, released => Assert.Equal(AssetReleaseReason.DatabaseDisposed, released.Reason));
        Assert.Empty(_log.Entries);
        Assert.Equal(0, Database.CancelledCount);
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

    [Fact]
    public void FramesWithACancelledLoad_DoNotAllocate()
    {
        const int Rounds = 1_000;
        Create("1:2 2:");
        Script(1, HoldAt(_gate));
        _ = Database.LoadNow<Hero>(Id(2)).Value;
        AssetHandle<Hero> hero = Load(1);
        Database.ProcessCompletions();
        _gate.WaitUntilHeld();
        Database.Release(hero);
        Process(Rounds);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Process(Rounds);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal((0, 1), (allocated, Database.CancelledCount));

        void Process(int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                Database.ProcessCompletions();
            }
        }
    }

    private static int Number(string id) => int.Parse(id[^12..], CultureInfo.InvariantCulture);

    private static LoadScript HoldAt(LoadGate gate) => (in AssetLoadContext _) =>
    {
        gate.Hold();
        return null;
    };

    // A loader's callbacks run while the database calls the loader, as far as its rules are concerned.
    private static void AssertCallbacksLogged(string line)
    {
        Assert.StartsWith($"Error Assets: Asset {Id(1)}: ", line, StringComparison.Ordinal);
        Assert.Contains(typeof(TestLoader).ToString(), line, StringComparison.Ordinal);
        Assert.Contains("AssetDatabase.ProcessCompletions was called by a loader", line, StringComparison.Ordinal);
        Assert.Contains(typeof(TextlessException).ToString(), line, StringComparison.Ordinal);
    }

    private Result<Hero>? RegisterTwoThatThrow(in AssetLoadContext context)
    {
        _ = context.CancellationToken.Register(() => throw new TextlessException(TextlessException.Throws, TextlessException.Throws));
        _ = context.CancellationToken.Register(Database.ProcessCompletions);
        _gate.Hold();
        return null;
    }

    private void Script(int number, LoadScript script)
    {
        if (!_scripts.TryGetValue(number, out Queue<LoadScript>? scripts))
        {
            _scripts.Add(number, scripts = []);
        }

        scripts.Enqueue(script);
    }

    // Each part of the graph between bars is a pack of its own. The stream is that of the first.
    private void Create(
        string assets, int workers = 1, AssetLoaderTraits traits = default, PackCompression compression = PackCompression.None, ILogSink? sink = null)
    {
        _logger = new Logger(new LoggerOptions { Sinks = [sink ?? _log] });
        _heroes = new TestLoader("hero")
        {
            TraitsToGive = traits,
            OnRelease = (hero, _) =>
            {
                _releasing.Add(Thread.CurrentThread);
                _onRelease?.Invoke(Number(hero.Name));
            },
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
        foreach (string part in assets.Split('|'))
        {
            TrackingStream stream = new(PackWriter.Write([.. ReadPack(part).Select(entry => entry with { Content = new byte[40], Compression = compression })]));
            _stream ??= stream;
            _packs.Add(AssetPack.Open(stream, string.Create(CultureInfo.InvariantCulture, $"pack {_packs.Count}")).Value);
            _created.MountPack(_packs[^1]).ThrowIfFailed();
        }
    }

    private AssetHandle<Hero> Load(int number) => Database.Load<Hero>(Id(number)).Value;

    private void ProcessUntil(Func<bool> condition) => LoadGate.WaitUntil(condition, Database.ProcessCompletions);

    private IEnumerable<int> Calls() => _heroes.Calls.Select(call => Number(call.Id.ToString()));

    private IEnumerable<int> Released() => _heroes.Released.Select(released => Number(released.Asset.Name));

    // Two heroes of one asset are equal, so this compares the objects.
    private void AssertReleasedOnce()
    {
        Assert.Equal(_heroes.Loaded.Count, _heroes.Released.Count);
        Assert.True(_heroes.Released.Select(released => released.Asset).ToHashSet(ReferenceEqualityComparer.Instance).SetEquals(_heroes.Loaded));
    }
}
