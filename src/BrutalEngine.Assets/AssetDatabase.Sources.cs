using System;
using System.Collections.Generic;
using BrutalEngine.Assets.Internal;
using BrutalEngine.Core;

namespace BrutalEngine.Assets;

/// <content>Development mode: the assets of the source files.</content>
public sealed partial class AssetDatabase
{
    // Every asset that a sidecar declares, found when the database was created. An id can be in _catalogue too: the source wins.
    private readonly Dictionary<AssetId, SourceAsset> _sources;
    private readonly bool _isDevelopmentMode;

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
            return _isDevelopmentMode;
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

    // Why a source can't be loaded.
    // TODO(#989): import it.
    private static EngineError ErrorOf(AssetId id, SourceAsset source) => source.Clash is string clash
        ? new EngineError(ErrorKind.InvalidData, $"asset {id}: it {clash}")
        : new EngineError(ErrorKind.Unsupported, $"asset {id}: it comes from its source {source.Path}, and loading sources isn't supported yet");
}
