using System;
using System.Collections.Generic;
using BrutalEngine.Core;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// A tile map that code makes: the size of its cells and its tilesets (docs/design/tilemaps.md section 3). The cells
/// themselves come with the layers.
/// </summary>
/// <remarks>
/// <para>
/// A map belongs to the thread that made it. Every member throws <see cref="WrongThreadException"/> on any other thread,
/// <see cref="Dispose"/> included, and checks that first. After <see cref="Dispose"/> every other member throws
/// <see cref="ObjectDisposedException"/>, whatever its arguments are.
/// </para>
/// <para>
/// A map owns neither its tilesets nor their textures: other maps can use the same ones, and they stay as they are when the
/// map is disposed. Only the constructor allocates, and a member that throws.
/// </para>
/// </remarks>
public sealed class Tilemap : IDisposable
{
    private const int MaxTileSize = 4_096;
    private const int MaxTilesets = 256;

    private readonly ThreadAffinity _owner;
    private readonly TilemapStorage _storage;
    private readonly Tileset[] _tilesets;
    private readonly int _tileWidth;
    private readonly int _tileHeight;
    private bool _disposed;

    /// <summary>Makes a map that belongs to the calling thread.</summary>
    /// <param name="options">What to make it from. The limits are documented with the members.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The size of a cell, the number of tilesets, <see cref="TilemapStorage.ChunkSize"/> or
    /// <see cref="TilemapStorage.PixelsPerUnit"/> is outside what its documentation allows.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The list of tilesets, one of them or the storage is <see langword="null"/>; or the name is <see langword="null"/>,
    /// empty or too long.
    /// </exception>
    /// <remarks>
    /// The options are checked in the order in which <see cref="TilemapOptions"/> and <see cref="TilemapStorage"/> declare
    /// their members, and the first mistake is thrown, with a message that names the map, unless its name is missing, the
    /// member, and for a tileset its index. The list is read once, when its turn comes: its count, then its tilesets by
    /// index, if there aren't too many. What it throws comes out as it is. The map has a copy, so a later change to the list
    /// doesn't reach it.
    /// </remarks>
    public Tilemap(TilemapOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        CheckTileSize(options, nameof(options.TileWidth), options.TileWidth);
        CheckTileSize(options, nameof(options.TileHeight), options.TileHeight);
        Tileset[] tilesets = CopyTilesets(options);
        if (options.Storage is null)
        {
            throw new ArgumentException(TilemapStorage.Message(null, $"TilemapOptions.Storage is null"), nameof(options));
        }

        options.Storage.Validate(options.TileWidth, options.TileHeight, nameof(options));

        _owner = ThreadAffinity.CurrentThread();
        _storage = options.Storage;
        _tilesets = tilesets;
        _tileWidth = options.TileWidth;
        _tileHeight = options.TileHeight;
    }

    /// <summary>Gets the map's name, for messages.</summary>
    /// <value>1 to 64 characters.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public string Name
    {
        get
        {
            ThrowIfUnusable("Tilemap.Name");
            return _storage.Name;
        }
    }

    /// <summary>Gets how wide a cell is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public int TileWidth
    {
        get
        {
            ThrowIfUnusable("Tilemap.TileWidth");
            return _tileWidth;
        }
    }

    /// <summary>Gets how high a cell is, in texels.</summary>
    /// <value>1 to 4,096.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public int TileHeight
    {
        get
        {
            ThrowIfUnusable("Tilemap.TileHeight");
            return _tileHeight;
        }
    }

    /// <summary>Gets how many cells a chunk has on each side.</summary>
    /// <value>8, 16, 32 or 64. The chunks, square blocks of cells, come with the layers.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public int ChunkSize
    {
        get
        {
            ThrowIfUnusable("Tilemap.ChunkSize");
            return _storage.ChunkSize;
        }
    }

    /// <summary>Gets how many texels make one world unit.</summary>
    /// <value>
    /// A finite number above 0. <see cref="TileWidth"/> and <see cref="TileHeight"/> divided by it, a cell's size in world
    /// units, are finite and above 0 too.
    /// </value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public float PixelsPerUnit
    {
        get
        {
            ThrowIfUnusable("Tilemap.PixelsPerUnit");
            return _storage.PixelsPerUnit;
        }
    }

    /// <summary>Gets how many tilesets the map has. The number never changes.</summary>
    /// <value>0 to 256.</value>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    public int TilesetCount
    {
        get
        {
            ThrowIfUnusable("Tilemap.TilesetCount");
            return _tilesets.Length;
        }
    }

