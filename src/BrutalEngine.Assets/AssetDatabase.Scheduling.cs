using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>
/// The scheduler of queued loads. It looks a request up once: every asset that the request needs and that isn't loaded holds
/// its dependencies from then on, and waits for the ones that aren't loaded either. An asset that waits for none can run.
/// </content>
public sealed partial class AssetDatabase
{
    // What can run, by its place: the requests in the order of their lookups, and the assets of one in that of the walk.
    private readonly PriorityQueue<AssetRecord, long> _ready = new();

    // What fails because of another asset, by its place too, so each one comes after what it depends on. Used by Fail alone.
    private readonly PriorityQueue<AssetRecord, long> _failing = new();

    // The assets of the request that runs, in the order of the walk. The request is the last one.
    private readonly List<AssetRecord> _needed = [];

    // For an asset whose failure can't be made. It exists beforehand, so it takes no memory then.
    private readonly AssetFailure _unmade = new(new EngineError(
        ErrorKind.Unspecified, "it failed to load, and then the text of its error couldn't be made, as when memory runs out"));

    private long _nextPlace;

    /// <summary>Called before the failure of an asset is made. Tests throw from it, as if memory had run out.</summary>
    internal Action? BeforeFailure { get; set; }

    // Loads everything that is queued, one request after the other. Each is taken off first, so this ends whatever becomes
    // of it.
    private void RunQueue()
    {
        while (_queue.First is AssetRecord next)
        {
            LoadQueue.Remove(next);

            // One that the game has released is on the pending list, unless a later request depends on it and loads it.
            if (next.References > 0)
            {
                RunRequest(next);
            }
        }
    }

    // Loads a queued asset after everything it needs. It is loaded or has failed afterwards, also when this throws.
    private void RunRequest(AssetRecord request)
    {
        try
        {
            LookUp(request);
            while (request.State == AssetState.Loading && _ready.TryDequeue(out AssetRecord? next, out _))
            {
                LoadOne(next);
            }
        }
        catch (Exception exception) when (request.State == AssetState.Loading)
        {
            // The lookup threw. The request isn't queued any more, so nothing would ever load it.
            Fail(request, FailureOf(request.Id, exception));
            throw;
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

            _needed.Clear();
        }
    }

    private void LookUp(AssetRecord request)
    {
        DependencyWalk.Plan plan = FindLoads(request.Id);
        if (plan.Problem is not null)
        {
            Fail(request, plan.Problem);
            return;
        }

        foreach (AssetId id in plan.Assets)
        {
            AssetRecord record = TryGetRecord(id, out AssetRecord? known) ? known : Add(id);
            _needed.Add(record);
            Wait(record);
            if (record.WaitsFor == 0)
            {
                _ready.Enqueue(record, record.Place);
            }
        }

        // So that neither queue can run out of memory once something runs.
        _ready.EnsureCapacity(_needed.Count);
        _failing.EnsureCapacity(_needed.Count);
    }

    // Finds what to load for an asset that is neither loaded nor failed, or why it can't be loaded.
    private DependencyWalk.Plan FindLoads(AssetId id)
    {
        // Nothing is loaded for an asset whose own content is certain to be refused.
        CatalogueEntry source = _catalogue[id];
        return CheckContent(id, source, _loaders[source.Kind]).TryGetError(out EngineError refused)
            ? new DependencyWalk.Plan([], []) { Problem = new AssetFailure(refused) }
            : DependencyWalk.Find(id, new Catalogue(this));
    }

    // Makes an asset hold its dependencies, and wait for those that aren't loaded. When this throws, it does neither.
    private void Wait(AssetRecord record)
    {
        CatalogueEntry source = _catalogue[record.Id];
        ReadOnlySpan<AssetId> ids = source.Pack.GetDependencies(source.Index);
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

        record.WaitsFor = 0;
        record.Waits = [];
        record.Dependencies = [];
    }

    // Loads an asset that holds its dependencies and waits for none. It is loaded or has failed afterwards, also when this
    // throws.
    private void LoadOne(AssetRecord record)
    {
        try
        {
            CatalogueEntry source = _catalogue[record.Id];
            if (CheckContent(record.Id, source, record.Loader).TryGetError(out EngineError refused))
            {
                Fail(record, new AssetFailure(refused));
                return;
            }

            AssetLoad load = new(source.Pack, source.Index, record.Loader, new LoadedDependencies(record.Dependencies), _log);
            load.Read();
            load.CallLoader();
            Publish(record, load);
        }
        catch (Exception exception)
        {
            Fail(record, FailureOf(record.Id, exception));
            throw;
        }
    }

    // Takes what came of a load into the database.
    private void Publish(AssetRecord record, AssetLoad load)
    {
        if (load.Exception is not null)
        {
            ExceptionDispatchInfo.Throw(load.Exception);
        }

        if (load.Error is EngineError error)
        {
            BeforeFailure?.Invoke();
            Fail(record, new AssetFailure(error));
            return;
        }

        // Nothing from here on can throw, so the object can't be lost.
        record.Content = load.Content;
        record.LoadNumber = _loadNumber++;
        record.Asset = load.Asset;
        record.Waits = [];
        LoadQueue.Remove(record);
        foreach (AssetRecord waiter in record.Waiters)
        {
            waiter.WaitsFor--;
            if (waiter.WaitsFor == 0)
            {
                _ready.Enqueue(waiter, waiter.Place);
            }
        }

        record.Waiters.Clear();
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
        while (_failing.TryDequeue(out AssetRecord? waiter, out _))
        {
            FailAlone(waiter, FailureOfDependant(waiter));
        }
    }

    private void FailAlone(AssetRecord record, AssetFailure failure)
    {
        record.Failure = failure;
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
