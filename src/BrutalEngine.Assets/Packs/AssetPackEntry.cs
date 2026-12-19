namespace BrutalEngine.Assets.Packs;

/// <summary>
/// One entry of an open pack's entry table, as <see cref="AssetPack.GetEntry"/> returns it: the asset's id, kind, and
/// how its bytes are stored (docs/design/assets.md, section 6).
/// </summary>
/// <remarks>
/// <para>
/// An entry from <see cref="AssetPack.GetEntry"/> holds values the pack's open checks accepted: an id that isn't
/// <see cref="AssetId.IsNone"/>, a valid kind, a defined <see cref="PackCompression"/>, and lengths from 0 to
/// <see cref="System.Array.MaxLength"/>. <c>default(AssetPackEntry)</c> and object initialisers can hold anything.
/// </para>
/// <para>This type is immutable and thread-safe. No member allocates, except <see cref="object.ToString"/>.</para>
/// </remarks>
public readonly record struct AssetPackEntry
{
    /// <summary>The asset's id: the entry's <c>Id</c> field.</summary>
    public AssetId Id { get; init; }

    /// <summary>The asset's kind: the entry's <c>Kind</c> field.</summary>
    public AssetKind Kind { get; init; }

    /// <summary>How the asset's bytes are stored: the entry's <c>Compression</c> field.</summary>
    public PackCompression Compression { get; init; }

    /// <summary>The asset's uncompressed size in bytes: the entry's <c>Length</c> field.</summary>
    public long Length { get; init; }

    /// <summary>The number of bytes the asset takes in the pack: the entry's <c>StoredLength</c> field.</summary>
    public long StoredLength { get; init; }
}
