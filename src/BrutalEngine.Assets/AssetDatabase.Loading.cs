using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Loading assets, and reading them through their handles.</content>
public sealed partial class AssetDatabase
{
    // Every asset that has a handle, by the handle's slot, whatever its state; null for a slot that was given back and
    // isn't used again yet. An asset that waits for its unload still has its handle.
    private readonly List<AssetRecord?> _records = [];
    private readonly Dictionary<AssetId, AssetRecord> _assets = [];
    private readonly HandleAllocator _handles = new();
    private long _loadNumber;

    // The assets that LoadNow has given a record and not loaded in the same step: it has failed to, or only imported them.
    private readonly List<AssetRecord> _added = [];

    /// <summary>
    /// Loads an asset on the calling thread, after everything it depends on, and returns when it's loaded: reads its
    /// content from its pack, checks it, and gives it to the loader of its kind. In development mode it imports the asset's source
    /// instead, and then those of everything it depends on, before it loads the first. An asset that is loaded already isn't read
    /// again, and one that is queued (<see cref="Load{T}(AssetId, AssetPriority)"/>) doesn't wait for its turn. What a
    /// worker thread has started isn't loaded twice: this waits for it, unless that load was cancelled
    /// (<see cref="ProcessCompletions"/>). It never waits for <see cref="AssetDatabaseOptions.MaxInFlightBytes"/>.
    /// </summary>
    /// <typeparam name="T">
    /// The type of the asset's object: exactly the one the loader of its kind is registered with, not a base type or an
    /// interface of it.
    /// </typeparam>
    /// <param name="id">The asset's id.</param>
    /// <returns>
    /// The asset's handle, the same one from every load of it, with one reference more. Or the first of these errors, with
    /// no reference. An asset that has failed already isn't loaded again: when none of the first three fits, it gives the
    /// error it has (<see cref="GetError"/>).
    /// <list type="number">
    /// <item><see cref="ErrorKind.NotFound"/>: the asset isn't in the catalogue (<see cref="Contains"/>).</item>
    /// <item><see cref="ErrorKind.Unsupported"/>: no loader is registered for its kind.</item>
    /// <item><see cref="ErrorKind.InvalidData"/>: the loader of its kind makes another type than <typeparamref name="T"/>.</item>
    /// <item>
    /// <see cref="ErrorKind.Unsupported"/>: its content is longer than <see cref="AssetDatabaseOptions.MaxAssetBytes"/>.
    /// </item>
    /// <item>
    /// <see cref="ErrorKind.InvalidData"/>: its loader takes content as a stream
    /// (<see cref="AssetContentMode.Stream"/>), but its content is compressed.
    /// </item>
    /// <item><see cref="ErrorKind.InvalidData"/>: it depends on itself, through other assets. The message names the cycle.</item>
    /// <item>
    /// The error of the first dependency that can't be loaded, with the message <c>dependency &lt;id&gt; failed: ...</c>.
    /// Nothing is loaded yet when a dependency isn't in the catalogue, when its kind has no loader, when it's on a cycle, or
    /// when it has failed already. Nor is it when the import of a source fails, whose error is that of its asset
    /// (<see cref="AssetDatabaseOptions.Importer"/>).
    /// </item>
    /// <item><see cref="ErrorKind.Unavailable"/>: its pack is disposed.</item>
    /// <item>
    /// The error of <see cref="AssetPack.ReadContent"/> or of the loader; or <see cref="ErrorKind.Unspecified"/> when the
    /// loader returns <see langword="null"/> as the object, or throws, which is also logged as an error with the stack.
    /// </item>
    /// </list>
    /// When the message about a dependency can't be made, as when memory runs out, the error is
    /// <see cref="ErrorKind.Unspecified"/> with a fixed text.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Each call that succeeds is paired with one <see cref="Release"/>. The database owns the object, and releases it
    /// through its loader once the asset has no references left (<see cref="ProcessCompletions"/>), or when the database is
    /// disposed. A loader that this calls runs on the calling thread, whatever its <see cref="AssetLoaderTraits.Thread"/>.
    /// This is for start-up and loading screens: it blocks while it reads or waits, and allocates. Results that this asset
    /// doesn't need are left for <see cref="ProcessCompletions"/>. An exception that <see cref="AssetPack.ReadContent"/>
    /// throws, from the pack's own stream, reaches the caller. So does one from the log call for an exception of a loader or
    /// the importer, as when a log sink runs out of memory.
    /// </para>
    /// <para>
    /// Nothing is kept of an asset that fails or throws here, so the next call tries again. Only one that has a handle
    /// already, from <see cref="Load{T}(AssetId, AssetPriority)"/>, has failed then: its state is
    /// <see cref="AssetState.Failed"/>, for whoever has the handle.
    /// </para>
    /// <para>
    /// The dependencies are loaded in id order, depth first. An asset holds one reference to each of its own until it's
    /// unloaded. When a load fails or throws, the dependencies that it did load stay without a reference, so the next
    /// <see cref="ProcessCompletions"/> unloads them, unless another load needs them before. When one of them was lost with
    /// the graphics device during this call, the next call gives its error too, until that unload.
    /// </para>
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="InvalidOperationException">
    /// Called by a loader, while the database is calling it; or the asset, or one it depends on, has
    /// <see cref="int.MaxValue"/> references.
    /// </exception>
    public Result<AssetHandle<T>> LoadNow<T>(AssetId id)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.LoadNow");
        if (CheckRequest<T>(id).TryGetError(out EngineError error))
        {
            return error;
        }

