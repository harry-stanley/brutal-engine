using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>
/// The scheduler of queued loads. It looks a request up once: every asset that the request needs and that isn't loaded holds
/// its dependencies from then on, and waits for the ones that aren't loaded either. An asset that waits for none can run.
/// </content>
public sealed partial class AssetDatabase
{
    // What can run, by its turn: by priority, then the requests in the order in which they were made, and the assets of one in
    // that of the walk. It can also have assets that LoadNow loaded meanwhile, or that are gone, and has one that was raised
    // twice.
    private readonly PriorityQueue<AssetRecord, (int Priority, long Number, long Place)> _ready = new();

    // What fails because of another asset, by its place, so each one comes after what it depends on.
    private readonly PriorityQueue<AssetRecord, long> _failing = new();

    // The assets of the request that was looked up last, in the order of the walk. The request is the last one.
    private readonly List<AssetRecord> _needed = [];

    // What Raise has raised so far.
    private readonly List<AssetRecord> _raised = [];

    // While the results that have arrived are taken. What waits for a failed asset fails after the last of them, so of
    // several failed ones the lowest id counts, whichever arrived first.
    private bool _takesResults;

    // For an asset whose failure can't be made. It exists beforehand, so it takes no memory then.
    private readonly AssetFailure _unmade = new(new EngineError(
        ErrorKind.Unspecified, "it failed to load, and then the text of its error couldn't be made, as when memory runs out"));

    private long _nextPlace = 1;

    /// <summary>
    /// The worker threads; <see langword="null"/> with a <see cref="AssetDatabaseOptions.WorkerCount"/> of 0, when the owner
    /// thread runs everything.
    /// </summary>
    internal AssetWorkers? Workers { get; }

    /// <summary>Called before the failure of an asset is made. Tests throw from it, as if memory had run out.</summary>
    internal Action? BeforeFailure { get; set; }

    // Loads everything that is queued, one request after the other. Each is taken off first, so this ends whatever becomes
    // of it.
    private void RunQueue()
    {
        while (_queue.TryTake(out AssetRecord? next, out (int Priority, long Number) rank))
        {
            // One that the game has released is on the pending list, unless a later request depends on it and loads it.
            if (next.References > 0)
            {
                RunRequest(next, rank);
            }
        }
    }

    // Loads a queued asset after everything it needs. It is loaded or has failed afterwards, also when this throws.
    private void RunRequest(AssetRecord request, (int Priority, long Number) rank)
    {
        try
        {
            LookUp(request, rank);
            while (request.State == AssetState.Loading && _ready.TryDequeue(out AssetRecord? next, out _))
            {
                Start(next, workers: null);
            }
        }
        finally
        {
            // When the request failed, the others aren't needed for it. One that is queued itself has its own turn.
            _ready.Clear();
            foreach (AssetRecord rest in _needed)
            {
                if (rest.State == AssetState.Loading)
                {
                    LetGoOfDependencies(rest);
                }
            }
        }
    }

    // Takes the results that have arrived. One that arrives during this waits for the next call, so this always ends.
    private void TakeResults(AssetWorkers workers)
    {
        _takesResults = true;
        try
        {
            for (int count = workers.ArrivedCount; count > 0 && workers.TryTakeArrived(out AssetLoad? load); count--)
            {
                if (load.IsCancelled)
                {
                    TakeCancelled(load.Record!, load);
                }
                else
                {
                    TakeResult(load.Record!, load, isWanted: false);
                }
            }
        }
        finally
        {
            _takesResults = false;
            FailWaiting();
        }
    }

    // Takes a load that has come back. Its asset is loaded or has failed afterwards, also when this throws. Only one without
    // references whose loader runs here isn't: its loader isn't called, unless LoadNow wants the asset.
    private void TakeResult(AssetRecord record, AssetLoad load, bool isWanted)
    {
        record.Load = null;
        try
        {
            if (load.Imported is ImportedContent content)
            {
                TakeImport(record, content);
                return;
            }

            // The loader would be given what is lost.
            bool isLost = HasLostDependency(record);
            if (!isLost && (isWanted || record.References > 0))
            {
                load.CallLoader();
            }

            if (load.IsOpen && !isLost)
            {
                // The next unloads drop it. What needs it before that has to look it up again.
                LetGoOfDependencies(record);
            }
            else
            {
                Publish(record, load);
            }
        }
        catch (Exception exception)
        {
            Fail(record, FailureOf(record.Id, exception));
            throw;
        }
        finally
        {
            // Last, because until here the content may still be there.
            load.Cancellation!.Dispose();
            Workers!.GiveBytesBack(load);
        }
    }

