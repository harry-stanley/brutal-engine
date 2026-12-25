using System;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <content>Queueing assets to be loaded, and the state of each.</content>
public sealed partial class AssetDatabase
{
    private readonly LoadQueue _queue = new();

    /// <summary>
    /// Queues an asset to be loaded, and returns its handle at once. The next <see cref="ProcessCompletions"/> hands it to the
    /// worker threads, after everything it depends on, and a later one takes the result; until then its state
    /// (<see cref="GetState"/>) is <see cref="AssetState.Loading"/>.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object, as for <see cref="LoadNow"/>.</typeparam>
    /// <param name="id">The asset's id.</param>
    /// <param name="priority">
    /// Assets of a higher priority are loaded first, and those of one priority in the order of their first load. An asset that
    /// isn't loaded yet is raised by a load at a higher priority than it has, and keeps its place in that order. A lower one
    /// changes nothing.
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
    /// What the asset depends on is looked up in that next call, not here, so packs that are mounted or unmounted in between
    /// count. A dependency that isn't loaded by then has the highest priority among its own loads and those of the assets
    /// that need it, and the place of the first of all these loads. An asset is handed over once its dependencies are
    /// loaded, so with workers each level of dependencies takes one more call.
    /// </para>
    /// <para>
    /// A raise counts from that next call on too, if the asset still has a reference then. It also raises everything that the
    /// asset waits for, and what was handed over to the worker threads and hasn't been started. That call takes time for each
    /// asset it raises, and can allocate. Nothing lowers an asset again, not even the release of the one that raised it.
    /// </para>
    /// <para>This reads nothing from a pack. Allocates for an asset that has no handle yet, and when the queue has to grow.</para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a loader, while the database is calling it; or the asset has <see cref="int.MaxValue"/> references.
    /// </exception>
#pragma warning disable RS0026 // None of AssetId, AssetRef<T> and VfsPath converts to another, so a call whose first argument has a type can only mean one of the overloads.
    public Result<AssetHandle<T>> Load<T>(AssetId id, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.Load");
        ThrowIfUndefined(priority);
        if (CheckRequest<T>(id).TryGetError(out EngineError refused))
        {
            return refused;
        }

        if (!TryGetRecord(id, out AssetRecord? record))
        {
            record = Add(id);
        }

        // First what can throw, so that this either raises the asset and takes a reference, or does neither.
        ThrowIfFull(record);
        if (record.State == AssetState.Loading)
        {
            _queue.Add(record, priority);
        }

        TakeReference(record);
        return new AssetHandle<T>(record.Handle);
    }

    /// <summary>
    /// Queues the asset that a reference names, as <see cref="Load{T}(AssetId, AssetPriority)"/> does with
    /// <see cref="AssetRef{T}.Id"/>.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="reference">The reference. It is only read: the count is the asset's, as for a load by id.</param>
    /// <param name="priority">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</param>
    /// <returns>As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</returns>
    /// <remarks>Allocates as <see cref="Load{T}(AssetId, AssetPriority)"/> does.</remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="reference"/> is none (<see cref="AssetRef{T}.IsNone"/>). A none id, which no pack has, returns an
    /// error instead.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</exception>
    public Result<AssetHandle<T>> Load<T>(AssetRef<T> reference, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.Load");
        ThrowIfNone(reference);
        return Load<T>(reference.Id, priority);
    }

    /// <summary>
    /// Queues the asset that has a path (<see cref="TryResolve"/>), as <see cref="Load{T}(AssetId, AssetPriority)"/> does with
    /// its id. A path changes when its file is moved, and an id doesn't.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="path">The path, as for <see cref="TryResolve"/>.</param>
    /// <param name="priority">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</param>
    /// <returns>
    /// As for <see cref="Load{T}(AssetId, AssetPriority)"/>; or <see cref="ErrorKind.NotFound"/>, naming the path, when no asset
    /// has it.
    /// </returns>
    /// <remarks>Allocates as <see cref="Load{T}(AssetId, AssetPriority)"/> does.</remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priority"/> isn't a defined value.</exception>
    /// <exception cref="InvalidOperationException">As for <see cref="Load{T}(AssetId, AssetPriority)"/>.</exception>
    public Result<AssetHandle<T>> Load<T>(VfsPath path, AssetPriority priority = AssetPriority.Normal)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.Load");
        ThrowIfDefault(path);
        ThrowIfUndefined(priority);
        return TryFindPath(path, out AssetId id) ? Load<T>(id, priority) : new EngineError(ErrorKind.NotFound, $"{path}: no asset has this path");
    }
#pragma warning restore RS0026

    private static void ThrowIfUndefined(AssetPriority priority)
    {
        if (priority is < AssetPriority.Low or > AssetPriority.High)
        {
            throw new ArgumentOutOfRangeException(nameof(priority), priority, "The priority isn't one of AssetPriority.");
        }
    }

    /// <summary>The check of a load by reference, here and in a group: loading nothing is the caller's mistake.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="reference">The reference.</param>
    /// <exception cref="ArgumentException"><paramref name="reference"/> is none.</exception>
    internal static void ThrowIfNone<T>(AssetRef<T> reference)
        where T : class
    {
        if (reference.IsNone)
        {
            throw new ArgumentException($"The reference is {reference}, which names no asset.", nameof(reference));
        }
    }

    /// <summary>Gets whether an asset is still loading, loaded, or failed. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>
    /// The state. Only <see cref="LoadNow"/> and <see cref="ProcessCompletions"/> change it, from
    /// <see cref="AssetState.Loading"/> to one of the others. That is final, except that a loaded asset has failed once its
    /// graphics device is recovered after a loss (<see cref="AssetDatabaseOptions.Graphics"/>).
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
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
    /// One of the errors that <see cref="LoadNow"/> lists, from the fourth on. An asset that waits for a dependency which
    /// fails has that one's error, also when its own content would be refused, because that is looked at only once nothing it
    /// needs is missing. When an exception got out of the load (<see cref="ProcessCompletions"/>), the error is
    /// <see cref="ErrorKind.Unspecified"/> with the text of that exception. An error whose text can't be made is
    /// <see cref="ErrorKind.Unspecified"/> with a fixed text. An asset that was lost with the graphics device has
    /// <see cref="ErrorKind.Unavailable"/> with the text "lost with the graphics device".
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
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
        if (!TryFind(id, out CatalogueEntry source))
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
}
