using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>
/// Counting the references to assets, the call a game makes once a frame, and unloading the assets that have none left.
/// </content>
public sealed partial class AssetDatabase
{
    // The assets without references, in the order in which they lost their last one. A record brings its own node, so
    // giving the last reference back, and taking a revived asset out again, neither allocates nor searches.
    private readonly LinkedList<AssetRecord> _pending = new();

    // The assets that are gone although their load isn't, because a worker had it when they were to be unloaded. Each is in
    // here with the node it had in _pending, so it gets in without memory.
    private readonly LinkedList<AssetRecord> _cancelled = new();

    /// <summary>How many loads were cancelled and haven't come back yet.</summary>
    internal int CancelledCount => _cancelled.Count;

    /// <summary>Adds a reference to an asset, for one more user of its handle. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <remarks>
    /// Each reference, from here, <see cref="Load{T}(AssetId, AssetPriority)"/> or <see cref="LoadNow"/>, is given back
    /// with one call of <see cref="Release"/>. This can't bring back an asset that has no references left; a load does.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The asset has no references left, so the caller kept its handle past the last <see cref="Release"/>; or it has
    /// <see cref="int.MaxValue"/>, the most it can have; or a loader called this while the database is calling it. Nothing
    /// changes then.
    /// </exception>
    public void AddReference<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.AddReference");
        AssetRecord record = Find(handle);
        if (record.References == 0)
        {
            throw new InvalidOperationException(
                $"Asset {record.Id} has no references left, so none can be added: its handle was kept past the last Release.");
        }

