using System.Collections.Generic;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// What a tile map that code makes is made from: the size of its cells, its tilesets, and how it stores cells
/// (docs/design/tilemaps.md section 3).
/// </summary>
/// <remarks>
/// <para>
/// The options hold any value: setting a member checks nothing. The constructor of <see cref="Tilemap"/> holds them to the
/// limits given with the members.
/// </para>
/// <para>
/// An immutable record. <see cref="Tilesets"/> is kept as given, not copied, so don't change the list after giving it to the
/// options; a map made from them has a copy. Equality compares every member, but the list by reference: two lists with the
/// same tilesets are different. Safe to read from any thread while no thread changes the list.
/// </para>
/// </remarks>
public sealed record TilemapOptions
{
    /// <summary>Gets how wide a cell of the map is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    public required int TileWidth { get; init; }

    /// <summary>Gets how high a cell of the map is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    public required int TileHeight { get; init; }

    /// <summary>Gets the tilesets whose tiles the map's cells can hold. A cell names one by its index in this list.</summary>
    /// <value>
    /// At most 256, none of them <see langword="null"/>; empty by default. Their tiles needn't have the size of the map's
    /// cells.
    /// </value>
    public IReadOnlyList<Tileset> Tilesets { get; init; } = [];

    /// <summary>Gets how the map stores its cells, how large they are in the world, and the map's name.</summary>
    /// <value>Not <see langword="null"/>; a <see cref="TilemapStorage"/> with its defaults unless set.</value>
    public TilemapStorage Storage { get; init; } = new();
}
