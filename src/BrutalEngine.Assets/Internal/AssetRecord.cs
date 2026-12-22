using System.Collections.Generic;
using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>What the asset database keeps of one loaded asset, on its owner thread.</summary>
/// <remarks>
/// A record is created before its loader runs, and only one whose object was made is kept
/// (<see cref="AssetDatabase.LoadNow"/>), so every record of the database has its object and its handle.
/// </remarks>
internal sealed class AssetRecord
{
    /// <summary>Creates the record of an asset whose loader hasn't run.</summary>
    /// <param name="id">The asset's id.</param>
    /// <param name="pack">The mounted pack the asset is read from.</param>
    /// <param name="loader">The slot of the loader that makes the object, and later releases it.</param>
    /// <param name="dependencies">The records of the assets it depends on, in ascending id order.</param>
    internal AssetRecord(AssetId id, AssetPack pack, LoaderSlot loader, AssetRecord[] dependencies)
    {
        Id = id;
        Pack = pack;
        Loader = loader;
        Dependencies = dependencies;
        Pending = new LinkedListNode<AssetRecord>(this);
    }

    internal AssetId Id { get; }

    internal AssetPack Pack { get; }

    internal LoaderSlot Loader { get; }

    /// <summary>
    /// The records of the assets it depends on, in ascending id order. It holds one reference to each, from before its
    /// loader runs until it's unloaded.
    /// </summary>
    internal AssetRecord[] Dependencies { get; }

    /// <summary>Its node for the list of assets that wait for their unload. It's in that list while the count is 0.</summary>
    internal LinkedListNode<AssetRecord> Pending { get; }

    /// <summary>The object the loader made; <see langword="null"/> only until it has.</summary>
    internal object? Asset { get; set; }

    /// <summary>
    /// The source the loader was given, which ends once the object is released; <see langword="null"/> for a loader that
    /// takes its content as bytes.
    /// </summary>
    internal AssetContentSource? Content { get; set; }

    /// <summary>The handle every load of the asset returns; null only until the object is made.</summary>
    internal Handle Handle { get; set; }

    /// <summary>
    /// Its place in the order of loading, given with the handle: the higher of two was loaded later. So the number of a
    /// dependency is always lower: it's loaded before what depends on it, and can't be unloaded while that is loaded.
    /// </summary>
    internal long LoadNumber { get; set; }

    /// <summary>
    /// How many references the asset has: its loads and the ones added, less the ones given back, and
    /// <see cref="HeldReferences"/>. While it's 0, the asset is on the list of those that wait for their unload.
    /// </summary>
    internal int References { get; set; }

    /// <summary>How many of <see cref="References"/> are held by assets that depend on this one. The others are the game's.</summary>
    internal int HeldReferences { get; set; }
}
