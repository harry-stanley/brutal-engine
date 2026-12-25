using System.Collections.Generic;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>What the asset database keeps of one asset that has a handle, on its owner thread.</summary>
/// <remarks>
/// A record exists before its asset is loaded, so it has either an <see cref="Asset"/>, or a <see cref="Failure"/>, or
/// neither yet. Once it has one of the two, that changes only when the graphics device is lost: the object is then
/// released, and the asset has a failure.
/// </remarks>
internal sealed class AssetRecord
{
    /// <summary>Creates the record of an asset that isn't loaded yet.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="pack">The mounted pack the asset is read from, or <see langword="null"/> when it comes from a source.</param>
    /// <param name="loader">The slot of the loader that makes the object, and later releases it.</param>
    internal AssetRecord(AssetId id, AssetPack? pack, LoaderSlot loader)
    {
        Id = id;
        Pack = pack;
        Loader = loader;
        Pending = new LinkedListNode<AssetRecord>(this);
    }

    internal AssetId Id { get; }

    internal AssetPack? Pack { get; }

    internal LoaderSlot Loader { get; }

    /// <summary>
    /// The uncompressed size of its content in bytes; 0 for a loader that takes a stream from a pack. For a source, that of
    /// what was imported, and 0 before that.
    /// </summary>
    internal long Size { get; set; }

    /// <summary>
    /// What was imported of its source, from when the import's result is taken until the asset is loaded or has failed. Until
    /// there is one, nobody knows what the asset depends on.
    /// </summary>
    internal ImportedContent? Import { get; set; }

    /// <summary>
    /// The records of the assets it depends on, in ascending id order. It holds one reference to each, from the moment its
    /// load is looked up until it's unloaded or its load has failed. Empty before that and after a failed load, and again
    /// when it still waits but nothing needs it any more: what it was looked up for has failed (without workers), its lookup
    /// threw, or it could run but had no references left.
    /// </summary>
    internal AssetRecord[] Dependencies { get; set; } = [];

    /// <summary>The assets that wait for this one: they depend on it, and it isn't loaded yet.</summary>
    internal LinkedList<AssetRecord> Waiters { get; } = new();

    /// <summary>
    /// For each of <see cref="Dependencies"/>, its node for that one's <see cref="Waiters"/>, which is in the list while this
    /// asset waits for it. Empty once it's loaded.
    /// </summary>
    internal LinkedListNode<AssetRecord>[] Waits { get; set; } = [];

    /// <summary>How many of <see cref="Dependencies"/> it still waits for.</summary>
    internal int WaitsFor { get; set; }

    /// <summary>
    /// Its place among the assets that were looked up: higher than that of everything it depends on. From 1; 0 while it holds
    /// no dependencies, and once it is lost with the graphics device.
    /// </summary>
    internal long Place { get; set; }

    /// <summary>Whether its load was looked up, so that it holds its dependencies.</summary>
    internal bool IsLookedUp => Place > 0;

    /// <summary>
    /// The best priority and the lowest number of all requests that need it, or needed it, since it was looked up. The
    /// priorities count from 0, which is <see cref="AssetPriority.High"/>. Both are never higher than those of an asset that
    /// waits for this one. Only used while it's looked up.
    /// </summary>
    internal (int Priority, long Number) Rank { get; set; }

    /// <summary>Its turn among the assets that can run: the lowest one runs first.</summary>
    internal (int Priority, long Number, long Place) Turn => (Rank.Priority, Rank.Number, Place);

    /// <summary>Its load, from when it's handed over to the workers until it's taken back.</summary>
    internal AssetLoad? Load { get; set; }

    /// <summary>
    /// Its node for the list of assets that wait for their unload, which it's in while the count is 0. When its load has to be
    /// cancelled then, the asset is gone, and the node is in the list of cancelled ones until that load has come back.
    /// </summary>
    internal LinkedListNode<AssetRecord> Pending { get; }

    /// <summary>
    /// The priority, as in <see cref="Rank"/>, and the number with which it's in the queue of requests; <see langword="null"/>
    /// when it isn't in there. It's in that queue only while its state is <see cref="AssetState.Loading"/>.
    /// </summary>
    internal (int Priority, long Number)? Request { get; set; }

    /// <summary>The object the loader made, or <see langword="null"/>.</summary>
    internal object? Asset { get; set; }

    /// <summary>
    /// Whether <see cref="Asset"/> was given back to its loader, or is being given back right now, so it's never given back
    /// twice. The record can still have it then.
    /// </summary>
    internal bool IsReleased { get; set; }

    /// <summary>Why the asset couldn't be loaded, or was lost, or <see langword="null"/>.</summary>
    internal AssetFailure? Failure { get; set; }

    /// <summary>The error of <see cref="Failure"/>.</summary>
    internal EngineError? Error => Failure?.Error;

    internal AssetState State =>
        Asset is not null ? AssetState.Loaded : Failure is not null ? AssetState.Failed : AssetState.Loading;

    /// <summary>
    /// The source the loader was given, which ends once the object is released; <see langword="null"/> for a loader that
    /// takes its content as bytes.
    /// </summary>
    internal AssetContentSource? Content { get; set; }

    /// <summary>The handle every load of the asset returns.</summary>
    internal Handle Handle { get; set; }

    /// <summary>
    /// Its place in the order of loading, given with the object: the higher of two was loaded later. So the number of a
    /// dependency is always lower: it's loaded before what depends on it, and can't be unloaded while that is loaded.
    /// </summary>
    internal long LoadNumber { get; set; }

    /// <summary>
    /// How many references the asset has: its loads and the ones added, less the ones given back, and
    /// <see cref="HeldReferences"/>. While it's 0, the asset is on the list of those that wait for their unload, whatever
    /// its state.
    /// </summary>
    internal int References { get; set; }

    /// <summary>How many of <see cref="References"/> are held by assets that depend on this one. The others are the game's.</summary>
    internal int HeldReferences { get; set; }
}
