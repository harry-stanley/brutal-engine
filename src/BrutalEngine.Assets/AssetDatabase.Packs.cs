using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;
using BrutalEngine.Core.Logging;

namespace BrutalEngine.Assets;

/// <content>The catalogue: the assets of the mounted packs, and what looks one up.</content>
public sealed partial class AssetDatabase
{
    // By reference: two packs opened over the same bytes are different packs. An empty pack is here and nowhere else.
    private readonly HashSet<AssetPack> _packs = [];

    // Every asset of every mounted pack. No id is none, because opening a pack refuses that id.
    private readonly Dictionary<AssetId, CatalogueEntry> _catalogue = [];

    // How many of them come from their source instead.
    private int _hiddenCount;

    /// <summary>Mounts a pack: adds its assets to the catalogue.</summary>
    /// <param name="pack">
    /// The pack. The caller owns it, and disposes it after unmounting it or disposing the database.
    /// </param>
    /// <returns>
    /// Success; or <see cref="ErrorKind.InvalidData"/>, naming both packs and the id or the path, when another mounted pack
    /// has an asset with the same id, or else one with the same path. That also goes for assets that have a source. Nothing
    /// of the pack is mounted then.
    /// </returns>
    /// <remarks>
    /// Reads only what opening the pack read, so it reads no file and doesn't notice a pack that is disposed. An asset that
    /// also has a source (<see cref="AssetDatabaseOptions.Importer"/>) still comes from there, and the log says so for each
    /// one at <see cref="LogLevel.Debug"/>. Allocates.
    /// </remarks>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="pack"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="pack"/> is already mounted in this database; or a loader called this, while the database is calling
    /// it.
    /// </exception>
    public Result MountPack(AssetPack pack)
    {
        ThrowIfUnchangeable("AssetDatabase.MountPack");
        ArgumentNullException.ThrowIfNull(pack);
        if (_packs.Contains(pack))
        {
            throw new InvalidOperationException($"Pack {pack.Name} is already mounted in this asset database.");
        }

        // Everything is checked before the first asset is added, so a pack that fails leaves nothing behind.
        for (int i = 0; i < pack.EntryCount; i++)
        {
            AssetId id = pack.GetEntry(i).Id;
            if (_catalogue.TryGetValue(id, out CatalogueEntry mounted))
            {
                return new EngineError(
                    ErrorKind.InvalidData,
                    $"{pack.Name}: the pack can't be mounted, because asset {id} is also in {mounted.Pack!.Name}, which is mounted");
            }
        }

        for (int i = 0; i < pack.EntryCount; i++)
        {
            if (pack.GetEntry(i).Path is not string path)
            {
                continue;
            }

            // Otherwise the path would lead to the asset of whichever pack came first.
            foreach (AssetPack mounted in _packs)
            {
                if (mounted.TryFindPath(path, out _))
                {
                    return new EngineError(
                        ErrorKind.InvalidData,
                        $"{pack.Name}: the pack can't be mounted, because path res://{path} is also in {mounted.Name}, which is mounted");
                }
            }
        }

        // Before anything changes, because a log call can throw.
        int hidden = 0;
        for (int i = 0; i < pack.EntryCount; i++)
        {
            if (_sources.Assets.TryGetValue(pack.GetEntry(i).Id, out SourceAsset? source))
            {
                hidden++;
                _log.Debug($"Asset {pack.GetEntry(i).Id} comes from its source {source.Path}, and not from {pack.Name}.");
            }
        }

        // What can run out of memory comes first: with the room reserved, adding the entries can't fail halfway.
        _catalogue.EnsureCapacity(_catalogue.Count + pack.EntryCount);
        _packs.Add(pack);
        _hiddenCount += hidden;
        for (int i = 0; i < pack.EntryCount; i++)
        {
            AssetPackEntry entry = pack.GetEntry(i);
            _catalogue.Add(entry.Id, new CatalogueEntry(pack, i, entry.Kind, null));
        }

        return Result.Success;
    }

