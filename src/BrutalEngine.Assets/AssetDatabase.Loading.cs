using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Threading;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Loading assets, and reading them through their handles.</content>
public sealed partial class AssetDatabase
{
    // Every loaded asset, by its handle's slot; null for a slot that was given back and isn't used again yet.
    private readonly List<AssetRecord?> _records = [];
    private readonly Dictionary<AssetId, AssetRecord> _loaded = [];
    private readonly HandleAllocator _handles = new();
    private long _loadNumber;

    /// <summary>
    /// Loads an asset on the calling thread, and returns when it's loaded: reads its content from its pack, checks it,
    /// and gives it to the loader of its kind. An asset that is loaded already isn't read again.
    /// </summary>
    /// <typeparam name="T">
    /// The type of the asset's object: exactly the one the loader of its kind is registered with, not a base type or an
    /// interface of it.
    /// </typeparam>
    /// <param name="id">The asset's id.</param>
    /// <returns>
    /// The asset's handle, the same one from every load of it, with one reference more. Or the first of these errors, and
    /// then nothing of the asset is kept, so the next call tries again:
    /// <list type="number">
    /// <item><see cref="ErrorKind.NotFound"/>: no mounted pack has the asset.</item>
    /// <item><see cref="ErrorKind.Unsupported"/>: no loader is registered for its kind.</item>
    /// <item><see cref="ErrorKind.InvalidData"/>: the loader of its kind makes another type than <typeparamref name="T"/>.</item>
    /// <item>
    /// <see cref="ErrorKind.Unsupported"/>: its content is longer than <see cref="AssetDatabaseOptions.MaxAssetBytes"/>.
    /// </item>
    /// <item>
    /// <see cref="ErrorKind.InvalidData"/>: its loader takes content as a stream
    /// (<see cref="AssetContentMode.Stream"/>), but its content is compressed.
    /// </item>
    /// <item><see cref="ErrorKind.Unsupported"/>: it depends on other assets, which the database can't load yet.</item>
    /// <item><see cref="ErrorKind.Unavailable"/>: its pack is disposed.</item>
    /// <item>
    /// The error of <see cref="AssetPack.ReadContent"/> or of the loader; or <see cref="ErrorKind.Unspecified"/> when the
    /// loader returns <see langword="null"/> as the object, or throws, which is also logged as an error with the stack.
    /// </item>
    /// </list>
    /// </returns>
    /// <remarks>
    /// The database owns the object, and releases it through its loader when the database is disposed; references can't be
    /// given back yet. The loader runs inside this call, whatever its <see cref="AssetLoaderTraits.Thread"/>. This is for
    /// start-up and loading screens: it blocks while it reads, and allocates. An exception that
    /// <see cref="AssetPack.ReadContent"/> throws, from the pack's own stream, reaches the caller; nothing is kept then.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="InvalidOperationException">Called by a loader, from the <c>Load</c> this database is calling.</exception>
    public Result<AssetHandle<T>> LoadNow<T>(AssetId id)
        where T : class
    {
        ThrowIfUnchangeable("AssetDatabase.LoadNow");
        if (!_catalogue.TryGetValue(id, out CatalogueEntry source))
        {
            return new EngineError(ErrorKind.NotFound, $"asset {id}: no mounted pack has it");
        }

        if (!_loaders.TryGetValue(source.Kind, out LoaderSlot? loader))
        {
            return new EngineError(ErrorKind.Unsupported, $"asset {id}: no loader is registered for its kind {source.Kind}");
        }

        if (loader.AssetType != typeof(T))
        {
            return new EngineError(
                ErrorKind.InvalidData,
                $"asset {id}: it can't be loaded as a {typeof(T)}, because the loader of its kind {source.Kind} makes a {loader.AssetType}");
        }

        if (!TryGetRecord(id, out AssetRecord? record))
        {
            Result<AssetRecord> loaded = Load(id, source, loader);
            if (!loaded.TryGetValue(out record))
            {
                return loaded.Error;
            }
        }

        record.References++;
        return new AssetHandle<T>(record.Handle);
    }

