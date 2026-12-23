using System;
using System.Collections.Generic;

namespace BrutalEngine.Assets;

/// <summary>What <see cref="IAssetImporter.Import"/> made of one asset.</summary>
/// <remarks>
/// <para>
/// Values are stored as given: nothing is checked or copied here. Nobody changes the memory or the list afterwards, neither
/// the importer that made them nor whoever gets them, so the record is immutable and safe to use from any thread. A caller
/// that doesn't trust the importer copies them.
/// </para>
/// <para>
/// Equality is compiler-generated: <see cref="Data"/> and <see cref="Dependencies"/> compare by reference and not by
/// content, so two records with equal bytes in different arrays aren't equal.
/// </para>
/// </remarks>
public sealed record ImportedAsset
{
    /// <summary>Gets the asset's cooked content.</summary>
    /// <value>Required: exactly the bytes that a pack's entry holds for the asset, uncompressed. It can be empty.</value>
    public required ReadOnlyMemory<byte> Data { get; init; }

    /// <summary>Gets the ids of the assets that must be loaded before this one.</summary>
    /// <value>
    /// Empty by default. In any order and without duplicates, the asset's own id or the default one. That there is such an
    /// asset is for the caller to find out.
    /// </value>
    public IReadOnlyList<AssetId> Dependencies { get; init; } = [];
}
