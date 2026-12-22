using System;
using System.Diagnostics.CodeAnalysis;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>What one load is given of the assets it depends on: their ids, objects and handles.</summary>
/// <remarks>
/// Filled on the database's owner thread, before the load. It never changes afterwards and needs nothing of the database, so
/// any thread may use it.
/// </remarks>
internal sealed class LoadedDependencies : AssetLoadContext.IDependencyResolver
{
    private readonly AssetId[] _ids;
    private readonly object[] _assets;
    private readonly Handle[] _handles;

    /// <summary>Copies what a load needs out of the records of its dependencies.</summary>
    /// <param name="records">The records of loaded assets, in ascending id order (not checked).</param>
    internal LoadedDependencies(AssetRecord[] records)
    {
        _ids = Array.ConvertAll(records, record => record.Id);
        _assets = Array.ConvertAll(records, record => record.Asset!);
        _handles = Array.ConvertAll(records, record => record.Handle);
    }

    /// <summary>The ids, in ascending order.</summary>
    internal ReadOnlySpan<AssetId> Ids => _ids;

    /// <inheritdoc />
    public bool TryResolve(AssetId id, [NotNullWhen(true)] out object? asset, out Handle handle)
    {
        // The type arguments pick the overload that compares through a struct; the IComparable<T> one would box the id.
        int index = MemoryExtensions.BinarySearch<AssetId, AssetId>(_ids, id);
        asset = index < 0 ? null : _assets[index];
        handle = index < 0 ? default : _handles[index];
        return asset is not null;
    }
}
