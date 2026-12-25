using System;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using BrutalEngine.Assets;
using BrutalEngine.Tilemaps.Internal;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// A cooked map as an asset: the size of its cells, its colours, tilesets, objects and properties
/// (docs/design/tilemaps.md section 7).
/// </summary>
/// <remarks>
/// <para>
/// An asset never changes, so everything that shows the map can share it, and any number of threads may read it at once.
/// Reading it allocates nothing; only the exception of <see cref="GetTileset"/> does.
/// </para>
/// <para>
/// It holds no native memory and no texture, so there is nothing to dispose: its tilesets have the handles of their textures
/// (<see cref="Tileset.TextureHandle"/>). An asset that a game still refers to stays readable after the
/// <see cref="AssetDatabase"/> has unloaded it. The handles are stale then, unless something else keeps the textures loaded.
/// </para>
/// </remarks>
public sealed class TilemapAsset
{
    private readonly TilemapAssetData _data;

    /// <summary>Makes an asset that shows the data's arrays, without copying them.</summary>
    /// <param name="data">The checked data. Nobody changes its arrays any more.</param>
    internal TilemapAsset(TilemapAssetData data)
    {
        Debug.Assert(!Array.Exists(data.Tilesets, static tileset => tileset is null), "The data has no null tileset.");
        Debug.Assert(data.ContentHash.Length == 32, "A SHA-256 hash has 32 bytes.");
        _data = data;
    }

    /// <summary>Gets how the map's cells lie beside each other.</summary>
    /// <value><see cref="TileOrientation.Orthogonal"/>.</value>
    public TileOrientation Orientation => _data.Orientation;

    /// <summary>Gets how wide a cell is, in texels.</summary>
    /// <value>1 to 4,096. The tiles of a tileset can have another size.</value>
    public int TileWidth => _data.TileWidth;

    /// <summary>Gets how high a cell is, in texels.</summary>
    /// <value>1 to 4,096. The tiles of a tileset can have another size.</value>
    public int TileHeight => _data.TileHeight;

    /// <summary>Gets the colour behind the map's layers, as its source gives it.</summary>
    /// <value><c>0xRRGGBBAA</c>; 0 for a map without one.</value>
    public uint BackgroundColor => _data.BackgroundColor;

    /// <summary>Gets the point from which the parallax of the map's layers is measured, in texels.</summary>
    /// <value>Two finite numbers; <c>(0, 0)</c> for a map that doesn't set it.</value>
    public Vector2 ParallaxOrigin => _data.ParallaxOrigin;

    /// <summary>Gets whether the map is an LDtk world, whose levels are maps of their own.</summary>
    /// <value><see langword="true"/> for a world, which has no cells; <see langword="false"/> for a level and any other map.</value>
    public bool IsWorld => _data.IsWorld;

    /// <summary>Gets how many tilesets the map has.</summary>
    /// <value>0 to 256. An LDtk level has as many as its world.</value>
    public int TilesetCount => _data.Tilesets.Length;

    /// <summary>
    /// Gets every object of the map: first the collision shapes of its own tilesets' tiles, then the objects of its layers,
    /// layer by layer.
    /// </summary>
    /// <value>
    /// The objects, empty for a map without any. <see cref="TileObject.Layer"/> tells the two apart, and
    /// <see cref="TileProperty.GetObject"/> gives an index into them. A view of the asset's array, not a copy.
    /// </value>
    public ReadOnlySpan<TileObject> Objects => _data.Objects;

    /// <summary>Gets the map's own custom properties, sorted by name.</summary>
    /// <value>The properties; none (a <see cref="TileProperties.Count"/> of 0) for a map without any.</value>
    public TileProperties Properties => _data.Properties;

    /// <summary>Gets the SHA-256 hash of the cooked map, which tells whether two versions of a map differ.</summary>
    /// <value>
    /// 32 bytes, a view of the asset's array. The tilesets' textures aren't part of it, nor are the tilesets of an LDtk level,
    /// which are its world's.
    /// </value>
    public ReadOnlySpan<byte> ContentHash => _data.ContentHash;

    /// <summary>Gets a tileset.</summary>
    /// <param name="index">The tileset's index, from 0 and below <see cref="TilesetCount"/>.</param>
    /// <returns>
    /// The tileset, the same object on every call. An LDtk level gives its world's objects, not copies of them.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="index"/> is negative or not below <see cref="TilesetCount"/>. The message names both.
    /// </exception>
    public Tileset GetTileset(int index)
    {
        // The cast sends a negative index above the count.
        if ((uint)index >= (uint)TilesetCount)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"index is {index}, expected at least 0 and below TilesetCount, which is {TilesetCount}"));
        }

        return _data.Tilesets[index];
    }
}
