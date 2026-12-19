namespace BrutalEngine.Tilemaps;

/// <summary>
/// One frame of an animated tile: which tile of the same tileset to show, and for how long (docs/design/tilemaps.md
/// sections 1 and 2).
/// </summary>
/// <param name="Tile">The local id of the tile to show, in the animated tile's own tileset.</param>
/// <param name="DurationMs">How long the frame is shown, in milliseconds, as Tiled stores it.</param>
/// <remarks>
/// A plain value that holds any two <see cref="int"/> values without checking them. Its ranges (a tile below the
/// tileset's tile count, a duration of 1 to 86,400,000 ms) are rules of the tileset that holds the frame
/// (docs/design/tilemaps.md section 2), not of this value. <c>default</c> is tile 0 for 0 ms. Immutable and safe to
/// use from any thread. No member allocates, except the generated <c>ToString</c>.
/// </remarks>
public readonly record struct TileFrame(int Tile, int DurationMs);
