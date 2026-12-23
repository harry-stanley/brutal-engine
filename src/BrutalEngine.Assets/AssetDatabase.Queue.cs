using System;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Queueing assets to be loaded, and the state of each.</content>
public sealed partial class AssetDatabase
{
    private readonly LoadQueue _queue = new();

    /// <summary>
    /// Queues an asset to be loaded, and returns its handle at once. The next <see cref="ProcessCompletions"/> loads it, after
    /// everything it depends on; until then its state (<see cref="GetState"/>) is <see cref="AssetState.Loading"/>.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object, as for <see cref="LoadNow"/>.</typeparam>
    /// <param name="id">The asset's id.</param>
    /// <param name="priority">
    /// Assets of a higher priority are loaded first, and those of one priority in the order in which they were queued. An
    /// asset that is queued already keeps its place and the priority it was queued with.
    /// </param>
    /// <returns>
    /// The asset's handle, the same one from every load of it, with one reference more; or one of the first three errors of
    /// <see cref="LoadNow"/>, with no reference. Any later failure is the asset's own: its state becomes
    /// <see cref="AssetState.Failed"/>, and <see cref="GetError"/> says why.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Each call that succeeds is paired with one <see cref="Release"/>, also when the asset then fails to load. An asset
    /// that is loaded isn't loaded again. One that has failed isn't either: it stays failed until it's unloaded, and the
    /// next load after that tries again.
    /// </para>
    /// <para>
    /// What the asset depends on is looked up when it is loaded, not here, so packs that are mounted or unmounted in between
    /// count. A dependency that isn't loaded by then is loaded right before the first asset that needs it, whatever its own
    /// priority; one that is queued at a higher priority has had its own turn already.
    /// </para>
    /// <para>This reads nothing from a pack. Allocates for an asset that has no handle yet.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a loader, while the database is calling it; or the asset has <see cref="int.MaxValue"/> references.
    /// </exception>
    public Result<AssetHandle<T>> Load<T>(AssetId id, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.Load");
        if (priority is < AssetPriority.Low or > AssetPriority.High)
        {
            throw new ArgumentOutOfRangeException(nameof(priority), priority, "The priority isn't one of AssetPriority.");
        }

        if (CheckRequest<T>(id).TryGetError(out EngineError refused))
        {
            return refused;
        }

        if (!TryGetRecord(id, out AssetRecord? record))
        {
            record = Add(id);
        }

        TakeReference(record);
        if (record.State == AssetState.Loading && record.Request.List is null)
        {
            _queue.Add(record, priority);
        }

        return new AssetHandle<T>(record.Handle);
    }

    /// <summary>Gets whether an asset is still loading, loaded, or failed. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>
    /// The state. Only <see cref="LoadNow"/> and <see cref="ProcessCompletions"/> change it, from
    /// <see cref="AssetState.Loading"/> to one of the others, which is final.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public AssetState GetState<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.GetState");
        return Find(handle).State;
    }

    /// <summary>Gets why an asset failed to load. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>
    /// One of the errors that <see cref="LoadNow"/> lists, from the fourth on; or <see cref="ErrorKind.Unspecified"/> with
    /// the text of an exception that got out of the load (<see cref="ProcessCompletions"/>).
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    /// <exception cref="InvalidOperationException">The asset hasn't failed: the message names its state.</exception>
    public EngineError GetError<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.GetError");
        AssetRecord record = Find(handle);
        return record.Error ?? throw new InvalidOperationException($"Asset {record.Id} has no error, because it is {record.State}, not Failed.");
    }

    // The failures that Load and LoadNow return at once, for an asset that gets neither a handle nor a reference.
    private Result CheckRequest<T>(AssetId id)
        where T : class
    {
        if (!_catalogue.TryGetValue(id, out CatalogueEntry source))
        {
            return DependencyWalk.NotFound(id);
        }

        if (!_loaders.TryGetValue(source.Kind, out LoaderSlot? loader))
        {
            return DependencyWalk.NoLoader(id, source.Kind);
        }

        return loader.AssetType == typeof(T)
            ? Result.Success
            : new EngineError(
                ErrorKind.InvalidData,
                $"asset {id}: it can't be loaded as a {typeof(T)}, because the loader of its kind {source.Kind} makes a {loader.AssetType}");
    }

    // Loads everything that is queued. A request leaves the queue when its asset is loaded or has failed, or here, when
    // the game has released it. It's then on the pending list, unless a later request depends on it and loads it.
    private void RunQueue()
    {
        while (_queue.First is AssetRecord next)
        {
            if (next.References == 0)
            {
                LoadQueue.Remove(next);
                continue;
            }

            // An error is in the record then.
            _ = Run(next.Id, keepsFailures: true);
        }
    }
}
