using BrutalEngine.Assets.Packs;
using BrutalEngine.Core;

namespace BrutalEngine.Assets.Internal;

/// <summary>What the asset database keeps of one loaded asset, on its owner thread.</summary>
/// <remarks>
/// A record is created before its loader runs, and only one whose object was made is kept
/// (<see cref="AssetDatabase.LoadNow"/>), so every record of the database has its object and its handle.
/// </remarks>
/// <param name="id">The asset's id.</param>
/// <param name="pack">The mounted pack the asset was read from.</param>
/// <param name="loader">The slot of the loader that makes the object, and later releases it.</param>
/// <param name="loadNumber">A number above that of every record made before.</param>
internal sealed class AssetRecord(AssetId id, AssetPack pack, LoaderSlot loader, long loadNumber)
{
    internal AssetId Id { get; } = id;

    internal AssetPack Pack { get; } = pack;

    internal LoaderSlot Loader { get; } = loader;

    /// <summary>Its place in the order of loading: the higher of two was loaded later.</summary>
    internal long LoadNumber { get; } = loadNumber;

    /// <summary>The object the loader made; <see langword="null"/> only until it has.</summary>
    internal object? Asset { get; set; }

    /// <summary>
    /// The source the loader was given, which ends once the object is released; <see langword="null"/> for a loader that
    /// takes its content as bytes.
    /// </summary>
    internal AssetContentSource? Content { get; set; }

    /// <summary>The handle every load of the asset returns; null only until the object is made.</summary>
    internal Handle Handle { get; set; }

    /// <summary>How many loads of the asset have returned its handle.</summary>
    internal int References { get; set; }
}