    // Looks up everything that is queued.
    private void LookUpQueue()
    {
        while (_queue.TryTake(out AssetRecord? next, out (int Priority, long Number) rank))
        {
            if (next.References == 0)
            {
                continue;
            }

            if (next.IsLookedUp)
            {
                // It waits, is on its way, or is in _ready. This is a later load of it, or it was looked up for another request.
                Raise(next, rank);
            }
            else
            {
                LookUp(next, rank);
            }
        }
    }

    // Counts one more request for an asset that was looked up before: the asset and everything it waits for get the request's
    // priority and number, where these are better than their own. An asset for which neither is ends the walk there: whatever it
    // waits for has them too, because nothing is ever behind what needs it. So each asset is visited once.
    private void Raise(AssetRecord record, (int Priority, long Number) rank)
    {
        if (!IsBehind(record, rank))
        {
            return;
        }

        // First, because a raise that stopped half way would leave assets behind what needs them. Each asset gets one more entry
        // in one of the two queues, and in _ready those that still wait have their own to come.
        _raised.EnsureCapacity(_records.Count);
        _ready.EnsureCapacity(_ready.Count + (2 * _records.Count));
        Workers?.ReserveRaises(_records.Count);

        RaiseAlone(record, rank);
        for (int i = 0; i < _raised.Count; i++)
        {
            foreach (AssetRecord dependency in _raised[i].Dependencies)
            {
                if (IsBehind(dependency, rank))
                {
                    RaiseAlone(dependency, rank);
                }
            }
        }

        _raised.Clear();
    }

    private static bool IsBehind(AssetRecord record, (int Priority, long Number) rank) =>
        record.State == AssetState.Loading && (rank.Priority < record.Rank.Priority || rank.Number < record.Rank.Number);

    private void RaiseAlone(AssetRecord record, (int Priority, long Number) rank)
    {
        record.Rank = (Math.Min(rank.Priority, record.Rank.Priority), Math.Min(rank.Number, record.Rank.Number));
        _raised.Add(record);

        // Its older entry is passed over later: the asset has a load by then, or the load was started.
        if (record.Load is AssetLoad load)
        {
            Workers!.Raise(load, record.Turn);
        }
        else if (record.WaitsFor == 0)
        {
            _ready.Enqueue(record, record.Turn);
        }
    }

    // Hands what can run over to the workers.
    private void HandOver()
    {
        while (_ready.TryDequeue(out AssetRecord? next, out _))
        {
            HandOver(next);
        }
    }

    private void HandOver(AssetRecord record)
    {
        if (!record.IsLookedUp || record.State != AssetState.Loading || record.WaitsFor > 0 || record.Load is not null)
        {
            return;
        }

        if (record.References > 0)
        {
            Start(record, Workers);
            return;
        }

        // It's never read: the next unloads drop it. What needs it before that has to look it up again.
        LetGoOfDependencies(record);
    }

    // Looks up a request: finds everything it needs that isn't loaded, and what of that can run. When this throws, the
    // request has failed, and the others are as they were, or raised. After its import, an asset is looked up once more, like a
    // request, and what is needed for the request before it still is.
    private void LookUp(AssetRecord request, (int Priority, long Number) rank, bool isImported = false)
    {
        if (!isImported)
        {
            _needed.Clear();
        }

        int first = _needed.Count;
        try
        {
            DependencyWalk.Plan plan = FindLoads(request.Id, isLookup: true, isImported);
            if (plan.Problem is not null)
            {
                Fail(request, plan.Problem);
                return;
            }

            // First, so that neither queue can run out of memory when results are taken, also when this throws further on. Until
            // the next lookup, each asset that waits already or is looked up here gets into each queue at most once. Raise makes
            // the room for what it adds.
            _ready.EnsureCapacity(_ready.Count + _records.Count + plan.Assets.Count);
            _failing.EnsureCapacity(_records.Count + plan.Assets.Count);
            foreach (AssetId id in plan.Assets)
            {
                AssetRecord record = TryGetRecord(id, out AssetRecord? known) ? known : Add(id);
                if (record.IsLookedUp)
                {
                    // It waits already.
                    continue;
                }

                _needed.Add(record);
                Wait(record);
                record.Rank = rank;
                if (record.WaitsFor == 0)
                {
                    _ready.Enqueue(record, record.Turn);
                }
            }

            // What was looked up before, for another request, wasn't added.
            foreach (AssetRecord record in _needed.Skip(first))
            {
                foreach (AssetRecord dependency in record.Dependencies)
                {
                    Raise(dependency, rank);
                }
            }

            if (isImported)
            {
                MoveWaitersBehind(request);
            }
        }
        catch (Exception exception)
        {
            // The request isn't queued any more, so nothing would ever load it.
            foreach (AssetRecord record in _needed.Skip(first))
            {
                LetGoOfDependencies(record);
            }

            Fail(request, FailureOf(request.Id, exception));
            throw;
        }
    }