        CountReference(record);
    }

    /// <summary>
    /// Gives one reference to an asset back. An asset without references is unloaded by the next
    /// <see cref="ProcessCompletions"/>, also when it hasn't loaded yet. Allocates nothing.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <remarks>
    /// Until that call the asset's handle still works, and a load of the asset brings it back: it returns the same handle,
    /// and the asset isn't unloaded. An asset whose load hasn't started by that call isn't read any more, unless another one
    /// depends on it; until then, a free worker can still start it. One that waits for its dependencies is never read. When a
    /// worker has it, that call cancels the load.
    /// <para/>
    /// The handles that a group returns aren't released with this, because their references are the group's
    /// (<see cref="AssetGroup"/>).
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The asset has no references left, or only those of assets that depend on it, so this is one call too many; or a
    /// loader called this while the database is calling it. Nothing changes then.
    /// </exception>
    public void Release<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.Release");
        GiveCallersReference(Find(handle));
    }

    /// <summary>
    /// Gets how many references an asset has: its loads and the references added to it, less the ones given back, and one
    /// for each asset that depends on it, from the moment that one's load is looked up until it's unloaded or its load
    /// has failed. A cancelled load holds its references until <see cref="ProcessCompletions"/> takes its result.
    /// With an <see cref="AssetDatabaseOptions.WorkerCount"/> of 0, an asset that waits gives its references back when what it
    /// was looked up for fails, and takes them again in its own turn if it's queued itself. With workers, one that nothing
    /// refers to any more gives them back once it no longer has to wait. Allocates nothing.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>The count; 0 for an asset that is about to be unloaded (<see cref="Release"/>).</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public int GetReferenceCount<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.GetReferenceCount");
        return Find(handle).References;
    }

    /// <summary>
    /// Takes the results that have arrived from the worker threads, hands them what is queued
    /// (<see cref="Load{T}(AssetId, AssetPriority)"/>), and then unloads the assets that have no references left, in the
    /// order in which they lost their last one. Call it once a frame, at a point where nothing uses the object of an asset
    /// it has released.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This never waits for a worker: a result that arrives during the call is taken by the next one. Taking results also makes
    /// room for the loads that wait for <see cref="AssetDatabaseOptions.MaxInFlightBytes"/>. A loader that runs on
    /// the owner thread (<see cref="AssetLoadThread.OwnerThread"/>) is called here, with the bytes that a worker has read. An
    /// asset is <see cref="AssetState.Loaded"/> or <see cref="AssetState.Failed"/> once its result is taken; one whose source
    /// was imported (<see cref="AssetDatabaseOptions.Importer"/>) is loaded only with the result after that. When it has
    /// failed, so has everything that waits for it. Then the assets whose dependencies are loaded now, and those queued since
    /// the last call, are handed over: the ones of a higher priority first, each after what it depends on. A load since the
    /// last call also raises what was handed over before and hasn't been started
    /// (<see cref="Load{T}(AssetId, AssetPriority)"/>).
    /// </para>
    /// <para>
    /// When a request fails, an asset that was looked up for it and still waits lets go of its own dependencies if nothing
    /// else needs it (<see cref="GetReferenceCount"/>), and an error whose text can't be made has a fixed one
    /// (<see cref="GetError"/>).
    /// </para>
    /// <para>
    /// With an <see cref="AssetDatabaseOptions.WorkerCount"/> of 0, the loads run inside this call, on the calling thread,
    /// whatever the loaders' <see cref="AssetLoaderTraits.Thread"/>. One call completes them all.
    /// </para>
    /// <para>
    /// An asset without references isn't read when no worker has started it by this call, unless another one depends on it:
    /// its handle is freed with the unloads. When a worker has it, or its result has just arrived, its handle is freed too,
    /// and its load is cancelled (<see cref="AssetLoadContext.CancellationToken"/>).
    /// </para>
    /// <para>
    /// Nothing comes of a cancelled load. The call that takes its result logs no error for it, calls no loader but to release
    /// an object that was made all the same, with <see cref="AssetReleaseReason.Unloaded"/>, and then gives back the load's
    /// references to the assets it depends on. Until then these stay loaded, and its pack can't be unmounted. A load of the
    /// asset after it was cancelled is a new one, with another handle, and can run at the same time as the old one.
    /// </para>
    /// <para>
    /// An exception that gets out of a load, from the pack's own stream or from a log call, reaches the caller of the call
    /// that takes the result, whether the asset still has references or not: that asset has failed then, and so has
    /// everything that waits for it. The next call goes on with the ones after that and with the unloads. One that came with a
    /// cancelled load reaches that caller too, and has nothing to do with a newer load of the same asset.
    /// </para>
    /// <para>
    /// Unloading an asset releases its object through its loader, with <see cref="AssetReleaseReason.Unloaded"/>, then ends
    /// its content source (<see cref="AssetLoadContext.Content"/>), and then frees its handle. Until then the handle works,
    /// also inside that <see cref="IAssetLoader{T}.Release"/>. Afterwards every copy of it is stale, and a load reads the
    /// asset again and gives it another handle. An asset that has failed has no object, so no loader is called for it.
    /// </para>
    /// <para>
    /// Then the asset gives back its references to the assets it depends on. One that has no other is unloaded in the same
    /// call, after the ones that waited already.
    /// </para>
    /// <para>
    /// An exception from a loader's <c>Release</c>, or from what a loader or the importer has registered with a token that is
    /// cancelled here, is logged as an error. Its asset is unloaded all the same, and so are the ones after it. When the log
    /// call throws too, as it does when a log sink runs out of memory, that exception reaches the caller: the asset is still
    /// unloaded, and the next call unloads the ones after it.
    /// </para>
    /// <para>With no result, nothing queued and nothing to unload, this allocates nothing, however much is on its way.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="InvalidOperationException">Called by a loader, while the database is calling it.</exception>
    public void ProcessCompletions()
    {
        ThrowIfUnchangeable("AssetDatabase.ProcessCompletions");
        _loaderRuns = true;
        try
        {
            if (Workers is null)
            {
                RunQueue();
            }
            else
            {
                TakeResults(Workers);
                LookUpQueue();
                HandOver();
            }

            // No loader can change the list while it is walked.
            while (_pending.First is LinkedListNode<AssetRecord> first)
            {
                AssetRecord record = first.Value;
                if (record.Load is AssetLoad load && !Workers!.TryDrop(load))
                {
                    // A worker has it, or has just handed it back. TakeCancelled does the rest.
                    Forget(record);
                    _cancelled.AddLast(first);
                    Cancel(record, load);
                    continue;
                }

                try
                {
                    ReleaseObject(record, AssetReleaseReason.Unloaded);
                }
                finally
                {
                    // Also when an exception gets out: a load would otherwise give out the released object.
                    Forget(record);

                    // One that has no reference left goes to the end of this list.
                    LetGoOfDependencies(record);
                }
            }
        }
        finally
        {
            // It would keep the last request's objects alive after their unload.
            _needed.Clear();
            _loaderRuns = false;
        }
    }

    // Cancels a load that a worker has. It is cancelled also when this throws, which only a log call does.
    private void Cancel(AssetRecord record, AssetLoad load)
    {
        try
        {
            load.Cancel();
        }
        catch (AggregateException thrown)
        {
            // Each by itself, because the text of one can throw, and the others would go with it.
            string texts = string.Join(Environment.NewLine, thrown.InnerExceptions.Select(ExceptionText.Full));
            string owner = record.Import is null && _sources.ContainsKey(record.Id) ? "importer" : $"loader {record.Loader.LoaderType}";
            _log.Error($"Asset {record.Id}: what its {owner} registered with the cancellation token threw; the load is cancelled all the same: {texts}");
        }
    }

    // Ends a cancelled load that has come back. Its asset is gone, so there is nothing to publish, whatever came of it.
    private void TakeCancelled(AssetRecord record, AssetLoad load)
    {
        _cancelled.Remove(record.Pending);
        try
        {
            if (load.Exception is not null)
            {
                ExceptionDispatchInfo.Throw(load.Exception);
            }

            Keep(record, load);
            ReleaseObject(record, AssetReleaseReason.Unloaded);
        }
        finally
        {
            // Only now, because the loader could read them until it returned.
            LetGoOfDependencies(record);
            load.Cancellation!.Dispose();
            Workers!.GiveBytesBack(load);
        }
    }

    // Takes a reference to an asset, which may have none and wait for its unload.
    private void TakeReference(AssetRecord record)
    {
        if (record.Pending.List is not null)
        {
            _pending.Remove(record.Pending);
        }

        CountReference(record);
    }

    // Gives back a reference that a game or a group took, when there can be one.
    private void GiveCallersReference(AssetRecord record)
    {
        if (record.References == record.HeldReferences)
        {
            // Without this check, a dependency could be unloaded while a loaded asset uses it.
            string left = record.References == 0 ? "no references left" : "only the references of assets that depend on it left";
            throw new InvalidOperationException(
                $"Asset {record.Id} has {left}, so none can be released: Release was called more often than its references were taken.");
        }

        GiveReference(record);
    }

    // Gives a reference back. An asset without references waits for its unload.
    private void GiveReference(AssetRecord record)
    {
        record.References--;
        if (record.References == 0)
        {
            _pending.AddLast(record.Pending);
        }
    }

    // Takes a reference to an asset for one that depends on it.
    private void Hold(AssetRecord dependency)
    {
        TakeReference(dependency);
        dependency.HeldReferences++;
    }

    // Gives back a reference that Hold took.
    private void LetGo(AssetRecord dependency)
    {
        dependency.HeldReferences--;
        GiveReference(dependency);
    }

    // Counts one more reference to an asset, which may have none yet.
    private static void CountReference(AssetRecord record)
    {
        ThrowIfFull(record);
        record.References++;
    }

    private static void ThrowIfFull(AssetRecord record)
    {
        if (record.References == int.MaxValue)
        {
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture,
                $"Asset {record.Id} has {int.MaxValue} references, the most an asset can have, so none can be added."));
        }
    }

    // Gives an asset's object back to its loader, and then ends its content source. An asset that isn't loaded has neither.
    private void ReleaseObject(AssetRecord record, AssetReleaseReason reason)
    {
        if (record.Asset is null || record.IsReleased)
        {
            return;
        }

        record.IsReleased = true;
        try
        {
            record.Loader.Release(record.Asset, reason);
        }
#pragma warning disable CA1031 // One loader's bug must not keep the other assets from being released (docs/design/assets.md section 3): any exception is logged instead.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _log.Error($"Asset {record.Id}: its loader {record.Loader.LoaderType} threw while releasing it; the other assets are still released: {ExceptionText.Full(exception)}");
        }
        finally
        {
            // After the object, which may read from it until it's released. Also when the log call throws.
            record.Content?.Release();
        }
    }

    // Releases every loaded asset, the last loaded first, whether it has references or not. So each comes before what it
    // depends on.
    private void ReleaseAll()
    {
        ExceptionDispatchInfo? first = null;
        if (Workers is not null)
        {
            // In this order, because a worker whose load ends early would take the next one.
            Workers.StopStarting();
            foreach (AssetRecord record in _assets.Values.Where(record => record.Load is not null))
            {
                Try(() => Cancel(record, record.Load!));
            }

            // What was never published depends on what was, so it counts as loaded last. An exception that came with a load
            // goes with it.
            Workers.Stop();
            while (Workers.TryTakeArrived(out AssetLoad? load))
            {
                Keep(load.Record!, load);
                load.Cancellation!.Dispose();
                Workers.GiveBytesBack(load);
            }
        }

        foreach (AssetRecord record in _assets.Values.Concat(_cancelled).OrderByDescending(record => record.LoadNumber))
        {
            Try(() => ReleaseObject(record, AssetReleaseReason.DatabaseDisposed));
        }

        // A disposed database that is still referenced keeps no object alive.
        _records.Clear();
        _assets.Clear();
        _pending.Clear();
        _cancelled.Clear();
        _queue.Clear();
        _ready.Clear();
        _needed.Clear();
        first?.Throw();

        void Try(Action step)
        {
            try
            {
                step();
            }
#pragma warning disable CA1031 // A disposed database can't be disposed again, so the other objects would never be released: the first exception is thrown once they are.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                first ??= ExceptionDispatchInfo.Capture(exception);
            }
        }
    }
}