    /// <summary>Gets a tileset.</summary>
    /// <param name="index">The tileset's index, from 0 and below <see cref="TilesetCount"/>.</param>
    /// <returns>The tileset itself, not a copy: the one from the options, or the last one that replaced it.</returns>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="TilesetCount"/>.</exception>
    public Tileset GetTileset(int index)
    {
        ThrowIfUnusable("Tilemap.GetTileset");
        CheckIndex(index);
        return _tilesets[index];
    }

    /// <summary>
    /// Puts another tileset in the place of one, for example after its texture was made again. Every tile keeps its id and
    /// its size.
    /// </summary>
    /// <param name="index">The index of the tileset to replace, from 0 and below <see cref="TilesetCount"/>.</param>
    /// <param name="tileset">
    /// The new tileset. Its <see cref="Tileset.TileCount"/>, <see cref="Tileset.TileWidth"/> and
    /// <see cref="Tileset.TileHeight"/> are those of the old one. Everything else may differ, such as its name, its texture,
    /// its margin and its definitions. It can be the old one itself.
    /// </param>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    /// <exception cref="ObjectDisposedException">The map is disposed.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not below <see cref="TilesetCount"/>.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="tileset"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The new tileset has another number of tiles, or tiles of another size. The message names both tilesets and the first
    /// difference, in the order count, width, height.
    /// </exception>
    /// <remarks>When this throws, the map keeps the old tileset.</remarks>
    public void ReplaceTileset(int index, Tileset tileset)
    {
        ThrowIfUnusable("Tilemap.ReplaceTileset");
        CheckIndex(index);
        ArgumentNullException.ThrowIfNull(tileset);
        Tileset old = _tilesets[index];
        CheckSame(nameof(tileset.TileCount), tileset.TileCount, old.TileCount, index, tileset);
        CheckSame(nameof(tileset.TileWidth), tileset.TileWidth, old.TileWidth, index, tileset);
        CheckSame(nameof(tileset.TileHeight), tileset.TileHeight, old.TileHeight, index, tileset);
        _tilesets[index] = tileset;
    }

    /// <summary>
    /// Ends the map; calling it again does nothing. The tilesets and their textures stay as they are. There is nothing to
    /// free yet: a map gets memory of its own with the layers.
    /// </summary>
    /// <exception cref="WrongThreadException">The calling thread isn't the one that made the map.</exception>
    public void Dispose()
    {
        _owner.ThrowIfNotCurrentThread("Tilemap.Dispose");
        _disposed = true;
    }

    private static void CheckTileSize(TilemapOptions options, string member, int texels)
    {
        if (texels is < 1 or > MaxTileSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                TilemapStorage.Message(options.Storage, $"TilemapOptions.{member} is {texels}, expected 1 to {MaxTileSize}"));
        }
    }

    // Reads the list once, and none of its tilesets if there are too many.
    private static Tileset[] CopyTilesets(TilemapOptions options)
    {
        IReadOnlyList<Tileset> given = options.Tilesets
            ?? throw new ArgumentException(TilemapStorage.Message(options.Storage, $"TilemapOptions.Tilesets is null, expected a list, empty for no tilesets"), nameof(options));
        int count = given.Count;
        if (count is < 0 or > MaxTilesets)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                TilemapStorage.Message(options.Storage, $"TilemapOptions.Tilesets has {count} tilesets, expected 0 to {MaxTilesets}"));
        }

        var tilesets = new Tileset[count];
        for (int i = 0; i < count; i++)
        {
            tilesets[i] = given[i]
                ?? throw new ArgumentException(TilemapStorage.Message(options.Storage, $"TilemapOptions.Tilesets[{i}] is null"), nameof(options));
        }

        return tilesets;
    }

    private void CheckIndex(int index)
    {
        // The cast sends a negative index above the count.
        if ((uint)index >= (uint)_tilesets.Length)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                TilemapStorage.Message(_storage, $"index is {index}, expected at least 0 and below TilesetCount, which is {_tilesets.Length}"));
        }
    }

    private void CheckSame(string member, int given, int expected, int index, Tileset tileset)
    {
        if (given != expected)
        {
            throw new ArgumentException(
                TilemapStorage.Message(
                    _storage,
                    $"tileset '{TileLayerOptions.Shown(tileset.Name)}' has the {member} {given}, but tileset {index}, '{TileLayerOptions.Shown(_tilesets[index].Name)}', has {expected}; both have to be equal to replace it"),
                nameof(tileset));
        }
    }

    private void ThrowIfUnusable(string apiName)
    {
        _owner.ThrowIfNotCurrentThread(apiName);
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