    /// <summary>Gets the object of an asset through its handle. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <param name="asset">
    /// The object, when this returns <see langword="true"/>. The database owns it, so the caller never disposes it.
    /// </param>
    /// <returns>
    /// Whether the asset is loaded. So far that is always <see langword="true"/>: a load that fails returns no handle.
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
        _ = Find(handle, out asset);
        return true;
    }

    /// <summary>Gets the object of a loaded asset through its handle. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>The object. The database owns it, so the caller never disposes it.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public T Get<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.Get");
        _ = Find(handle, out T asset);
        return asset;
    }

    /// <summary>Gets the id of the asset a handle names. Allocates nothing.</summary>
    /// <typeparam name="T">The type of the asset's object.</typeparam>
    /// <param name="handle">A handle from this database.</param>
    /// <returns>The id the asset was loaded with.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException">As for <see cref="TryGet"/>.</exception>
    /// <exception cref="StaleHandleException">No asset of this database has <paramref name="handle"/>.</exception>
    public AssetId GetId<T>(AssetHandle<T> handle)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.GetId");
        return Find(handle, out _).Id;
    }

    /// <summary>
    /// Finds the record of a loaded asset. It checks neither the thread nor whether the database is disposed.
    /// </summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="record">The record, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the asset is loaded.</returns>
    internal bool TryGetRecord(AssetId id, [NotNullWhen(true)] out AssetRecord? record) =>
        _loaded.TryGetValue(id, out record);

    // Loads an asset that has no record, and keeps its record, without a reference, when that succeeds.
    private Result<AssetRecord> Load(AssetId id, in CatalogueEntry source, LoaderSlot loader)
    {
        AssetPackEntry entry = source.Pack.GetEntry(source.Index);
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

        int dependencies = source.Pack.GetDependencies(source.Index).Length;
        if (dependencies > 0)
        {
            return new EngineError(ErrorKind.Unsupported, string.Create(
                CultureInfo.InvariantCulture,
                $"asset {id}: the number of assets it depends on is {dependencies}, and the asset database can't load an asset with dependencies yet"));
        }

        // What can run out of memory comes before the loader runs: keeping the object it makes can't fail then, so the
        // object can't be lost. The list's doubling sets the capacity of all three.
        AssetRecord record = new(id, source.Pack, loader, _loadNumber++);
        _records.EnsureCapacity(_records.Count + 1);
        _loaded.EnsureCapacity(_records.Capacity);
        _handles.EnsureCapacity(_records.Capacity);

        Result<object> made;
        AssetContentSource? content;
        _loaderRuns = true;
        try
        {
            made = PayloadLoader.Load(source.Pack, source.Index, loader, _log, CancellationToken.None, out content);
        }
        finally
        {
            _loaderRuns = false;
        }

        if (made.TryGetError(out EngineError error))
        {
            return error;
        }

        record.Asset = made.Value;
        record.Content = content;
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

        _loaded.Add(id, record);
        return record;
    }

    // The checks every member that takes a handle makes, and what it needs from the record.
    private AssetRecord Find<T>(AssetHandle<T> handle, out T asset)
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

        // A valid handle's slot has a record.
        AssetRecord record = _records[(int)handle.Value.Index]!;
        asset = record.Asset as T ?? throw new ArgumentException(
            $"{handle} is a handle from another asset database: here, it is the handle of asset {record.Id}, whose object isn't a {typeof(T)}.",
            nameof(handle));
        return record;
    }

    // Releases every loaded asset, the last loaded first.
    private void ReleaseAll()
    {
        foreach (AssetRecord record in _loaded.Values.OrderByDescending(record => record.LoadNumber))
        {
            try
            {
                record.Loader.Release(record.Asset!, AssetReleaseReason.DatabaseDisposed);
            }
#pragma warning disable CA1031 // One loader's bug must not keep the other assets from being released (docs/design/assets.md section 3): any exception is logged instead.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                _log.Error($"Asset {record.Id}: its loader {record.Loader.LoaderType} threw while releasing it; the other assets are still released: {exception}");
            }

            // After the object, which may read from it until it's released.
            record.Content?.Release();
        }

        // A disposed database that is still referenced keeps no object alive.
        _records.Clear();
        _loaded.Clear();
    }
}
