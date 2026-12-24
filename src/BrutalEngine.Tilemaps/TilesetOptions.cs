using System.Collections.Generic;
using BrutalEngine.Assets;
using BrutalEngine.Assets.Loaders;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// What a tileset that code makes is made from: a texture, the grid that cuts it into tiles, and what the tileset knows
/// about single tiles (docs/design/tilemaps.md section 2).
/// </summary>
/// <remarks>
/// <para>
/// The tiles are numbered from 0, row by row from the texture's top-left corner. The first one starts
/// <see cref="Margin"/> texels from the left and from the top; each further one starts a tile's size plus
/// <see cref="Spacing"/> after the one before. Texels right of the last whole tile and below it belong to no tile.
/// </para>
/// <para>
/// The options hold any value: setting a member checks nothing. <see cref="Tileset.Create"/> holds them to the limits given
/// with the members.
/// </para>
/// <para>
/// An immutable record. <see cref="Tiles"/> is kept as given, not copied, so don't change the list after giving it to the
/// options; a tileset made from them has a copy. Equality compares every member, but the texture and the list by reference:
/// two lists with equal items are different.
/// </para>
/// <para>
/// Safe to read from any thread while no thread changes the list. Creating the options, with a <see langword="with"/>
/// expression too, allocates the record, and formatting them allocates; reading a member doesn't.
/// </para>
/// </remarks>
public sealed record TilesetOptions
{
    /// <summary>Gets the tileset's name, for lookups and messages.</summary>
    /// <value>1 to 256 characters.</value>
    public required string Name { get; init; }

    /// <summary>Gets the texture that holds the tiles.</summary>
    /// <value>
    /// A texture of the format <c>Rgba8UnormSrgb</c>. Its colours have to be multiplied by their alpha already, which can't
    /// be checked. When <see cref="TextureHandle"/> is given too, only the size and the format of this one count.
    /// </value>
    public required TextureAsset Texture { get; init; }

    /// <summary>Gets the asset database's handle of <see cref="Texture"/>, for a texture that was loaded as an asset.</summary>
    /// <value>
    /// The handle, which a tileset keeps instead of <see cref="Texture"/>, because a reload replaces the object but not the
    /// handle; or the null handle, the default, for a texture the game made itself, which the tileset keeps. That the handle
    /// and <see cref="Texture"/> are the same texture can't be checked. A mismatch is the caller's mistake: the grid is then
    /// checked against one texture and used on the other.
    /// </value>
    public AssetHandle<TextureAsset> TextureHandle { get; init; }

    /// <summary>Gets how wide a tile is, in texels.</summary>
    /// <value>1 to 4,096. At least one tile has to fit the texture.</value>
    public required int TileWidth { get; init; }

    /// <summary>Gets how high a tile is, in texels.</summary>
    /// <value>1 to 4,096. At least one tile has to fit the texture.</value>
    public required int TileHeight { get; init; }

    /// <summary>Gets how far the first tile is from the texture's left and top edge, in texels.</summary>
    /// <value>0, the default, to 4,096. No margin is needed at the right and at the bottom.</value>
    public int Margin { get; init; }

    /// <summary>Gets the gap between two neighbouring tiles, in texels, on both axes.</summary>
    /// <value>0, the default, to 4,096. The last tile of a row or a column needs none behind it.</value>
    public int Spacing { get; init; }

    /// <summary>Gets how many tiles a row has.</summary>
    /// <value>1 to as many as fit the texture's width; or 0, the default, for exactly that many.</value>
    public int Columns { get; init; }

    /// <summary>Gets how many tiles the tileset has.</summary>
    /// <value>
    /// 1 to 65,536, in rows that all fit the texture's height, of which the last needn't be full; or 0, the default, for
    /// every tile of the rows that fit. When those are more than 65,536, the count has to be given.
    /// </value>
    public int TileCount { get; init; }

    /// <summary>Gets how far right of its cell a tile is drawn, in texels: Tiled's tile offset.</summary>
    /// <value>-65,536 to 65,536; 0 unless set. A negative one is to the left.</value>
    public int OffsetX { get; init; }

    /// <summary>Gets how far below its cell a tile is drawn, in texels: Tiled's tile offset.</summary>
    /// <value>-65,536 to 65,536; 0 unless set. A negative one is above.</value>
    public int OffsetY { get; init; }

    /// <summary>Gets what the tileset knows about single tiles, beyond their image.</summary>
    /// <value>
    /// At most one definition for each tile, in any order; empty, the default, when there is nothing to say about any. No
    /// definition is <see langword="null"/>, and neither is its class or one of its lists. It names a tile the tileset has,
    /// and so does each of its frames, of which there are at most 1,024, each 1 to 86,400,000 ms long.
    /// </value>
    public IReadOnlyList<TileDefinition> Tiles { get; init; } = [];
}
