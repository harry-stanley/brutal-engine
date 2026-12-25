using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <content>What the database knows of its assets without loading them: their paths, and the whole catalogue.</content>
public sealed partial class AssetDatabase
{
    /// <summary>
    /// How many assets the catalogue has: those of the mounted packs, and in development mode those of the sources. One that
    /// is in both counts once. Allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public int CatalogueCount
    {
        get
        {
            ThrowIfUnusable("AssetDatabase.CatalogueCount");
            return _sources.Assets.Count + _catalogue.Count - _hiddenCount;
        }
    }

    /// <summary>
    /// Finds an asset by the path of the file it was made from: the first asset that the path's sidecar declares in development
    /// mode, and otherwise the asset of a mounted pack that has this path. Loads nothing and allocates nothing.
    /// </summary>
    /// <param name="path">
    /// The path, at <c>res://</c>. It has to match exactly, upper and lower case included, on every platform.
    /// </param>
    /// <param name="id">The asset's id when this returns <see langword="true"/>, and <c>default(AssetId)</c> otherwise.</param>
    /// <returns>
    /// <see langword="true"/> when an asset has the path. <see langword="false"/> for a path that none has, such as that of a
    /// folder or one with another scheme than <c>res</c>, and for the path in a pack of an asset that also has a source: that
    /// one has the path of its source.
    /// </returns>
    /// <remarks>
    /// The other assets of a source have the same path (<see cref="TryGetSourcePath"/>), but only their ids lead to them. When
    /// the first one's id is declared by another sidecar too, this still gives it, and loading it fails.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <c>default(VfsPath)</c>.</exception>
    public bool TryResolve(VfsPath path, out AssetId id)
    {
        ThrowIfUnusable("AssetDatabase.TryResolve");
        ThrowIfDefault(path);
        return TryFindPath(path, out id);
    }

    /// <summary>
    /// Gets the path of the file that an asset was made from. Allocates the path of an asset that comes from a pack, and nothing
    /// for one that comes from a source.
    /// </summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="path">
    /// The path, at <c>res://</c>, when this returns <see langword="true"/>, and <c>default(VfsPath)</c> otherwise. For an id that
    /// several sidecars declare, it's the first of their paths.
    /// </param>
    /// <returns>
    /// <see langword="false"/> when the asset isn't in the catalogue (<see cref="Contains"/>), or its pack has no path for it.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool TryGetSourcePath(AssetId id, out VfsPath path)
    {
        ThrowIfUnusable("AssetDatabase.TryGetSourcePath");
        path = TryFind(id, out CatalogueEntry entry) ? PathOf(entry) : default;
        return !path.IsDefault;
    }

    /// <summary>
    /// Whether <see cref="Load{T}(AssetId, AssetPriority)"/> would take an asset as a <typeparamref name="T"/>. Reads nothing of
    /// it, so its content can still turn out to be broken. Allocates nothing, apart from the comparers that the runtime makes for
    /// the first lookups of a process.
    /// </summary>
    /// <typeparam name="T">The type of the asset's object, as for <see cref="LoadNow"/>.</typeparam>
    /// <param name="id">The asset's id.</param>
    /// <returns>
    /// <see langword="true"/> when the asset is in the catalogue, and the loader of its kind makes exactly
    /// <typeparamref name="T"/>. <see langword="false"/> also when no loader is registered for its kind.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool CanLoad<T>(AssetId id)
        where T : class
    {
        ThrowIfUnusable("AssetDatabase.CanLoad");
        return TryFind(id, out CatalogueEntry entry) && _loaders.TryGetValue(entry.Kind, out LoaderSlot? loader) && loader.AssetType == typeof(T);
    }

    /// <summary>Lists the whole catalogue: <see cref="CatalogueCount"/> assets, each once, in the order of their ids.</summary>
    /// <param name="destination">
    /// Gets the assets, behind what it has already, which stays as it is. An asset that a pack has without a path gets
    /// <c>default(VfsPath)</c> as its <see cref="AssetSource.SourcePath"/>.
    /// </param>
    /// <remarks>
    /// Allocates the path of each asset that comes from a pack, when the list has to grow, and in the first call of a process.
    /// When memory runs out, the list may have got some of the assets, in no order.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <see langword="null"/>.</exception>
    public void GetCatalogue(List<AssetSource> destination)
    {
        ThrowIfUnusable("AssetDatabase.GetCatalogue");
        ArgumentNullException.ThrowIfNull(destination);
        int start = destination.Count;
        destination.EnsureCapacity(start + CatalogueCount);
        foreach ((AssetId id, SourceAsset source) in _sources.Assets)
        {
            destination.Add(new AssetSource(id, source.Kind, source.Path));
        }

        foreach ((AssetId id, CatalogueEntry entry) in _catalogue)
        {
            if (!_sources.Assets.ContainsKey(id))
            {
                destination.Add(new AssetSource(id, entry.Kind, PathOf(entry)));
            }
        }

        // With a comparison and not a comparer, of which the list would make a delegate in every call.
        CollectionsMarshal.AsSpan(destination)[start..].Sort(static (a, b) => a.Id.CompareTo(b.Id));
    }

    private static void ThrowIfDefault(VfsPath path)
    {
        if (path.IsDefault)
        {
            throw new ArgumentException("default(VfsPath) is not a path: create paths with VfsPath.Parse or VfsPath.TryParse.", nameof(path));
        }
    }

    // The path of an asset in the catalogue, or the default one when its pack has none.
    private static VfsPath PathOf(in CatalogueEntry entry) =>
        entry.Source is SourceAsset source ? source.Path
        : entry.Pack!.GetEntry(entry.Index).Path is string path ? VfsPath.Parse($"res://{path}")
        : default;

    // Finds the asset that a path leads to, in the sources and then in the mounted packs.
    private bool TryFindPath(VfsPath path, out AssetId id)
    {
        id = default;
        if (path.Scheme != "res")
        {
            return false;
        }

        if (_sources.FirstIds.TryGetValue(path.RelativePath, out id))
        {
            return true;
        }

        foreach (AssetPack pack in _packs)
        {
            if (pack.TryFindPath(path.RelativePath, out int index))
            {
                // No other mounted pack has the path. An asset that has a source too isn't here but there.
                AssetId found = pack.GetEntry(index).Id;
                id = _sources.Assets.ContainsKey(found) ? default : found;
                return !id.IsNone;
            }
        }

        return false;
    }
}