        if (!TryGetRecord(id, out AssetRecord? record) || record.State == AssetState.Loading)
        {
            _loaderRuns = true;
            try
            {
                // What a source depends on shows only when it's imported, so each round goes further than the one before.
                AssetFailure? failed;
                do
                {
                    failed = RunNow(id);
                }
                while (failed is null && !(TryGetRecord(id, out record) && record.State != AssetState.Loading));

                if (Workers is not null)
                {
                    // What waited for an asset that is loaded now.
                    HandOver();
                }

                if (failed is not null)
                {
                    return failed.Error;
                }
            }
            finally
            {
                _added.Clear();
                _loaderRuns = false;
            }

            record = _assets[id];
        }

        if (record.Error is EngineError failure)
        {
            return failure;
        }

        TakeReference(record);
        return new AssetHandle<T>(record.Handle);
    }

    /// <summary>Gets the object of an asset through its handle. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <param name="asset">
    /// The object, when this returns <see langword="true"/>. The database owns it, so the caller never disposes it.
    /// </param>
    /// <returns>
    /// Whether the asset is loaded (<see cref="AssetState.Loaded"/>). A loaded asset keeps its object until its handle is
    /// stale, or until its graphics device is recovered after a loss (<see cref="AssetDatabaseOptions.Graphics"/>).
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="handle"/> is <c>default(AssetHandle&lt;T&gt;)</c>. Or it's from another database, and the asset
    /// with the same handle here isn't a <typeparamref name="T"/>; when it is one, the mistake isn't noticed, and that
    /// asset is read.
    /// </exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public bool TryGet<T>(AssetHandle<T> handle, [NotNullWhen(true)] out T? asset)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.TryGet");
        asset = Find(handle).Asset as T;
        return asset is not null;
    }

    /// <summary>
    /// Gets the object of the asset that a reference names, if it is loaded. This loads nothing, and the asset's reference
    /// count stays as it is. It is one lookup by id, and allocates nothing.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="reference">The reference.</param>
    /// <param name="asset">
    /// The object, when this returns <see langword="true"/>. The database owns it, so the caller never disposes it.
    /// </param>
    /// <returns>
    /// Whether the asset is loaded (<see cref="AssetState.Loaded"/>) and its object is a <typeparamref name="T"/>. An asset
    /// that has no references left is still found until it is unloaded (<see cref="ProcessCompletions"/>). For any other
    /// reference, the none reference included, this returns <see langword="false"/>.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool TryGet<T>(AssetRef<T> reference, [NotNullWhen(true)] out T? asset)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.TryGet");
        asset = TryGetRecord(reference.Id, out AssetRecord? record) ? record.Asset as T : null;
        return asset is not null;
    }

    /// <summary>Gets the object of a loaded asset through its handle. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>The object. The database owns it, so the caller never disposes it.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// The asset isn't loaded: the message names its state, and the error of one that has failed.
    /// </exception>
    public T Get<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.Get");
        AssetRecord record = Find(handle);
        return record.Asset as T ?? throw new InvalidOperationException(
            $"Asset {record.Id} can't be read, because it is {record.State}, not Loaded{(record.Error is EngineError error ? $": {error.Message}" : ".")}");
    }

    /// <summary>Gets the id of the asset a handle names. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>The id the asset was loaded with.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet{T}(AssetHandle{T}, out T)"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public AssetId GetId<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.GetId");
        return Find(handle).Id;
    }

    /// <summary>
    /// Finds the record of an asset that has a handle. It checks neither the thread nor whether the database is disposed.
    /// </summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="record">The record, when this returns <see langword="true"/>. Its asset is in any state.</param>
    /// <returns><see langword="true"/> when the asset has a handle.</returns>
    internal bool TryGetRecord(AssetId id, [NotNullWhen(true)] out AssetRecord? record) =>
        _assets.TryGetValue(id, out record);

    // Loads an asset that is neither loaded nor failed, after everything it depends on that isn't loaded, without the queue.
    // When it fails, or this throws, only assets that had a record before keep their failure. When there are sources among all
    // that which aren't imported, only these are, and nothing is loaded yet.
    private AssetFailure? RunNow(AssetId id)
    {
        AssetId current = id;
        DependencyWalk.Plan? plan = null;
        try
        {
            // A worker has its load, so it was looked up. The walk would fail it when something it depends on was lost since, and
            // the load would come back to an asset that has failed.
            if (TryGetRecord(id, out AssetRecord? known) && known.Load is not null)
            {
                return LoadOneNow(id);
            }

            plan = FindLoads(id, isLookup: false);
            if (plan.Problem is not null)
            {
                return FailNow(id, plan.Problem);
            }

            AssetId[] imports = [.. plan.Assets.Where(NeedsImport)];
            foreach (AssetId next in imports.Length > 0 ? imports : plan.Assets)
            {
                current = next;
                if (LoadOneNow(next) is AssetFailure failure)
                {
                    return FailNow(id, next == id ? failure : FailureOfPlan(plan, next, failure));
                }
            }

            return null;
        }
        catch (Exception exception)
        {
            AssetFailure thrown = FailureOf(current, exception);
            _ = FailNow(current, thrown);
            _ = FailNow(id, plan is null ? thrown : FailureOfPlan(plan, current, thrown));
            throw;
        }
    }

    // Loads an asset whose dependencies are loaded, or takes its load back from the workers. A source that isn't imported yet
    // is only imported.
    private AssetFailure? LoadOneNow(AssetId id)
    {
        bool isNew = !TryGetRecord(id, out AssetRecord? record);
        record ??= Add(id);
        try
        {
            if (record.Load is AssetLoad load)
            {
                if (Workers!.TakeBack(load))
                {
                    load.Read();
                }

                TakeResult(record, load, isWanted: true);
                return record.Failure;
            }

            if (!record.IsLookedUp && !NeedsImport(id))
            {
                Wait(record);
            }

            Start(record, workers: null);
            return record.Failure;
        }
        finally
        {
            if (isNew && record.State != AssetState.Loaded)
            {
                _added.Add(record);
            }
        }
    }

    // Fails an asset, when it had a record before LoadNow. What got one since and isn't loaded is forgotten first, unless a source
    // that the game has queued turned out to depend on it.
    private AssetFailure FailNow(AssetId id, AssetFailure failure)
    {
        foreach (AssetRecord added in _added.Where(added => added.State != AssetState.Loaded && added.References == 0))
        {
            Forget(added);
            LetGoOfDependencies(added);
        }

        _added.Clear();
        if (TryGetRecord(id, out AssetRecord? record))
        {
            Fail(record, failure);
        }

        return failure;
    }

    // What can be told of an asset's content without reading it.
    private Result CheckContent(AssetId id, in CatalogueEntry source, LoaderSlot loader)
    {
        if (source.Source is SourceAsset asset)
        {
            return asset.Clash is string clash ? new EngineError(ErrorKind.InvalidData, $"asset {id}: it {clash}") : Result.Success;
        }

        AssetPackEntry entry = source.Pack!.GetEntry(source.Index);
        if (entry.Length > _maxAssetBytes)
        {
            return new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"asset {id}: its content is {entry.Length} bytes, but AssetDatabaseOptions.MaxAssetBytes is {_maxAssetBytes}"));
        }

        if (loader.Traits.Content == AssetContentMode.Stream && entry.Compression != PackCompression.None)
        {
            return new EngineError(
                ErrorKind.InvalidData,
                $"asset {id}: its content is compressed with {entry.Compression}, but its loader {loader.LoaderType} takes content as a stream, which has to be uncompressed");
        }

        return Result.Success;
    }

    // Gives an asset a record and a handle. It has no reference, so it goes on the pending list at once, where whoever
    // needs the asset takes it off. So whatever happens later, no asset is left without a reference and off that list,
    // where nothing would ever unload it.
    private AssetRecord Add(AssetId id)
    {
        // What can run out of memory comes first. The list's doubling sets the capacity of all three.
        CatalogueEntry source = Find(id);
        LoaderSlot loader = _loaders[source.Kind];
        AssetRecord record = new(id, source.Pack, loader)
        {
            Size = loader.Traits.Content == AssetContentMode.Stream ? 0 : source.Pack?.GetEntry(source.Index).Length ?? 0,
        };
        _records.EnsureCapacity(_records.Count + 1);
        _assets.EnsureCapacity(_records.Capacity);
        _handles.EnsureCapacity(_records.Capacity);

        record.Handle = _handles.Allocate();
        int slot = (int)record.Handle.Index;
        if (slot == _records.Count)
        {
            _records.Add(record);
        }
        else
        {
            // A slot that an unloaded asset gave back.
            _records[slot] = record;
        }

        _assets.Add(id, record);
        _pending.AddLast(record.Pending);
        CountLoading(record);
        return record;
    }

    // Takes an asset out of the database: its handle is stale then.
    private void Forget(AssetRecord record)
    {
        LoadQueue.Remove(record);
        record.Pending.List?.Remove(record.Pending);
        _assets.Remove(record.Id);
        _records[(int)record.Handle.Index] = null;
        _handles.Free(record.Handle);
        CountGone(record);
    }

    // The checks every member that takes a handle makes.
    private AssetRecord Find<T>(AssetHandle<T> handle)
        where T : class
    {
        if (handle.IsNull)
        {
            throw new ArgumentException(
                $"The handle is default(AssetHandle<{typeof(T).Name}>), which names no asset.", nameof(handle));
        }

        if (!_handles.IsValid(handle.Value))
        {
            throw new StaleHandleException(handle.Value);
        }

        // A valid handle's slot has a record. The object can be of a type derived from the one its loader is registered
        // with; for an asset without an object, only the latter is known.
        AssetRecord record = _records[(int)handle.Value.Index]!;
        return (record.Asset is null ? typeof(T).IsAssignableFrom(record.Loader.AssetType) : record.Asset is T)
            ? record
            : throw new ArgumentException(
                $"{handle} is a handle from another asset database: here, it is the handle of asset {record.Id}, whose object isn't a {typeof(T)}.",
                nameof(handle));
    }

    // What the walk over dependencies asks about assets. A lookup doesn't go into an asset that was looked up before: what
    // that one needs was found then. Only after an import does it go into those that wait: one of them can wait for the asset
    // that was imported, which would then depend on itself.
    private sealed class Catalogue(AssetDatabase database, bool isLookup, bool isImported) : DependencyWalk.ICatalogue
    {
        public bool IsLoaded(AssetId id) =>
            database.TryGetRecord(id, out AssetRecord? record)
            && (record.State == AssetState.Loaded || (isLookup && record.IsLookedUp && !(isImported && record.WaitsFor > 0)));

        public bool TryGetFailure(AssetId id, [NotNullWhen(true)] out AssetFailure? failure)
        {
            failure = database.TryGetRecord(id, out AssetRecord? record) ? record.Failure : null;
            return failure is not null;
        }

        public bool TryGetKind(AssetId id, out AssetKind kind)
        {
            bool found = database.TryFind(id, out CatalogueEntry entry);
            kind = entry.Kind;
            return found;
        }

        public bool HasLoader(AssetKind kind) => database._loaders.ContainsKey(kind);

        public ReadOnlySpan<AssetId> GetDependencies(AssetId id) => database.DependenciesOf(id);
    }
}
