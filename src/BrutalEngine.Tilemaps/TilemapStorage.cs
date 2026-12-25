using System;
using System.Globalization;
using BrutalEngine.Core.Memory;

namespace BrutalEngine.Tilemaps;

/// <summary>
/// How a tile map stores its cells and how large they are in the world, and the map's name
/// (docs/design/tilemaps.md section 3).
/// </summary>
/// <remarks>
/// An immutable record that holds any value: setting a member checks nothing. The constructor of <see cref="Tilemap"/> holds
/// them to the limits given with the members. Safe to use from any thread. Equality compares every member.
/// </remarks>
public sealed record TilemapStorage
{
    private const int MaxNameLength = 64;

    /// <summary>Gets how many cells a chunk has on each side.</summary>
    /// <value>
    /// 8, 16, 32 (the default) or 64. Chunks are the square blocks in which a layer keeps its cells. One takes memory from the
    /// first filled cell in it on, for all its cells.
    /// </value>
    public int ChunkSize { get; init; } = 32;

    /// <summary>Gets how many texels make one world unit.</summary>
    /// <value>
    /// A finite number above 0; 1 unless set. A cell is <see cref="TilemapOptions.TileWidth"/> and
    /// <see cref="TilemapOptions.TileHeight"/> divided by it large, in world units, and both have to be finite as a
    /// <see cref="float"/>. That rules out only numbers below about 1.2e-35.
    /// </value>
    public float PixelsPerUnit { get; init; } = 1;

    /// <summary>Gets where the memory for the cells of the map's layers comes from.</summary>
    /// <value>
    /// An allocator, or <see langword="null"/>, the default, for a <see cref="HeapAllocator"/> of the map's own. The map
    /// doesn't own it: it has to work until the map is disposed. The map calls it on its own thread only.
    /// </value>
    public INativeAllocator? Allocator { get; init; }

    /// <summary>Gets the map's name, for messages. It needn't be unique.</summary>
    /// <value>1 to 64 characters; <c>Tilemap</c> unless set.</value>
    public string Name { get; init; } = "Tilemap";

    /// <summary>Checks every member, in the order in which they are declared.</summary>
    /// <param name="tileWidth">The width of the map's cells in texels, checked already.</param>
    /// <param name="tileHeight">The height of the map's cells in texels, checked already.</param>
    /// <param name="parameter">What the public method that takes the storage calls its parameter.</param>
    /// <exception cref="ArgumentOutOfRangeException">A number is outside what its documentation allows.</exception>
    /// <exception cref="ArgumentException"><see cref="Name"/> is <see langword="null"/>, empty or too long.</exception>
    internal void Validate(int tileWidth, int tileHeight, string parameter)
    {
        // Not every power of two.
        if (ChunkSize is not (8 or 16 or 32 or 64))
        {
            throw new ArgumentOutOfRangeException(parameter, Message(this, $"TilemapStorage.ChunkSize is {ChunkSize}, expected 8, 16, 32 or 64"));
        }

        if (!float.IsFinite(PixelsPerUnit) || PixelsPerUnit <= 0)
        {
            throw new ArgumentOutOfRangeException(parameter, Message(this, $"TilemapStorage.PixelsPerUnit is {PixelsPerUnit}, expected a finite number above 0"));
        }

        // The division that gives a cell's size wherever it is used. It can't give 0: one texel at the largest float is 2.9e-39.
        if (!float.IsFinite(tileWidth / PixelsPerUnit) || !float.IsFinite(tileHeight / PixelsPerUnit))
        {
            throw new ArgumentOutOfRangeException(
                parameter,
                Message(this, $"TilemapStorage.PixelsPerUnit is {PixelsPerUnit}, too small for cells of {tileWidth} x {tileHeight} texels: their size in world units isn't finite"));
        }

        if (string.IsNullOrEmpty(Name))
        {
            throw new ArgumentException(Message(this, $"TilemapStorage.Name is null or empty, expected 1 to {MaxNameLength} characters"), parameter);
        }

        if (Name.Length > MaxNameLength)
        {
            throw new ArgumentException(Message(this, $"TilemapStorage.Name has {Name.Length} characters, expected 1 to {MaxNameLength}"), parameter);
        }
    }

    /// <summary>
    /// A message about a map: its name first, as <see cref="TileLayerOptions.Shown"/> writes it, then the problem. While the
    /// options are checked there may be no storage, or no name in it, or an empty one: then the problem stands alone.
    /// </summary>
    /// <param name="storage">The map's storage.</param>
    /// <param name="problem">The problem, written with the invariant culture.</param>
    /// <returns>The message. Allocates.</returns>
    internal static string Message(TilemapStorage? storage, FormattableString problem)
    {
        string text = problem.ToString(CultureInfo.InvariantCulture);
        return string.IsNullOrEmpty(storage?.Name) ? text : $"tilemap '{TileLayerOptions.Shown(storage.Name)}': {text}";
    }
}
