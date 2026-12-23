using System.Collections.Generic;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>What the asset database keeps of one asset that has a handle, on its owner thread.</summary>
/// <remarks>
/// A record exists before its asset is loaded, so it has either an <see cref="Asset"/>, or a <see cref="Failure"/>, or
/// neither yet. Once it has one of the two, that never changes.
/// </remarks>
internal sealed class AssetRecord
{
    /// <summary>Creates the record of an asset that isn't loaded yet.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="pack">The mounted pack the asset is read from.</param>
    /// <param name="loader">The slot of the loader that makes the object, and later releases it.</param>
    internal AssetRecord(AssetId id, AssetPack pack, LoaderSlot loader)
    {
        Id = id;
        Pack = pack;
        Loader = loader;
        Pending = new LinkedListNode<AssetRecord>(this);
        Request = new LinkedListNode<AssetRecord>(this);
    }

    internal AssetId Id { get; }

    internal AssetPack Pack { get; }

    internal LoaderSlot Loader { get; }

    /// <summary>
    /// The records of the assets it depends on, in ascending id order. It holds one reference to each, from the moment its
    /// load is looked up until it's unloaded or has failed. Empty before that and after a failure.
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
    /// Its place among the assets that were looked up: higher than that of everything it depends on. Only while it holds them.
    /// </summary>
    internal long Place { get; set; }

    /// <summary>Its node for the list of assets that wait for their unload. It's in that list while the count is 0.</summary>
    internal LinkedListNode<AssetRecord> Pending { get; }

    /// <summary>
    /// Its node for the queue of assets to load. It's in that queue only while its state is <see cref="AssetState.Loading"/>.
    /// </summary>
    internal LinkedListNode<AssetRecord> Request { get; }

    /// <summary>The object the loader made, or <see langword="null"/>.</summary>
    internal object? Asset { get; set; }

    /// <summary>Why the asset couldn't be loaded, or <see langword="null"/>.</summary>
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