    // Finds what to load for an asset that is neither loaded nor failed, or why it can't be loaded. A lookup leaves out what
    // was looked up before.
    private DependencyWalk.Plan FindLoads(AssetId id, bool isLookup, bool isImported = false)
    {
        // Nothing is loaded for an asset whose own content is certain to be refused.
        CatalogueEntry source = Find(id);
        return CheckContent(id, source, _loaders[source.Kind]).TryGetError(out EngineError refused)
            ? new DependencyWalk.Plan([], []) { Problem = new AssetFailure(refused) }
            : DependencyWalk.Find(id, new Catalogue(this, isLookup, isImported));
    }

    // Makes an asset hold its dependencies, and wait for those that aren't loaded. When this throws, it does neither.
    private void Wait(AssetRecord record)
    {
        ReadOnlySpan<AssetId> ids = DependenciesOf(record.Id);
        var dependencies = new AssetRecord[ids.Length];
        var waits = new LinkedListNode<AssetRecord>[ids.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            dependencies[i] = _assets[ids[i]];
            ThrowIfFull(dependencies[i]);
            waits[i] = new LinkedListNode<AssetRecord>(record);
        }

        for (int i = 0; i < ids.Length; i++)
        {
            Hold(dependencies[i]);
            if (dependencies[i].State == AssetState.Loading)
            {
                dependencies[i].Waiters.AddLast(waits[i]);
                record.WaitsFor++;
            }
        }

        record.Dependencies = dependencies;
        record.Waits = waits;
        record.Place = _nextPlace++;
    }

    // Undoes Wait, for an asset that isn't loaded.
    private void LetGoOfDependencies(AssetRecord record)
    {
        foreach (LinkedListNode<AssetRecord> wait in record.Waits)
        {
            wait.List?.Remove(wait);
        }

        foreach (AssetRecord dependency in record.Dependencies)
        {
            LetGo(dependency);
        }

        record.Place = 0;
        record.WaitsFor = 0;
        record.Waits = [];
        record.Dependencies = [];
    }

    // Loads an asset that holds its dependencies and waits for none, or hands it over to the workers, if there are any given.
    // Without them it is loaded or has failed afterwards. When this throws, it has failed.
    private void Start(AssetRecord record, AssetWorkers? workers)
    {
        try
        {
            // First, because its own content is looked at only once nothing it needs is missing.
            if (HasLostDependency(record))
            {
                Fail(record, FailureOfDependant(record));
                return;
            }

            CatalogueEntry source = Find(record.Id);
            if (CheckContent(record.Id, source, record.Loader).TryGetError(out EngineError refused))
            {
                Fail(record, new AssetFailure(refused));
                return;
            }

            SourceLoad? from = source.Source is SourceAsset asset ? new SourceLoad(record.Id, asset, _importer!, record.Import) : null;
            AssetLoad load = new(source.Pack, source.Index, record.Loader, new LoadedDependencies(record.Dependencies), _log, from)
            {
                Record = record,
                Cancellation = workers is null ? null : new CancellationTokenSource(),
            };
            if (workers is not null)
            {
                workers.Post(load, record.Turn);
                record.Load = load;
                return;
            }

            Read(load);
            if (load.Imported is ImportedContent content)
            {
                TakeImport(record, content);
                return;
            }

            load.CallLoader();
            Publish(record, load);
        }
        catch (Exception exception)
        {
            Fail(record, FailureOf(record.Id, exception));
            throw;
        }
    }

