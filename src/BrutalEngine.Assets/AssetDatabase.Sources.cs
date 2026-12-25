using System;
using System.Collections.Generic;
using System.Linq;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Development mode: the assets of the source files.</content>
public sealed partial class AssetDatabase
{
    // Every asset that a sidecar declares, found when the database was created. An id can be in _catalogue too: the source wins.
    private readonly Dictionary<AssetId, SourceAsset> _sources;

    // Null outside development mode.
    private readonly SourceImporter? _importer;

    /// <summary>
    /// Whether the database is in development mode: whether it was created with an
    /// <see cref="AssetDatabaseOptions.Importer"/>, and so knows the assets of the source files too. Allocates nothing.
    /// </summary>
    /// <exception cref="WrongThreadException">Read from a thread other than the owner thread.</exception>
    /// <exception cref="ObjectDisposedException">The database is disposed.</exception>
    public bool IsDevelopmentMode
    {
        get
        {
            ThrowIfUnusable("AssetDatabase.IsDevelopmentMode");
            return _importer is not null;
        }
    }

    // Finds an asset in the sources and then in the mounted packs.
    private bool TryFind(AssetId id, out CatalogueEntry entry)
    {
        if (_sources.TryGetValue(id, out SourceAsset? source))
        {
            entry = new CatalogueEntry(null, 0, source.Kind, source);
            return true;
        }

        return _catalogue.TryGetValue(id, out entry);
    }

    // The entry of an asset that is known to be in the catalogue.
    private CatalogueEntry Find(AssetId id) => TryFind(id, out CatalogueEntry entry) ? entry : throw new KeyNotFoundException($"Asset {id} isn't in the catalogue.");

    // What an asset in the catalogue depends on, as far as it is known: a source tells it only when it is imported.
    private ReadOnlySpan<AssetId> DependenciesOf(AssetId id)
    {
        CatalogueEntry entry = Find(id);
        return entry.Pack is AssetPack pack ? pack.GetDependencies(entry.Index)
            : TryGetRecord(id, out AssetRecord? record) && record.Import is ImportedContent content ? content.Dependencies
            : [];
    }

    // Whether an asset has to be imported before it can be loaded.
    private bool NeedsImport(AssetId id) =>
        Find(id).Source is not null && !(TryGetRecord(id, out AssetRecord? record) && record.Import is not null);

    // Keeps what came of an import. An asset that was looked up is looked up again, because only now it's known what it depends
    // on. One without references isn't: the next unloads drop it, unless something finds it imported before that.
    private void TakeImport(AssetRecord record, ImportedContent content)
    {
        record.Import = content;
        CountImported(record);
        if (!record.IsLookedUp)
        {
            return;
        }

        LetGoOfDependencies(record);
        if (record.References > 0)
        {
            LookUp(record, record.Rank, isImported: true);
        }
    }

    // Gives everything that waits for an asset, directly or not, a new place, in the order of the old ones. The asset itself has
    // just got a new one, behind what it depends on, and each of these has to stay behind it.
    private void MoveWaitersBehind(AssetRecord record)
    {
        List<AssetRecord> waiting = [record];
        HashSet<AssetRecord> seen = [];
        for (int i = 0; i < waiting.Count; i++)
        {
            waiting.AddRange(waiting[i].Waiters.Where(seen.Add));
        }

        foreach (AssetRecord waiter in waiting.Skip(1).OrderBy(waiter => waiter.Place))
        {
            waiter.Place = _nextPlace++;
        }
    }
}
