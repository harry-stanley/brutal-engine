using System;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Platform.Vfs;

namespace BrutalEngine.Assets;

/// <content>Finding assets by their paths.</content>
public sealed partial class AssetDatabase
{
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
    /// The other assets of a source have the same path, but only their ids lead to them. When the first one's id is declared by
    /// another sidecar too, this still gives it, and loading it fails.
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

    private static void ThrowIfDefault(VfsPath path)
    {
        if (path.IsDefault)
        {
            throw new ArgumentException("default(VfsPath) is not a path: create paths with VfsPath.Parse or VfsPath.TryParse.", nameof(path));
        }
    }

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
