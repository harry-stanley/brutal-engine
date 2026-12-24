namespace BrutalEngine.Tilemaps;

/// <summary>
/// How a tile map stores its cells and how large they are in the world, and the map's name
/// (docs/design/tilemaps.md section 3).
/// </summary>
/// <remarks>
/// An immutable record that holds any value: setting a member checks nothing, and nothing takes the storage yet. The limits
/// given with the members are the ones a map will hold it to. Safe to use from any thread. Equality compares every member.
/// </remarks>
public sealed record TilemapStorage
{
    /// <summary>Gets how many cells a chunk has on each side.</summary>
    /// <value>8, 16, 32 (the default) or 64. The chunks, square blocks of cells, come with the layers.</value>
    public int ChunkSize { get; init; } = 32;

    /// <summary>Gets how many texels make one world unit.</summary>
    /// <value>
    /// A finite number above 0; 1 unless set. A cell is <see cref="TilemapOptions.TileWidth"/> and
    /// <see cref="TilemapOptions.TileHeight"/> divided by it large, in world units, and both have to be finite as a
    /// <see cref="float"/>. That rules out only numbers below about 1.2e-35.
    /// </value>
    public float PixelsPerUnit { get; init; } = 1;

    /// <summary>Gets the map's name, for messages. It needn't be unique.</summary>
    /// <value>1 to 64 characters; <c>Tilemap</c> unless set.</value>
    public string Name { get; init; } = "Tilemap";
}