    // Reads the content of a load on this thread, which imports a source, and never throws.
    private void Read(AssetLoad load)
    {
        _importerRuns = load.IsImport;
        load.Read();
        _importerRuns = false;
    }

    // Takes what came of a load into the database.
    private void Publish(AssetRecord record, AssetLoad load)
    {
        if (load.Exception is not null)
        {
            ExceptionDispatchInfo.Throw(load.Exception);
        }

        // The loader's own call can have found the device lost, or a worker was given an object that was lost after that.
        // Before the asset's own error, which can come of just that.
        if (HasLostDependency(record))
        {
            FailLost(record, load);
            return;
        }

        if (load.Error is EngineError error)
        {
            BeforeFailure?.Invoke();
            Fail(record, new AssetFailure(error));
            return;
        }

        // Nothing from here on can throw, so the object can't be lost.
        Keep(record, load);
        CountCompleted();
        record.Waits = [];
        LoadQueue.Remove(record);
        foreach (AssetRecord waiter in record.Waiters)
        {
            waiter.WaitsFor--;
            if (waiter.WaitsFor == 0)
            {
                _ready.Enqueue(waiter, waiter.Turn);
            }
        }

        record.Waiters.Clear();
    }

    private void Keep(AssetRecord record, AssetLoad load)
    {
        record.Content = load.Content;
        record.LoadNumber = _loadNumber++;
        record.Asset = load.Asset;
        record.Import = null;
    }

    // Makes an asset a failed one, for good, and with it all that wait for it, directly or not. Does nothing for one that is
    // loaded or has failed. Never throws: an asset that stayed Loading here would never be loaded.
    private void Fail(AssetRecord record, AssetFailure failure)
    {
        if (record.State != AssetState.Loading)
        {
            return;
        }

        FailAlone(record, failure);
        if (!_takesResults)
        {
            FailWaiting();
        }
    }

    private void FailWaiting()
    {
        while (_failing.TryDequeue(out AssetRecord? waiter, out long place))
        {
            if (place != waiter.Place)
            {
                // Something it depends on was imported meanwhile, so it has another place.
                _failing.Enqueue(waiter, waiter.Place);
                continue;
            }

            FailAlone(waiter, FailureOfDependant(waiter));
        }
    }

    private void FailAlone(AssetRecord record, AssetFailure failure)
    {
        record.Failure = failure;
        record.Import = null;
        CountCompleted();
        CountFailed(record);
        LoadQueue.Remove(record);
        foreach (AssetRecord waiter in record.Waiters)
        {
            // Once, however many of its dependencies fail.
            if (waiter.WaitsFor > 0)
            {
                waiter.WaitsFor = 0;
                _failing.Enqueue(waiter, waiter.Place);
            }
        }

        record.Waiters.Clear();
        LetGoOfDependencies(record);
    }

#pragma warning disable CA1031 // These three make the failure of an asset, and whatever keeps them from it must not keep the asset from failing: it gets the one made beforehand.
    // The failure of an asset whose load threw.
    private AssetFailure FailureOf(AssetId id, Exception exception)
    {
        try
        {
            BeforeFailure?.Invoke();
            return new AssetFailure(new EngineError(
                ErrorKind.Unspecified, $"asset {id}: loading it threw: {ExceptionText.Message(exception)}"));
        }
        catch (Exception)
        {
            return _unmade;
        }
    }

    // The failure of an asset that has a failed dependency: of several, the one with the lowest id counts, as in the walk.
    private AssetFailure FailureOfDependant(AssetRecord record)
    {
        try
        {
            BeforeFailure?.Invoke();
            AssetRecord failed = Array.Find(record.Dependencies, dependency => dependency.State == AssetState.Failed)!;
            return failed.Failure!.Nest([failed.Id]);
        }
        catch (Exception)
        {
            return _unmade;
        }
    }

    // The failure of the asset that LoadNow was asked for, when one that it needs has failed.
    private AssetFailure FailureOfPlan(DependencyWalk.Plan plan, AssetId failed, AssetFailure failure)
    {
        try
        {
            BeforeFailure?.Invoke();
            return plan.Fail(failed, failure);
        }
        catch (Exception)
        {
            return _unmade;
        }
    }
#pragma warning restore CA1031
}