    /// <summary>
    /// Unmounts a pack: removes its assets, and no others, from the catalogue. One that also has a source stays there. It
    /// doesn't dispose the pack.
    /// </summary>
    /// <param name="pack">A pack mounted in this database. It can be mounted again.</param>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="pack"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="pack"/> isn't mounted in this database; or an asset of it has a handle, whatever its state, also when
    /// only an asset of another pack depends on it, and the message names one; or a load of one was cancelled and its result
    /// wasn't taken yet; or a loader called this, while the database is calling it. Nothing changes then. An asset without
    /// references has its handle until <see cref="ProcessCompletions"/> has unloaded it, and a cancelled load ends in that call
    /// too, once the worker is done. When only such ones are left, the message says to call it.
    /// </exception>
    public void UnmountPack(AssetPack pack)
    {
        ThrowIfUnchangeable("AssetDatabase.UnmountPack");
        ArgumentNullException.ThrowIfNull(pack);
        if (!_packs.Contains(pack))
        {
            throw new InvalidOperationException($"Pack {pack.Name} isn't mounted in this asset database.");
        }

        if (FindUser(record => record.Pack == pack) is string user)
        {
            throw new InvalidOperationException($"Pack {pack.Name} can't be unmounted, because {user}");
        }

        _packs.Remove(pack);
        for (int i = 0; i < pack.EntryCount; i++)
        {
            AssetId id = pack.GetEntry(i).Id;
            _catalogue.Remove(id);
            _hiddenCount -= _sources.Assets.ContainsKey(id) ? 1 : 0;
        }
    }

    /// <summary>
    /// Whether an asset is in the catalogue: whether a mounted pack has it, or in development mode a source. Allocates nothing.
    /// </summary>
    /// <param name="id">The asset's id.</param>
    /// <returns>
    /// <see langword="true"/> when a mounted pack or a source has an asset with <paramref name="id"/>;
    /// <see langword="false"/> for any other id, <c>default(AssetId)</c> included.
    /// </returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool Contains(AssetId id)
    {
        ThrowIfUnusable("AssetDatabase.Contains");
        return _sources.Assets.ContainsKey(id) || _catalogue.ContainsKey(id);
    }

    /// <summary>
    /// Gets the kind of an asset in the catalogue, whether or not a loader is registered for it. Allocates nothing.
    /// </summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="kind">
    /// The asset's kind when this returns <see langword="true"/>, and <c>default(AssetKind)</c> otherwise.
    /// </param>
    /// <returns>What <see cref="Contains"/> returns for <paramref name="id"/>.</returns>
    /// <exception cref="WrongThreadException">Called from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool TryGetKind(AssetId id, out AssetKind kind)
    {
        ThrowIfUnusable("AssetDatabase.TryGetKind");
        bool found = TryFind(id, out CatalogueEntry entry);
        kind = entry.Kind;
        return found;
    }

    // Why a pack or a loader can't be taken out yet, as the end of a sentence: an asset of it that has a handle, or else one
    // whose cancelled load hasn't come back. Null when there is neither.
    private string? FindUser(Func<AssetRecord, bool> isUser)
    {
        // An asset with references first: unloading the others isn't enough then.
        AssetRecord? user = _records.Find(record => record?.References > 0 && isUser(record))
            ?? _records.Find(record => record is not null && isUser(record))
            ?? _cancelled.FirstOrDefault(isUser);
        if (user is null)
        {
            return null;
        }

        string state = user.State switch
        {
            _ when user.References == 0 && user.Load is not null => "has no references left, but a worker may still have it: call ProcessCompletions until it is unloaded.",
            _ when user.References == 0 => "has no references left but isn't unloaded: call ProcessCompletions first.",
            AssetState.Loading => "is still loading.",
            AssetState.Failed => "has failed to load, but still has references.",
            _ => "is loaded.",
        };
        return $"its asset {user.Id} {state}";
    }

    // One asset of the catalogue: the mounted pack that has it and its entry there, or its source; and its kind.
    private readonly record struct CatalogueEntry(AssetPack? Pack, int Index, AssetKind Kind, SourceAsset? Source);
}
